using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SolidPilot.ApplicationHost.Persistence
{
    /// <summary>
    /// Owns SQLite connection string, PRAGMA settings per opened connection and process-wide DB access gate.
    /// Inside a transaction callback NEVER call public Run* methods of this manager again (non-reentrant gate);
    /// use the provided (connection, transaction) directly via repository internal core methods.
    /// </summary>
    public sealed class SqliteConnectionManager
    {
        public const int BusyTimeoutMilliseconds = 5000;

        private readonly string _connectionString;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

        public string DatabaseFilePath { get; }

        public SqliteConnectionManager(string databasePath)
        {
            DatabaseFilePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = true,
                DefaultTimeout = BusyTimeoutMilliseconds / 1000
            };
            _connectionString = builder.ConnectionString;
        }

        public static string UtcNowIso()
        {
            return DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        }

        public async Task<T> RunExclusiveConnectionAsync<T>(
            Func<SqliteConnection, CancellationToken, Task<T>> action,
            CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using (var conn = new SqliteConnection(_connectionString))
                {
                    await OpenAndConfigureAsync(conn, cancellationToken).ConfigureAwait(false);
                    return await action(conn, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<T> RunReadAsync<T>(
            Func<SqliteConnection, CancellationToken, Task<T>> action,
            CancellationToken cancellationToken)
        {
            return await RunExclusiveConnectionAsync(action, cancellationToken).ConfigureAwait(false);
        }

        public async Task<T> RunWriteAsync<T>(
            Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<T>> action,
            CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            SqliteTransaction tx = null;
            try
            {
                using (var conn = new SqliteConnection(_connectionString))
                {
                    await OpenAndConfigureAsync(conn, cancellationToken).ConfigureAwait(false);
                    // deferred: false => BEGIN IMMEDIATE (acquire write lock up front for multi-row invariants).
                    tx = conn.BeginTransaction(false);
                    T result = await action(conn, tx, cancellationToken).ConfigureAwait(false);
                    tx.Commit();
                    tx.Dispose();
                    tx = null;
                    return result;
                }
            }
            catch
            {
                if (tx != null)
                {
                    try { tx.Rollback(); } catch { }
                    try { tx.Dispose(); } catch { }
                }

                throw;
            }
            finally
            {
                _gate.Release();
            }
        }

        private static async Task OpenAndConfigureAsync(SqliteConnection conn, CancellationToken cancellationToken)
        {
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
