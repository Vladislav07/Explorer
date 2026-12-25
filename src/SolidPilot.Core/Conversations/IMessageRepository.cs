using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Core.Conversations
{
    /// <summary>
    /// Message repository abstraction for ApplicationHost persistence layer.
    /// Pure Core types and CancellationToken; no SQLite/SQL dependencies.
    /// </summary>
    public interface IMessageRepository
    {
        Task<MessageRecord> SaveUserMessageAsync(string conversationId, string content, CancellationToken cancellationToken);

        Task<MessageRecord> CreateAssistantMessageAsync(
            string conversationId,
            string model,
            string requestId,
            string initialStatus,
            CancellationToken cancellationToken);

        Task<bool> UpdateAssistantContentAsync(
            string messageId,
            string content,
            string reasoningContent,
            CancellationToken cancellationToken);

        Task<bool> CompleteAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string finishReason,
            long? promptTokens,
            long? completionTokens,
            long? totalTokens,
            CancellationToken cancellationToken);

        Task<bool> CancelAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            CancellationToken cancellationToken);

        Task<bool> FailAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string errorCategory,
            string errorMessage,
            CancellationToken cancellationToken);

        Task<bool> InterruptAssistantMessageAsync(
            string messageId,
            string content,
            string reasoningContent,
            string model,
            string errorMessage,
            CancellationToken cancellationToken);

        Task<int> RecoverInterruptedMessagesAsync(CancellationToken cancellationToken);

        Task<List<MessageRecord>> GetMessagesPageAsync(string conversationId, int limit, int offset, CancellationToken cancellationToken);

        Task<int> CountMessagesAsync(string conversationId, CancellationToken cancellationToken);

        Task<MessageRecord> GetByRequestIdAsync(string requestId, string role, CancellationToken cancellationToken);

        Task<List<MessageRecord>> GetCompletedForContextAsync(string conversationId, int maxMessages, CancellationToken cancellationToken);
    }
}
