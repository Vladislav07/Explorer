using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Core.AI;

namespace SolidPilot.Core.Context
{
    /// <summary>
    /// Provider-agnostic token estimation abstraction.
    /// Implementations may be local deterministic heuristics or official provider token-count endpoints.
    /// Budget selection depends ONLY on this interface and can swap implementations without changes.
    /// </summary>
    public interface ITokenEstimator
    {
        string MethodName { get; }

        // True when the returned number is an estimate (including server-side estimate endpoints), false only for exact proven counts.
        bool IsEstimated { get; }

        // True when returned token count ALREADY includes API message formatting overhead (then budget manager must not add it again).
        bool IncludesMessageFormatOverhead { get; }

        Task<long> EstimateTokensAsync(string model, IReadOnlyList<LlmMessage> messages, CancellationToken cancellationToken);
    }
}
