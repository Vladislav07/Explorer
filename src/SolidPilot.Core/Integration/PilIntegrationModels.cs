using System;
using System.Threading;

namespace SolidPilot.Core.Integration
{
    /// <summary>
    /// Trust/registration status of an adapter record (values of PilAdapters.Status, F.5.1).
    /// Real Active/Revoked records are produced only by an approved Pairing flow at later stages.
    /// </summary>
    public static class PilAdapterStatuses
    {
        public const string Active = "Active";
        public const string Revoked = "Revoked";

        public static bool IsKnown(string status)
        {
            return string.Equals(status, Active, StringComparison.Ordinal)
                || string.Equals(status, Revoked, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Operation statuses kept in session memory only (no SQLite table for operations at G-2).
    /// The four terminal values must match SolidPilot.Contracts.Pil.PilOperationStatuses byte-for-byte.
    /// </summary>
    public static class PilOperationStatuses
    {
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
        public const string Interrupted = "Interrupted";
        public const string Failed = "Failed";

        // Non-terminal in-session states only (never persisted to an operations table at G-2).
        public const string Active = "Active";
        public const string CancelRequested = "CancelRequested";

        public static bool IsTerminal(string status)
        {
            return string.Equals(status, Completed, StringComparison.Ordinal)
                || string.Equals(status, Cancelled, StringComparison.Ordinal)
                || string.Equals(status, Interrupted, StringComparison.Ordinal)
                || string.Equals(status, Failed, StringComparison.Ordinal);
        }

        public static bool IsKnown(string status)
        {
            return IsTerminal(status)
                || string.Equals(status, Active, StringComparison.Ordinal)
                || string.Equals(status, CancelRequested, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Command classification produced exclusively by Host/Core (PilCommandClassifier).
    /// The C# identifier is ReadOnly; the literal string value follows table C.7 ("Read-only").
    /// </summary>
    public static class PilCommandClassifications
    {
        public const string ReadOnly = "Read-only";
        public const string Mutating = "Mutating";
        public const string Unknown = "Unknown";

        public static bool IsKnown(string classification)
        {
            return string.Equals(classification, ReadOnly, StringComparison.Ordinal)
                || string.Equals(classification, Mutating, StringComparison.Ordinal)
                || string.Equals(classification, Unknown, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Canonical session registration states from plan E.1 (Revoked is a PilAdapters.Status value, not a session state).
    /// </summary>
    public static class PilSessionStates
    {
        public const string Authenticating = "Authenticating";
        public const string Registering = "Registering";
        public const string Ready = "Ready";
        public const string Disconnected = "Disconnected";

        public static bool IsKnown(string state)
        {
            return string.Equals(state, Authenticating, StringComparison.Ordinal)
                || string.Equals(state, Registering, StringComparison.Ordinal)
                || string.Equals(state, Ready, StringComparison.Ordinal)
                || string.Equals(state, Disconnected, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Minimal adapter registration record matching the five columns of PilAdapters (F.5.1).
    /// Plain in-memory model in Core; persistence is implemented outside Core at G-3.
    /// </summary>
    public sealed class PilAdapterRecord
    {
        public string AdapterId { get; set; }

        public string AdapterKind { get; set; }

        public string Status { get; set; }

        public string CreatedUtc { get; set; }

        public string UpdatedUtc { get; set; }
    }

    /// <summary>
    /// In-memory state of one operation within the current Host session only.
    /// Never saved to SQLite; discarded when the session/process ends.
    /// Classification must be supplied from PilCommandClassifier by Host/Core, never from client DTO flags.
    /// </summary>
    public sealed class PilActiveOperationState
    {
        public string OperationId { get; set; }

        public string RequestId { get; set; }

        public string CommandKind { get; set; }

        public string Classification { get; set; }

        public string Status { get; set; }

        public CancellationToken CancellationToken { get; set; }
    }
}
