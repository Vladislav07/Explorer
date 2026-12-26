using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Core.AI;

namespace SolidPilot.Core.Context
{
    /// <summary>
    /// Deterministic, offline conservative token estimator (no network, no external packages).
    /// Counts text tokens of Content and ReasoningContent (reasoning_content is really sent to KIMI on assistant history turns).
    /// Formula: ceil(chars * 0.6) per text field (approx. 1 token per 1.67 chars — conservative for dense/Cyrillic/code text).
    /// Does NOT include per-message API format overhead; that is added once explicitly by ContextBudgetManager.
    /// </summary>
    public sealed class LocalConservativeTokenEstimator : ITokenEstimator
    {
        public string MethodName => "LocalConservativeEstimateV1";

        public bool IsEstimated => true;

        public bool IncludesMessageFormatOverhead => false;

        public Task<long> EstimateTokensAsync(string model, IReadOnlyList<LlmMessage> messages, CancellationToken cancellationToken)
        {
            if (messages == null)
            {
                return Task.FromResult(0L);
            }

            long total = 0;
            for (int i = 0; i < messages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LlmMessage m = messages[i];
                if (m == null) continue;

                total += EstimateFieldTokens(m.Content);
                if (!string.IsNullOrEmpty(m.ReasoningContent))
                {
                    total += EstimateFieldTokens(m.ReasoningContent);
                }
            }

            return Task.FromResult(total);
        }

        private static long EstimateFieldTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0L;
            // ceil(len * 0.6) computed in integer long arithmetic: (len*6 + 9) / 10
            long len = text.Length;
            return (len * 6L + 9L) / 10L;
        }
    }
}
