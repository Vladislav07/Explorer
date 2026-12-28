using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SolidPilot.ApplicationHost.Persistence
{
    public sealed class SchemaMigrator
    {
        public const int CurrentSchemaVersion = 2;

        public async Task<int> MigrateAsync(SqliteConnection conn, CancellationToken cancellationToken)
        {
            long version;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                object raw = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                version = raw == null || raw == DBNull.Value ? 0L : Convert.ToInt64(raw);
            }

            if (version > CurrentSchemaVersion)
            {
                throw new InvalidOperationException(
                    "Database schema version " + version + " is newer than supported " + CurrentSchemaVersion + ".");
            }

            while (version < CurrentSchemaVersion)
            {
                if (version == 0)
                {
                    using (var tx = conn.BeginTransaction(false))
                    {
                        try
                        {
                            await ApplyVersion1Async(conn, tx, cancellationToken).ConfigureAwait(false);
                            using (var pragma = conn.CreateCommand())
                            {
                                pragma.Transaction = tx;
                                pragma.CommandText = "PRAGMA user_version = 1;";
                                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                            }

                            tx.Commit();
                        }
                        catch
                        {
                            try { tx.Rollback(); } catch { }
                            throw;
                        }
                    }

                    version = 1;
                }
                else if (version == 1)
                {
                    using (var tx = conn.BeginTransaction(false))
                    {
                        try
                        {
                            await ApplyVersion2Async(conn, tx, cancellationToken).ConfigureAwait(false);
                            using (var pragma = conn.CreateCommand())
                            {
                                pragma.Transaction = tx;
                                pragma.CommandText = "PRAGMA user_version = 2;";
                                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                            }

                            tx.Commit();
                        }
                        catch
                        {
                            try { tx.Rollback(); } catch { }
                            throw;
                        }
                    }

                    version = 2;
                }
                else
                {
                    throw new InvalidOperationException("Unsupported schema migration step from version " + version + ".");
                }
            }

            return (int)version;
        }

        private static async Task ApplyVersion1Async(
            SqliteConnection conn,
            SqliteTransaction tx,
            CancellationToken cancellationToken)
        {
            string[] statements =
            {
                @"CREATE TABLE Conversations (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Title TEXT NOT NULL DEFAULT 'Новый диалог',
                    TitleManuallySet INTEGER NOT NULL DEFAULT 0 CHECK (TitleManuallySet IN (0, 1)),
                    CreatedUtc TEXT NOT NULL,
                    UpdatedUtc TEXT NOT NULL,
                    LastMessageUtc TEXT NULL,
                    LastModel TEXT NULL
                );",

                "CREATE INDEX IX_Conversations_UpdatedUtc ON Conversations (UpdatedUtc DESC, Id);",

                @"CREATE TABLE Messages (
                    Id TEXT NOT NULL PRIMARY KEY,
                    ConversationId TEXT NOT NULL,
                    [Sequence] INTEGER NOT NULL CHECK ([Sequence] > 0),
                    Role TEXT NOT NULL CHECK (Role IN ('system', 'user', 'assistant')),
                    Content TEXT NOT NULL DEFAULT '',
                    ReasoningContent TEXT NULL,
                    Status TEXT NOT NULL CHECK (Status IN ('Pending', 'Streaming', 'Completed', 'Cancelled', 'Failed', 'Interrupted')),
                    Model TEXT NULL,
                    FinishReason TEXT NULL,
                    ErrorCategory TEXT NULL,
                    ErrorMessage TEXT NULL,
                    PromptTokens INTEGER NULL,
                    CompletionTokens INTEGER NULL,
                    TotalTokens INTEGER NULL,
                    CreatedUtc TEXT NOT NULL,
                    UpdatedUtc TEXT NOT NULL,
                    RequestId TEXT NULL,
                    FOREIGN KEY (ConversationId) REFERENCES Conversations (Id) ON DELETE CASCADE ON UPDATE RESTRICT,
                    CONSTRAINT UQ_Messages_Conversation_Sequence UNIQUE (ConversationId, [Sequence])
                );",

                @"CREATE UNIQUE INDEX UX_Messages_AssistantRequestId
                    ON Messages (RequestId)
                    WHERE Role = 'assistant' AND RequestId IS NOT NULL;",

                "CREATE INDEX IX_Messages_Status ON Messages (Status);"
            };

            foreach (string sql in statements)
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // Foundation V1 G-3 (F.5.1): single table PilAdapters with exactly 5 columns and no extra indexes.
        // PilOperations is intentionally not created in Foundation V1 (deferred by OQ-V1-02).
        private static async Task ApplyVersion2Async(
            SqliteConnection conn,
            SqliteTransaction tx,
            CancellationToken cancellationToken)
        {
            const string sql = @"CREATE TABLE PilAdapters (
                AdapterId TEXT NOT NULL PRIMARY KEY,
                AdapterKind TEXT NOT NULL CHECK (AdapterKind = 'solidworks'),
                Status TEXT NOT NULL CHECK (Status IN ('Active', 'Revoked')),
                CreatedUtc TEXT NOT NULL,
                UpdatedUtc TEXT NOT NULL
            );";

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
