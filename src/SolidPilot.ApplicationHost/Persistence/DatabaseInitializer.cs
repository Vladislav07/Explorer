using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SolidPilot.ApplicationHost.Persistence
{
    public sealed class DatabaseInitializer
    {
        private readonly SqliteConnectionManager _connections;
        private readonly SchemaMigrator _migrator;

        public DatabaseInitializer(SqliteConnectionManager connections, SchemaMigrator migrator)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _migrator = migrator ?? throw new ArgumentNullException(nameof(migrator));
        }

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            DatabasePaths.EnsureDirectoryFor(_connections.DatabaseFilePath);

            await _connections.RunExclusiveConnectionAsync<bool>(async (conn, ct) =>
            {
                string journalMode;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA journal_mode = WAL;";
                    object result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    journalMode = result == null ? string.Empty : result.ToString();
                }

                if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("SQLite could not enable WAL journal mode (reported '" + journalMode + "').");
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA synchronous = NORMAL;";
                    await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await _migrator.MigrateAsync(conn, ct).ConfigureAwait(false);

                using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.CommandText = "PRAGMA quick_check;";
                    object check = await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    string checkText = check == null ? string.Empty : check.ToString();
                    if (!string.Equals(checkText, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("SQLite quick_check failed: " + checkText);
                    }
                }

                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
