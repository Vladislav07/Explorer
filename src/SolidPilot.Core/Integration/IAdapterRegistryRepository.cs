using System.Threading;
using System.Threading.Tasks;

namespace SolidPilot.Core.Integration
{
    /// <summary>
    /// Minimal repository abstraction for the adapter registry (PilAdapters).
    /// Interface only: no SQL, no SQLite types and no storage implementation in Core (implemented in ApplicationHost at G-3).
    /// Real adapter records are created/revoked only via an approved Pairing flow (not part of G-2).
    /// IOperationAuditRepository is intentionally not defined at this stage.
    /// </summary>
    public interface IAdapterRegistryRepository
    {
        /// <summary>
        /// Reads an adapter registration record by AdapterId, or returns null when no record exists.
        /// </summary>
        Task<PilAdapterRecord> GetAdapterAsync(string adapterId, CancellationToken cancellationToken);

        /// <summary>
        /// Saves (creates or updates) a PilAdapters record. Status must be Active or Revoked.
        /// </summary>
        Task SaveAdapterAsync(PilAdapterRecord record, CancellationToken cancellationToken);

        /// <summary>
        /// Sets Status to Active or Revoked (PilAdapterStatuses values) and returns true when a record was updated.
        /// </summary>
        Task<bool> SetAdapterStatusAsync(string adapterId, string status, CancellationToken cancellationToken);
    }
}
