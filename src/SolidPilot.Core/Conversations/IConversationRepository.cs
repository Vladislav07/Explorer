using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Core.Conversations
{
    /// <summary>
    /// Application-facing conversation repository abstraction. Implemented by ApplicationHost.
    /// Contains no SQLite or SQL types so Core stays independent of storage infrastructure.
    /// </summary>
    public interface IConversationRepository
    {
        Task<ConversationRecord> CreateConversationAsync(
            string conversationId,
            string title,
            string model,
            bool titleManuallySet,
            CancellationToken cancellationToken);

        Task<ConversationListPage> ListConversationsAsync(int limit, int offset, CancellationToken cancellationToken);

        Task<ConversationRecord> GetConversationAsync(string conversationId, CancellationToken cancellationToken);

        Task<bool> RenameConversationAsync(string conversationId, string newTitle, CancellationToken cancellationToken);

        Task<bool> DeleteConversationAsync(string conversationId, CancellationToken cancellationToken);
    }
}
