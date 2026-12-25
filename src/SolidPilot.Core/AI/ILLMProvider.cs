using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Core.AI
{
    /// <summary>
    /// Provider-agnostic contract for language model providers.
    /// Independent of HTTP, KIMI.AI formats, WPF, IPC and credential storage.
    /// </summary>
    public interface ILLMProvider
    {
        string ProviderId { get; }

        LlmProviderCapabilities Capabilities { get; }

        Task<LlmConnectionStatus> ValidateConnectionAsync(CancellationToken cancellationToken);

        Task<LlmCompletionResponse> SendMessageAsync(LlmCompletionRequest request, CancellationToken cancellationToken);

        IAsyncEnumerable<LlmStreamEvent> StreamMessageAsync(LlmCompletionRequest request, CancellationToken cancellationToken);
    }

    public sealed class LlmProviderCapabilities
    {
        public bool SupportsStreaming { get; set; }

        public bool ReportsTokenUsage { get; set; }

        public IReadOnlyList<string> SupportedRoles { get; set; }
    }
}
