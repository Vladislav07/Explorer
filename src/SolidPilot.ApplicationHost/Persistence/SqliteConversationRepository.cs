using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.Core.Conversations;

namespace SolidPilot.ApplicationHost.Persistence
{
    public sealed class SqliteConversationRepository : IConversationRepository
    {
        private const string SelectColumns =
            "c.Id, c.Title, c.CreatedUtc, c.UpdatedUtc, c.LastMessageUtc, c.LastModel, c.TitleManuallySet, " +
            "(SELECT COUNT(*) FROM Messages m WHERE m.ConversationId = c.Id) AS MessageCount";

        private readonly SqliteConnectionManager _connections;

        public SqliteConversationRepository(SqliteConnectionManager connections)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        }

        public Task<ConversationRecord> CreateConversationAsync(
            string conversationId,
            string title,
            string model,
            bool titleManuallySet,
            CancellationToken cancellationToken)
        {
            string id = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunWriteAsync((conn, tx, ct) =>
                CreateConversationCoreAsync(conn, tx, id, title, model, titleManuallySet, ct), cancellationToken);
        }

        public Task<ConversationListPage> ListConversationsAsync(int limit, int offset, CancellationToken cancellationToken)
        {
            int safeLimit = limit <= 0 ? 200 : Math.Min(limit, 500);
            int safeOffset = Math.Max(0, offset);

            return _connections.RunReadAsync<ConversationListPage>(async (conn, ct) =>
            {
                var items = new List<ConversationRecord>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT " + SelectColumns + " FROM Conversations c ORDER BY c.UpdatedUtc DESC, c.Id LIMIT $limit OFFSET $offset;";
                    cmd.Parameters.AddWithValue("$limit", safeLimit);
                    cmd.Parameters.AddWithValue("$offset", safeOffset);
                    using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            items.Add(MapReader(reader));
                        }
                    }
                }

                int total;
                using (var countCmd = conn.CreateCommand())
                {
                    countCmd.CommandText = "SELECT COUNT(*) FROM Conversations;";
                    total = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
                }

                return new ConversationListPage
                {
                    Items = items,
                    TotalCount = total,
                    Offset = safeOffset,
                    Limit = safeLimit
                };
            }, cancellationToken);
        }

        public Task<ConversationRecord> GetConversationAsync(string conversationId, CancellationToken cancellationToken)
        {
            string id = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunReadAsync((conn, ct) => GetConversationCoreAsync(conn, null, id, ct), cancellationToken);
        }

        public Task<bool> RenameConversationAsync(string conversationId, string newTitle, CancellationToken cancellationToken)
        {
            string id = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            string cleanTitle = newTitle == null ? string.Empty : newTitle.Trim();
            return _connections.RunWriteAsync((conn, tx, ct) =>
                RenameConversationCoreAsync(conn, tx, id, cleanTitle, ct), cancellationToken);
        }

        public Task<bool> DeleteConversationAsync(string conversationId, CancellationToken cancellationToken)
        {
            string id = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            return _connections.RunWriteAsync((conn, tx, ct) =>
                DeleteConversationCoreAsync(conn, tx, id, ct), cancellationToken);
        }

        // ---------------- Internal transaction-scoped core methods (no SQL outside repository) ----------------

        internal async Task<ConversationRecord> CreateConversationCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedId,
            string title,
            string model,
            bool titleManuallySet,
            CancellationToken ct)
        {
            string now = SqliteConnectionManager.UtcNowIso();
            string cleanTitle = string.IsNullOrWhiteSpace(title)
                ? "Новый диалог"
                : PersistenceSqlHelper.SafeShort(title, 120);
            bool manual = titleManuallySet || !string.IsNullOrWhiteSpace(title);

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT OR IGNORE INTO Conversations
                    (Id, Title, TitleManuallySet, CreatedUtc, UpdatedUtc, LastMessageUtc, LastModel)
                    VALUES ($id, $title, $manual, $now, $now, NULL, $model);";
                cmd.Parameters.AddWithValue("$id", normalizedId);
                cmd.Parameters.AddWithValue("$title", cleanTitle);
                cmd.Parameters.AddWithValue("$manual", manual ? 1 : 0);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$model", PersistenceSqlHelper.Db(model));
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            return await GetConversationCoreAsync(conn, tx, normalizedId, ct).ConfigureAwait(false);
        }

        internal async Task<ConversationRecord> GetConversationCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                if (tx != null) cmd.Transaction = tx;
                cmd.CommandText = "SELECT " + SelectColumns + " FROM Conversations c WHERE c.Id = $id;";
                cmd.Parameters.AddWithValue("$id", normalizedId);
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        return MapReader(reader);
                    }

                    return null;
                }
            }
        }

        internal async Task<bool> RenameConversationCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedId,
            string cleanTitle,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE Conversations SET Title = $title, TitleManuallySet = 1, UpdatedUtc = $now WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$title", cleanTitle);
                cmd.Parameters.AddWithValue("$now", SqliteConnectionManager.UtcNowIso());
                cmd.Parameters.AddWithValue("$id", normalizedId);
                return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
            }
        }

        internal async Task<bool> DeleteConversationCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM Conversations WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$id", normalizedId);
                return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
            }
        }

        internal async Task UpdateAutoTitleCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string normalizedId,
            string autoTitle,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                // Does NOT set TitleManuallySet: manual rename always remains possible and overrides auto-title.
                cmd.CommandText = "UPDATE Conversations SET Title = $title WHERE Id = $id;";
                cmd.Parameters.AddWithValue("$title", autoTitle);
                cmd.Parameters.AddWithValue("$id", normalizedId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        internal async Task TouchConversationCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string conversationId,
            string lastModel,
            CancellationToken ct)
        {
            string now = SqliteConnectionManager.UtcNowIso();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                if (lastModel != null)
                {
                    cmd.CommandText = "UPDATE Conversations SET UpdatedUtc = $now, LastMessageUtc = $now, LastModel = $model WHERE Id = $cid;";
                    cmd.Parameters.AddWithValue("$model", lastModel);
                }
                else
                {
                    cmd.CommandText = "UPDATE Conversations SET UpdatedUtc = $now, LastMessageUtc = $now WHERE Id = $cid;";
                }

                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$cid", conversationId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        private static ConversationRecord MapReader(SqliteDataReader r)
        {
            return new ConversationRecord
            {
                Id = r.GetString(0),
                Title = r.GetString(1),
                CreatedUtc = r.GetString(2),
                UpdatedUtc = r.GetString(3),
                LastMessageUtc = PersistenceSqlHelper.Str(r, 4),
                LastModel = PersistenceSqlHelper.Str(r, 5),
                TitleManuallySet = r.GetInt64(6) != 0,
                MessageCount = (int)r.GetInt64(7)
            };
        }
    }
}
