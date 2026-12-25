using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.Core.AI;
using SolidPilot.Core.Conversations;

namespace SolidPilot.ApplicationHost.Persistence
{
    public sealed class SqliteMessageRepository : IMessageRepository
    {
        private const string Columns =
            "Id, ConversationId, [Sequence], Role, Content, ReasoningContent, Status, Model, FinishReason, " +
            "ErrorCategory, ErrorMessage, PromptTokens, CompletionTokens, TotalTokens, CreatedUtc, UpdatedUtc, RequestId";

        private const string ActiveStatuses = "('Pending', 'Streaming')";

        private readonly SqliteConnectionManager _connections;
        private readonly SqliteConversationRepository _conversations;

        public SqliteMessageRepository(SqliteConnectionManager connections, SqliteConversationRepository conversations)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        }

        public Task<MessageRecord> SaveUserMessageAsync(string conversationId, string content, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunWriteAsync((conn, tx, ct) =>
                InsertUserCoreAsync(conn, tx, cid, content, null, ct), cancellationToken);
        }

        public Task<MessageRecord> CreateAssistantMessageAsync(
            string conversationId,
            string model,
            string requestId,
            string initialStatus,
            CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunWriteAsync((conn, tx, ct) =>
                InsertAssistantCoreAsync(conn, tx, cid, model, requestId, initialStatus, ct), cancellationToken);
        }

        public Task<bool> UpdateAssistantContentAsync(
            string messageId,
            string content,
            string reasoningContent,
            CancellationToken cancellationToken)
        {
            string id = messageId;
            return _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE Messages
                        SET Status = 'Streaming', Content = $content, ReasoningContent = $reasoning, UpdatedUtc = $now
                        WHERE Id = $id AND Status IN " + ActiveStatuses + ";";
                    cmd.Parameters.AddWithValue("$content", content ?? string.Empty);
                    cmd.Parameters.AddWithValue("$reasoning", PersistenceSqlHelper.Db(reasoningContent));
                    cmd.Parameters.AddWithValue("$now", SqliteConnectionManager.UtcNowIso());
                    cmd.Parameters.AddWithValue("$id", id);
                    return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
                }
            }, cancellationToken);
        }

        public Task<bool> CompleteAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string finishReason,
            long? promptTokens,
            long? completionTokens,
            long? totalTokens,
            CancellationToken cancellationToken)
        {
            return FinalizeAsync(messageId, model, async (conn, tx, id, now, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE Messages SET
                        Status = 'Completed', Content = $content, ReasoningContent = $reasoning, Model = $model,
                        FinishReason = $finish, ErrorCategory = NULL, ErrorMessage = NULL,
                        PromptTokens = $pt, CompletionTokens = $ct, TotalTokens = $tt, UpdatedUtc = $now
                        WHERE Id = $id AND Status IN " + ActiveStatuses + ";";
                    cmd.Parameters.AddWithValue("$content", content ?? string.Empty);
                    cmd.Parameters.AddWithValue("$reasoning", PersistenceSqlHelper.Db(reasoningContent));
                    cmd.Parameters.AddWithValue("$model", PersistenceSqlHelper.Db(model));
                    cmd.Parameters.AddWithValue("$finish", PersistenceSqlHelper.Db(finishReason));
                    cmd.Parameters.AddWithValue("$pt", promptTokens.HasValue ? (object)promptTokens.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("$ct", completionTokens.HasValue ? (object)completionTokens.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("$tt", totalTokens.HasValue ? (object)totalTokens.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("$now", now);
                    cmd.Parameters.AddWithValue("$id", id);
                    return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }, cancellationToken);
        }

        public Task<bool> CancelAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            CancellationToken cancellationToken)
        {
            return FinalizeAsync(messageId, model, (conn, tx, id, now, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE Messages SET
                        Status = 'Cancelled', Content = $content, ReasoningContent = $reasoning, Model = $model,
                        FinishReason = 'cancelled', ErrorCategory = NULL, ErrorMessage = NULL, UpdatedUtc = $now
                        WHERE Id = $id AND Status IN " + ActiveStatuses + ";";
                    cmd.Parameters.AddWithValue("$content", content ?? string.Empty);
                    cmd.Parameters.AddWithValue("$reasoning", PersistenceSqlHelper.Db(reasoningContent));
                    cmd.Parameters.AddWithValue("$model", PersistenceSqlHelper.Db(model));
                    cmd.Parameters.AddWithValue("$now", now);
                    cmd.Parameters.AddWithValue("$id", id);
                    return cmd.ExecuteNonQueryAsync(ct);
                }
            }, cancellationToken);
        }

        public Task<bool> FailAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string errorCategory,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            return FailOrInterruptCoreEntryAsync(
                messageId, content, reasoningContent, model, "Failed", errorCategory, "error", errorMessage, cancellationToken);
        }

        public Task<bool> InterruptAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            return FailOrInterruptCoreEntryAsync(
                messageId, content, reasoningContent, model, "Interrupted", "Interrupted", "interrupted", errorMessage, cancellationToken);
        }

        private Task<bool> FailOrInterruptCoreEntryAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string status,
            string errorCategory,
            string finishReason,
            string errorMessage,
            CancellationToken cancellationToken)
        {
            string cleanError = PersistenceSqlHelper.SafeShort(errorMessage, 500);
            string cleanCat = PersistenceSqlHelper.SafeShort(errorCategory, 80);

            return FinalizeAsync(messageId, model, (conn, tx, id, now, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE Messages SET
                        Status = $status, Content = $content, ReasoningContent = $reasoning, Model = $model,
                        ErrorCategory = $errCat, ErrorMessage = $errMsg, FinishReason = $finish, UpdatedUtc = $now
                        WHERE Id = $id AND Status IN " + ActiveStatuses + ";";
                    cmd.Parameters.AddWithValue("$status", status);
                    cmd.Parameters.AddWithValue("$content", content ?? string.Empty);
                    cmd.Parameters.AddWithValue("$reasoning", PersistenceSqlHelper.Db(reasoningContent));
                    cmd.Parameters.AddWithValue("$model", PersistenceSqlHelper.Db(model));
                    cmd.Parameters.AddWithValue("$errCat", PersistenceSqlHelper.Db(cleanCat));
                    cmd.Parameters.AddWithValue("$errMsg", PersistenceSqlHelper.Db(cleanError));
                    cmd.Parameters.AddWithValue("$finish", finishReason);
                    cmd.Parameters.AddWithValue("$now", now);
                    cmd.Parameters.AddWithValue("$id", id);
                    return cmd.ExecuteNonQueryAsync(ct);
                }
            }, cancellationToken);
        }

        public Task<int> RecoverInterruptedMessagesAsync(CancellationToken cancellationToken)
        {
            return _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE Messages SET
                        Status = 'Interrupted',
                        FinishReason = COALESCE(FinishReason, 'interrupted'),
                        ErrorCategory = COALESCE(ErrorCategory, 'Interrupted'),
                        ErrorMessage = COALESCE(ErrorMessage, 'Генерация была прервана завершением процесса Application Host'),
                        UpdatedUtc = $now
                        WHERE Status IN " + ActiveStatuses + ";";
                    cmd.Parameters.AddWithValue("$now", SqliteConnectionManager.UtcNowIso());
                    return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }, cancellationToken);
        }

        public Task<List<MessageRecord>> GetMessagesPageAsync(string conversationId, int limit, int offset, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            int safeLimit = limit <= 0 ? 50 : Math.Min(limit, 200);
            int safeOffset = Math.Max(0, offset);
            return _connections.RunReadAsync((conn, ct) =>
                GetPageCoreAsync(conn, null, cid, safeLimit, safeOffset, ct), cancellationToken);
        }

        public Task<int> CountMessagesAsync(string conversationId, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunReadAsync(async (conn, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM Messages WHERE ConversationId = $cid;";
                    cmd.Parameters.AddWithValue("$cid", cid);
                    return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
                }
            }, cancellationToken);
        }

        public Task<MessageRecord> GetByRequestIdAsync(string requestId, string role, CancellationToken cancellationToken)
        {
            return _connections.RunReadAsync((conn, ct) =>
                GetByRequestIdCoreAsync(conn, null, requestId, role, ct), cancellationToken);
        }

        public Task<List<MessageRecord>> GetCompletedForContextAsync(string conversationId, int maxMessages, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            int safeMax = maxMessages <= 0 ? 24 : maxMessages;
            return _connections.RunReadAsync(async (conn, ct) =>
            {
                var result = new List<MessageRecord>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT " + Columns + @" FROM (
                        SELECT * FROM Messages
                        WHERE ConversationId = $cid AND Status = 'Completed' AND Role IN ('user', 'assistant')
                        ORDER BY [Sequence] DESC LIMIT $max
                    ) ORDER BY [Sequence] ASC;";
                    cmd.Parameters.AddWithValue("$cid", cid);
                    cmd.Parameters.AddWithValue("$max", safeMax);
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            result.Add(MapMessage(reader));
                        }
                    }
                }

                return result;
            }, cancellationToken);
        }

        // ---------------- Internal transaction-scoped core methods ----------------

        internal async Task<MessageRecord> InsertUserCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedConversationId,
            string content,
            string requestId,
            CancellationToken ct)
        {
            long seq = await GetNextSequenceCoreAsync(conn, tx, normalizedConversationId, ct).ConfigureAwait(false);
            string now = SqliteConnectionManager.UtcNowIso();
            string id = Guid.NewGuid().ToString("D").ToLowerInvariant();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO Messages
                    (Id, ConversationId, [Sequence], Role, Content, ReasoningContent, Status, Model, FinishReason,
                     ErrorCategory, ErrorMessage, PromptTokens, CompletionTokens, TotalTokens, CreatedUtc, UpdatedUtc, RequestId)
                    VALUES ($id, $cid, $seq, 'user', $content, NULL, 'Completed', NULL, NULL, NULL, NULL, NULL, NULL, NULL, $now, $now, $rid);";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$cid", normalizedConversationId);
                cmd.Parameters.AddWithValue("$seq", seq);
                cmd.Parameters.AddWithValue("$content", content);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$rid", PersistenceSqlHelper.Db(requestId));
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return new MessageRecord
            {
                Id = id,
                ConversationId = normalizedConversationId,
                Sequence = seq,
                Role = LlmRoles.User,
                Content = content,
                Status = ConversationMessageStatuses.Completed,
                CreatedUtc = now,
                UpdatedUtc = now,
                RequestId = requestId
            };
        }

        internal async Task<MessageRecord> InsertAssistantCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedConversationId,
            string model,
            string requestId,
            string initialStatus,
            CancellationToken ct)
        {
            long seq = await GetNextSequenceCoreAsync(conn, tx, normalizedConversationId, ct).ConfigureAwait(false);
            string now = SqliteConnectionManager.UtcNowIso();
            string id = Guid.NewGuid().ToString("D").ToLowerInvariant();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO Messages
                    (Id, ConversationId, [Sequence], Role, Content, ReasoningContent, Status, Model, FinishReason,
                     ErrorCategory, ErrorMessage, PromptTokens, CompletionTokens, TotalTokens, CreatedUtc, UpdatedUtc, RequestId)
                    VALUES ($id, $cid, $seq, 'assistant', '', NULL, $status, $model, NULL, NULL, NULL, NULL, NULL, NULL, $now, $now, $rid);";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$cid", normalizedConversationId);
                cmd.Parameters.AddWithValue("$seq", seq);
                cmd.Parameters.AddWithValue("$status", initialStatus ?? ConversationMessageStatuses.Pending);
                cmd.Parameters.AddWithValue("$model", PersistenceSqlHelper.Db(model));
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$rid", PersistenceSqlHelper.Db(requestId));
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return new MessageRecord
            {
                Id = id,
                ConversationId = normalizedConversationId,
                Sequence = seq,
                Role = LlmRoles.Assistant,
                Content = string.Empty,
                Status = initialStatus ?? ConversationMessageStatuses.Pending,
                Model = model,
                CreatedUtc = now,
                UpdatedUtc = now,
                RequestId = requestId
            };
        }

        internal async Task<MessageRecord> GetByRequestIdCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string requestId,
            string role,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return null;

            using (var cmd = conn.CreateCommand())
            {
                if (tx != null) cmd.Transaction = tx;
                cmd.CommandText = "SELECT " + Columns + " FROM Messages WHERE RequestId = $rid AND Role = $role ORDER BY [Sequence] DESC LIMIT 1;";
                cmd.Parameters.AddWithValue("$rid", requestId);
                cmd.Parameters.AddWithValue("$role", role);
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        return MapMessage(reader);
                    }

                    return null;
                }
            }
        }

        internal async Task<List<MessageRecord>> GetPageCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            int limit,
            int offset,
            CancellationToken ct)
        {
            var list = new List<MessageRecord>();
            using (var cmd = conn.CreateCommand())
            {
                if (tx != null) cmd.Transaction = tx;
                cmd.CommandText = "SELECT " + Columns + " FROM Messages WHERE ConversationId = $cid ORDER BY [Sequence] ASC LIMIT $limit OFFSET $offset;";
                cmd.Parameters.AddWithValue("$cid", conversationId);
                cmd.Parameters.AddWithValue("$limit", limit);
                cmd.Parameters.AddWithValue("$offset", Math.Max(0, offset));
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        list.Add(MapMessage(reader));
                    }
                }
            }

            return list;
        }

        internal async Task<long> GetNextSequenceCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT COALESCE(MAX([Sequence]), 0) + 1 FROM Messages WHERE ConversationId = $cid;";
                cmd.Parameters.AddWithValue("$cid", conversationId);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            }
        }

        internal async Task<int> CountMessagesCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                if (tx != null) cmd.Transaction = tx;
                cmd.CommandText = "SELECT COUNT(*) FROM Messages WHERE ConversationId = $cid;";
                cmd.Parameters.AddWithValue("$cid", conversationId);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            }
        }

        internal async Task<long> CountUserMessagesCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT COUNT(*) FROM Messages WHERE ConversationId = $cid AND Role = 'user';";
                cmd.Parameters.AddWithValue("$cid", conversationId);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            }
        }

        internal async Task<int> CountActiveGenerationsCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT COUNT(*) FROM Messages WHERE ConversationId = $cid AND Status IN " + ActiveStatuses + ";";
                cmd.Parameters.AddWithValue("$cid", conversationId);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            }
        }

        private async Task<bool> FinalizeAsync(
            string messageId,
            string model,
            Func<SqliteConnection, SqliteTransaction, string, string, CancellationToken, Task<int>> updateAction,
            CancellationToken ct)
        {
            return await _connections.RunWriteAsync(async (conn, tx, token) =>
            {
                string id = messageId;
                string now = SqliteConnectionManager.UtcNowIso();
                int changed = await updateAction(conn, tx, id, now, token).ConfigureAwait(false);
                if (changed > 0)
                {
                    string cid = await GetConversationIdOfMessageAsync(conn, tx, id, token).ConfigureAwait(false);
                    if (cid != null)
                    {
                        await _conversations.TouchConversationCoreAsync(conn, tx, cid, model, token).ConfigureAwait(false);
                    }
                }

                return changed > 0;
            }, ct).ConfigureAwait(false);
        }

        private static async Task<string> GetConversationIdOfMessageAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string messageId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT ConversationId FROM Messages WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", messageId);
                object v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                return v == null || v == DBNull.Value ? null : v.ToString();
            }
        }

        private static MessageRecord MapMessage(SqliteDataReader r)
        {
            return new MessageRecord
            {
                Id = r.GetString(0),
                ConversationId = r.GetString(1),
                Sequence = r.GetInt64(2),
                Role = r.GetString(3),
                Content = r.GetString(4),
                ReasoningContent = PersistenceSqlHelper.Str(r, 5),
                Status = r.GetString(6),
                Model = PersistenceSqlHelper.Str(r, 7),
                FinishReason = PersistenceSqlHelper.Str(r, 8),
                ErrorCategory = PersistenceSqlHelper.Str(r, 9),
                ErrorMessage = PersistenceSqlHelper.Str(r, 10),
                PromptTokens = r.IsDBNull(11) ? (long?)null : r.GetInt64(11),
                CompletionTokens = r.IsDBNull(12) ? (long?)null : r.GetInt64(12),
                TotalTokens = r.IsDBNull(13) ? (long?)null : r.GetInt64(13),
                CreatedUtc = r.GetString(14),
                UpdatedUtc = r.GetString(15),
                RequestId = PersistenceSqlHelper.Str(r, 16)
            };
        }
    }
}
