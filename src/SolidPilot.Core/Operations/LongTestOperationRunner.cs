using System;
using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Core.Operations
{
    /// <summary>
    /// Deterministic long-running application operation used to verify async execution,
    /// progress reporting and cancellation. Independent of WPF, Named Pipes and AI providers.
    /// </summary>
    public static class LongTestOperationRunner
    {
        public static async Task RunAsync(
            int totalSteps,
            TimeSpan stepDelay,
            Func<int, Task> onStepCompletedAsync,
            CancellationToken cancellationToken)
        {
            if (totalSteps <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalSteps), "totalSteps must be positive.");
            }

            for (int step = 1; step <= totalSteps; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(stepDelay, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (onStepCompletedAsync != null)
                {
                    await onStepCompletedAsync(step).ConfigureAwait(false);
                }
            }
        }
    }
}
