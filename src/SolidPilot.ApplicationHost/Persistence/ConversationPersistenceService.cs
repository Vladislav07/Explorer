using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Core.AI;
using SolidPilot.Core.Conversations;

namespace SolidPilot.ApplicationHost.Persistence
{
    /// <summary>
    /// Application service orchestrating conversation and message repositories in transactions.
    /// Contains NO SQL: all SQL lives in SqliteConversationRepository and SqliteMessageRepository.
    /// Centralizes Host-side context window policy (MaxContextMessages = 24 user/assistant turns by default).
    /// </summary>
    public sealed class ConversationPersistenceService
    {
        public const int DefaultContextLimit = 24;
        public const int DefaultPageLimit = 50;
        public const int MaxPageLimit = 200;
        public const int MaxListLimit = 500;
        public const int MaxPageCharacterBudget = 400000;
        public const int MaxUserMessageLength = 64000;
        public const int MaxTitleLength = 120;
        public const int AutoTitleLength = 50;

        private readonly DatabaseInitializer _initializer;
        private readonly SqliteConnectionManager _connections;
        private readonly SqliteConversationRepository _conversations;
        private readonly SqliteMessageRepository _messages;

        public ConversationPersistenceService(
            DatabaseInitializer initializer,
            SqliteConnectionManager connections,
            SqliteConversationRepository conversations,
            SqliteMessageRepository messages)
        {
            _initializer = initializer ?? throw new ArgumentNullException(nameof(initializer));
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
            _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        }

        public string DatabaseFilePath => _connections.DatabaseFilePath;

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            await _initializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
            int recovered = await RecoverInterruptedMessagesAsync(cancellationToken).ConfigureAwait(false);
            Diagnostics.DiagnosticLogger.Write(
                "db_initialized",
                "Ok",
                null,
                "schema=" + SchemaMigrator.CurrentSchemaVersion + ", recoveredInterrupted=" + recovered);
        }

        public async Task<int> RecoverInterruptedMessagesAsync(CancellationToken cancellationToken)
        {
            return await _messages.RecoverInterruptedMessagesAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task<ConversationRecord> CreateConversationAsync(
            string conversationId,
            string title,
            string model,
            CancellationToken cancellationToken)
        {
            string id = string.IsNullOrWhiteSpace(conversationId)
                ? Guid.NewGuid().ToString("D").ToLowerInvariant()
                : PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            bool manual = !string.IsNullOrWhiteSpace(title);
            return _conversations.CreateConversationAsync(id, title, model, manual, cancellationToken);
        }

        public async Task<ConversationListPage> ListConversationsAsync(int? limit, int? offset, CancellationToken cancellationToken)
        {
            int l = limit.HasValue && limit.Value > 0 ? Math.Min(limit.Value, MaxListLimit) : 200;
            int o = offset.HasValue && offset.Value > 0 ? offset.Value : 0;
            return await _conversations.ListConversationsAsync(l, o, cancellationToken).ConfigureAwait(false);
        }

        public async Task<ConversationHistoryPage> GetConversationAsync(
            string conversationId,
            int? limit,
            int? offset,
            CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            int l = limit.HasValue && limit.Value > 0 ? Math.Min(limit.Value, MaxPageLimit) : DefaultPageLimit;

            return await _connections.RunReadAsync(async (conn, ct) =>
            {
                var conv = await _conversations.GetConversationCoreAsync(conn, null, cid, ct).ConfigureAwait(false);
                if (conv == null)
                {
                    throw new ConversationPersistenceException("ConversationNotFound", "Диалог не найден в локальной истории.");
                }

                int total = await _messages.CountMessagesCoreAsync(conn, null, cid, ct).ConfigureAwait(false);
                int startOffset = offset.HasValue
                    ? Math.Min(Math.Max(0, offset.Value), total)
                    : Math.Max(0, total - l);

                var fetched = await _messages.GetPageCoreAsync(conn, null, cid, l, startOffset, ct).ConfigureAwait(false);

                    // Enforce byte-safe budget well below 1 MiB frame (tail-keep so newest context stays).
                    int budgetUsed = 0;
                    int keepFromIndex = 0;
                    for (int i = fetched.Count - 1; i >= 0; i--)
                    {
                        int len = (fetched[i].Content?.Length ?? 0) + (fetched[i].ReasoningContent?.Length ?? 0);
                        if (i != fetched.Count - 1 && budgetUsed + len > MaxPageCharacterBudget)
                        {
                            keepFromIndex = i + 1;
                            break;
                        }

                        budgetUsed += len;
                        keepFromIndex = i;
                    }

                    var kept = fetched.GetRange(keepFromIndex, fetched.Count - keepFromIndex);
                    int actualOffset = startOffset + keepFromIndex;

                    return new ConversationHistoryPage
                    {
                        Conversation = conv,
                        Messages = kept,
                        TotalMessages = total,
                        Offset = actualOffset,
                        HasMore = actualOffset > 0
                    };
            }, cancellationToken).ConfigureAwait(false);
        }

        public async Task<ConversationRecord> RenameConversationAsync(string conversationId, string title, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            string clean = CollapseWhitespace(title);
            if (clean.Length == 0)
            {
                throw new ConversationPersistenceException("InvalidTitle", "Заголовок диалога не может быть пустым.");
            }

            clean = TruncateSafe(clean, MaxTitleLength);
            bool ok = await _conversations.RenameConversationAsync(cid, clean, cancellationToken).ConfigureAwait(false);
            if (!ok)
            {
                throw new ConversationPersistenceException("ConversationNotFound", "Диалог для переименования не найден.");
            }

            return await _conversations.GetConversationAsync(cid, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> DeleteConversationAsync(string conversationId, CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");

            return await _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                var conv = await _conversations.GetConversationCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
                if (conv == null)
                {
                    return false;
                }

                int active = await _messages.CountActiveGenerationsCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
                if (active > 0)
                {
                    throw new ConversationPersistenceException(
                        "ConversationBusy",
                        "Нельзя удалить диалог во время активной генерации. Сначала отмените или дождитесь ответа.");
                }

                return await _conversations.DeleteConversationCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Atomically persists user message and Pending AI message inside one transaction,
        /// enforces idempotency by RequestId and single active generation per conversation.
        /// </summary>
        public async Task<ConversationTurnStart> BeginTurnAsync(
            string conversationId,
            string userMessage,
            string model,
            string requestId,
            CancellationToken cancellationToken)
        {
            string cid = PersistenceSqlHelper.NormalizeId(conversationId, "ConversationId");
            string cleanUser = (userMessage ?? string.Empty).Trim();

            if (cleanUser.Length == 0)
            {
                return FailTurn("InvalidUserMessage", "Пустое сообщение пользователя не может быть отправлено.");
            }

            if (cleanUser.Length > MaxUserMessageLength)
            {
                return FailTurn("InvalidUserMessage", "Сообщение слишком длинное (максимум " + MaxUserMessageLength + " символов).");
            }

            if (string.IsNullOrWhiteSpace(requestId) || string.IsNullOrWhiteSpace(model))
            {
                return FailTurn("InvalidUserMessage", "RequestId и Model обязательны для отправки сообщения.");
            }

            return await _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                var conv = await _conversations.GetConversationCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
                if (conv == null)
                {
                    return FailTurn("ConversationNotFound", "Диалог не найден в локальной истории. Создайте или откройте диалог.");
                }

                var existing = await _messages.GetByRequestIdCoreAsync(conn, tx, requestId, LlmRoles.Assistant, ct).ConfigureAwait(false);
                if (existing != null)
                {
                    return new ConversationTurnStart
                    {
                        Success = false,
                        ErrorCode = "DuplicateRequestId",
                        ErrorMessage = "Запрос с таким RequestId уже был принят и сохранён (повторная обработка запрещена).",
                        AssistantMessageId = existing.Id
                    };
                }

                int active = await _messages.CountActiveGenerationsCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
                if (active > 0)
                {
                    return FailTurn("ConversationBusy", "В этом диалоге уже идёт генерация ответа. Дождитесь её или отмените.");
                }

                long userCountBefore = await _messages.CountUserMessagesCoreAsync(conn, tx, cid, ct).ConfigureAwait(false);
                var userRow = await _messages.InsertUserCoreAsync(conn, tx, cid, cleanUser, requestId, ct).ConfigureAwait(false);
                var aiRow = await _messages.InsertAssistantCoreAsync(
                    conn, tx, cid, model, requestId, ConversationMessageStatuses.Pending, ct).ConfigureAwait(false);

                await _conversations.TouchConversationCoreAsync(conn, tx, cid, model, ct).ConfigureAwait(false);

                bool titleChanged = false;
                string title = conv.Title;
                if (!conv.TitleManuallySet && userCountBefore == 0)
                {
                    string autoTitle = BuildAutoTitle(cleanUser);
                    if (!string.Equals(autoTitle, conv.Title, StringComparison.Ordinal))
                    {
                        await _conversations.UpdateAutoTitleCoreAsync(conn, tx, cid, autoTitle, ct).ConfigureAwait(false);
                        title = autoTitle;
                        titleChanged = true;
                    }
                }

                return new ConversationTurnStart
                {
                    Success = true,
                    UserMessageId = userRow.Id,
                    AssistantMessageId = aiRow.Id,
                    TitleChanged = titleChanged,
                    Title = title
                };
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Loads bounded model context from SQLite (Completed user/assistant turns only, chronological order).
        /// </summary>
        public async Task<List<LlmMessage>> GetModelContextAsync(
            string conversationId,
            int maxMessages,
            CancellationToken cancellationToken)
        {
            int maxTurns = maxMessages > 0 ? maxMessages : DefaultContextLimit;
            var records = await _messages.GetCompletedForContextAsync(conversationId, maxTurns, cancellationToken).ConfigureAwait(false);
            var result = new List<LlmMessage>(records.Count);
            foreach (var r in records)
            {
                result.Add(new LlmMessage
                {
                    Role = r.Role,
                    Content = r.Content,
                    ReasoningContent = r.Role == LlmRoles.Assistant ? r.ReasoningContent : null
                });
            }

            return result;
        }

        public static string BuildAutoTitle(string text)
        {
            string collapsed = CollapseWhitespace(text);
            if (collapsed.Length == 0) return "Новый диалог";
            if (collapsed.Length <= AutoTitleLength) return collapsed;

            int cut = AutoTitleLength;
            if (cut > 0 && char.IsHighSurrogate(collapsed[cut - 1])) cut--;
            return collapsed.Substring(0, cut).TrimEnd() + "…";
        }

        private static string CollapseWhitespace(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return string.Join(" ", value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        }

        private static string TruncateSafe(string s, int max)
        {
            if (s.Length <= max) return s;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut);
        }

        // ---------------- Streaming persistence entry points for ChatCommandProcessor ----------------

        public Task<bool> SaveAssistantCheckpointAsync(
            string messageId, string content, string reasoningContent, CancellationToken cancellationToken)
        {
            return _messages.UpdateAssistantContentAsync(messageId, content, reasoningContent, cancellationToken);
        }

        public Task<bool> CompleteAssistantAsync(
            string messageId, string content, string reasoningContent, string model, string finishReason,
            long? promptTokens, long? completionTokens, long? totalTokens, CancellationToken cancellationToken)
        {
            return _messages.CompleteAssistantMessageAsync(
                messageId, content, reasoningContent, model, finishReason, promptTokens, completionTokens, totalTokens, cancellationToken);
        }

        public Task<bool> CancelAssistantAsync(
            string messageId, string content, string reasoningContent, string model, CancellationToken cancellationToken)
        {
            return _messages.CancelAssistantMessageAsync(messageId, content, reasoningContent, model, cancellationToken);
        }

        public Task<bool> FailAssistantAsync(
            string messageId, string content, string reasoningContent, string model,
            string errorCategory, string errorMessage, CancellationToken cancellationToken)
        {
            return _messages.FailAssistantMessageAsync(
                messageId, content, reasoningContent, model, errorCategory, errorMessage, cancellationToken);
        }

        public Task<bool> InterruptAssistantAsync(
            string messageId, string content, string reasoningContent, string model,
            string errorMessage, CancellationToken cancellationToken)
        {
            return _messages.InterruptAssistantMessageAsync(
                messageId, content, reasoningContent, model, errorMessage, cancellationToken);
        }

        private static ConversationTurnStart FailTurn(string code, string message)
        {
            return new ConversationTurnStart { Success = false, ErrorCode = code, ErrorMessage = message };
        }
    }
}
