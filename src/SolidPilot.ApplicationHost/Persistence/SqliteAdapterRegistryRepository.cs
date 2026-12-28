using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SolidPilot.Core.Integration;

namespace SolidPilot.ApplicationHost.Persistence
{
    /// <summary>
    /// SQLite repository for the adapter trust registry (PilAdapters, 5 columns) owned exclusively by ApplicationHost.
    /// Uses SqliteConnectionManager without nested Run* calls inside transaction callbacks (non-reentrant gate).
    /// Does not store secrets, PairingGrant, nonce or HMAC. Real records are produced only by an approved Pairing flow;
    /// this class provides storage mechanics only and never auto-restores a missing/revoked record on status update.
    /// </summary>
    public sealed class SqliteAdapterRegistryRepository : IAdapterRegistryRepository
    {
        private const string SelectColumns = "AdapterId, AdapterKind, Status, CreatedUtc, UpdatedUtc";

        private readonly SqliteConnectionManager _connections;

        public SqliteAdapterRegistryRepository(SqliteConnectionManager connections)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        }

        public Task<PilAdapterRecord> GetAdapterAsync(string adapterId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
            {
                return Task.FromResult<PilAdapterRecord>(null);
            }

            string id = adapterId;
            return _connections.RunReadAsync<PilAdapterRecord>((conn, ct) => GetCoreAsync(conn, null, id, ct), cancellationToken);
        }

        /// <summary>
        /// Creates or updates (Upsert, plan V1 line 973) a PilAdapters registration record in one committed transaction.
        /// AdapterKind and Status are passed to SQL as-is so SQLite CHECK constraints enforce their allowed values.
        /// On update the original CreatedUtc is preserved and UpdatedUtc is refreshed.
        /// </summary>
        public Task SaveAdapterAsync(PilAdapterRecord record, CancellationToken cancellationToken)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            if (string.IsNullOrWhiteSpace(record.AdapterId))
            {
                throw new ArgumentException("AdapterId must not be null, empty or whitespace.", nameof(record));
            }

            string id = record.AdapterId;
            string kind = record.AdapterKind;
            string status = record.Status;
            string now = SqliteConnectionManager.UtcNowIso();
            string created = string.IsNullOrWhiteSpace(record.CreatedUtc) ? now : record.CreatedUtc;
            string updated = string.IsNullOrWhiteSpace(record.UpdatedUtc) ? now : record.UpdatedUtc;

            return _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        INSERT INTO PilAdapters (AdapterId, AdapterKind, Status, CreatedUtc, UpdatedUtc)
                        VALUES ($id, $kind, $status, $created, $updated)
                        ON CONFLICT(AdapterId) DO UPDATE SET
                            AdapterKind = excluded.AdapterKind,
                            Status = excluded.Status,
                            UpdatedUtc = excluded.UpdatedUtc;";
                    cmd.Parameters.AddWithValue("$id", id);
                    cmd.Parameters.AddWithValue("$kind", (object)kind ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("$status", (object)status ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("$created", created);
                    cmd.Parameters.AddWithValue("$updated", updated);
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                return true;
            }, cancellationToken);
        }

        /// <summary>
        /// Updates Status to Active or Revoked and refreshes UpdatedUtc (moment of status change/revocation, F.5.1).
        /// Returns false if AdapterId is not registered (never inserts/creates a missing row).
        /// Invalid status values are rejected by SQLite CHECK constraint and rolled back by SqliteConnectionManager.
        /// </summary>
        public Task<bool> SetAdapterStatusAsync(string adapterId, string status, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
            {
                return Task.FromResult(false);
            }

            string id = adapterId;
            string st = status;
            string updatedUtc = SqliteConnectionManager.UtcNowIso();

            return _connections.RunWriteAsync(async (conn, tx, ct) =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE PilAdapters SET Status = $status, UpdatedUtc = $updated WHERE AdapterId = $id;";
                    cmd.Parameters.AddWithValue("$status", (object)st ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("$updated", updatedUtc);
                    cmd.Parameters.AddWithValue("$id", id);
                    int changed = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    return changed > 0;
                }
            }, cancellationToken);
        }

        private static async Task<PilAdapterRecord> GetCoreAsync(
            SqliteConnection conn,
            SqliteTransaction tx,
            string adapterId,
            CancellationToken ct)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT " + SelectColumns + " FROM PilAdapters WHERE AdapterId = $id;";
                cmd.Parameters.AddWithValue("$id", adapterId);
                using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        return null;
                    }

                    return new PilAdapterRecord
                    {
                        AdapterId = reader.GetString(0),
                        AdapterKind = reader.GetString(1),
                        Status = reader.GetString(2),
                        CreatedUtc = reader.GetString(3),
                        UpdatedUtc = reader.GetString(4)
                    };
                }
            }
        }
    }
}
