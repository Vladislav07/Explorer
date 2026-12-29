using System.Threading;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Read-only snapshot of Source Application status collected on the STA thread via ICadStatusSource.
    /// Contains only read-only values; never carries permission or mutating flags.
    /// </summary>
    public sealed class CadStatusSnapshot
    {
        public string SwRevision { get; set; }
        public int? SwProcessId { get; set; }
        public bool? StartupCompleted { get; set; }
        public bool? CommandInProgress { get; set; }
        public string ActiveDocumentTitle { get; set; }
        public string ActiveDocumentKind { get; set; }
        public bool? ActiveDocumentSaveFlag { get; set; }
    }

    /// <summary>
    /// Seam between production AddIn session/transport logic and Source Application data.
    /// Implementations must be called on the AddIn STA dispatcher thread (both status read and session state sync).
    /// </summary>
    public interface ICadStatusSource
    {
        /// <summary>
        /// Reads read-only status synchronously on the STA thread. Cancellable work checks cancellationToken;
        /// an uninterruptible step may return a snapshot ignoring cancellation — AddIn still suppresses post-loss actions.
        /// </summary>
        CadStatusSnapshot GetStatusSnapshot(CancellationToken cancellationToken, bool includeActiveDocument);

        /// <summary>
        /// Explicit read-only state reconciliation check of Source Application before admission to Ready.
        /// Invoked once per new-session admission, never for auto-retrying commands.
        /// </summary>
        bool VerifyStateForNewSession(out string failureReason);
    }
}
