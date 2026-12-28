using System;

namespace SolidPilot.Core.Integration
{
    /// <summary>
    /// Minimal in-memory operation status transition rules for one Host session.
    /// Terminal statuses (Completed, Cancelled, Interrupted, Failed) never leave terminal state,
    /// never transition to another terminal state and reject late completions without mutating state.
    /// No queues, leases, retries or automatic restarts exist here.
    /// </summary>
    public static class PilSessionOperationRules
    {
        public static bool IsTerminal(string status)
        {
            return PilOperationStatuses.IsTerminal(status);
        }

        /// <summary>
        /// Returns true only if currentStatus and nextStatus are known, non-terminal-to-anything rules hold,
        /// and the transition never reactivates an operation (target Active is never allowed).
        /// </summary>
        public static bool CanTransition(string currentStatus, string nextStatus)
        {
            if (!PilOperationStatuses.IsKnown(currentStatus) || !PilOperationStatuses.IsKnown(nextStatus))
            {
                return false;
            }

            // Terminal states are final: no exit to Active, CancelRequested, same terminal or another terminal.
            if (IsTerminal(currentStatus))
            {
                return false;
            }

            // Never return an operation to Active.
            if (string.Equals(nextStatus, PilOperationStatuses.Active, StringComparison.Ordinal))
            {
                return false;
            }

            // Active -> CancelRequested (cancellation request in flight).
            if (string.Equals(currentStatus, PilOperationStatuses.Active, StringComparison.Ordinal)
                && string.Equals(nextStatus, PilOperationStatuses.CancelRequested, StringComparison.Ordinal))
            {
                return true;
            }

            // Active or CancelRequested -> any of the 4 terminal statuses.
            return IsTerminal(nextStatus);
        }

        /// <summary>
        /// Applies a transition in place only when CanTransition is true; otherwise returns false and leaves Status unchanged.
        /// Repeated completion of an already-terminal operation is idempotent in effect (returns false, status preserved).
        /// </summary>
        public static bool TryTransition(PilActiveOperationState operation, string nextStatus)
        {
            if (operation == null || !CanTransition(operation.Status, nextStatus))
            {
                return false;
            }

            operation.Status = nextStatus;
            return true;
        }

        /// <summary>
        /// Guards against a response arriving for a different OperationId: only matching operationId may complete the state.
        /// </summary>
        public static bool TryTransition(PilActiveOperationState operation, string operationId, string nextStatus)
        {
            if (operation == null
                || string.IsNullOrWhiteSpace(operationId)
                || !string.Equals(operation.OperationId, operationId, StringComparison.Ordinal))
            {
                return false;
            }

            return TryTransition(operation, nextStatus);
        }

        /// <summary>
        /// Automatic retry/re-execution is never allowed at any operation status (Foundation and AC-01).
        /// </summary>
        public static bool IsAutomaticRetryAllowed(PilActiveOperationState operation)
        {
            return false;
        }
    }
}
