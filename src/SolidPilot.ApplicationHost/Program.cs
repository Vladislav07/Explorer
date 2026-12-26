using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Context;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Ipc;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.ApplicationHost
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            string pipeName = IpcDefaults.PipeName;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
                {
                    pipeName = args[i + 1];
                }
            }

            KimiProviderOptions options = KimiProviderOptions.Load();
            if (!KimiProviderOptions.IsValidBaseUrl(options.BaseUrl, out string urlError))
            {
                DiagnosticLogger.Write("invalid_base_url", "Configuration", null, urlError);
                Console.Error.WriteLine("[Host] Invalid BaseUrl (" + urlError + ") — falling back to default HTTPS endpoint.");
                options.BaseUrl = KimiProviderOptions.DefaultBaseUrl;
            }

            using (var handler = new HttpClientHandler
            {
                // Never follow redirects with Bearer token to another host.
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            })
            using (var httpClient = new HttpClient(handler, disposeHandler: true)
            {
                // Per-request CancellationToken timeouts are applied inside KimiProvider for precise Timeout vs Cancel mapping.
                Timeout = System.Threading.Timeout.InfiniteTimeSpan
            })
            using (var shutdownCts = new CancellationTokenSource())
            {
                var kimiProvider = new KimiProvider(httpClient, options);
                ConversationPersistenceService persistenceService = null;

                try
                {
                    SQLitePCL.Batteries_V2.Init();
                    string dbPath = DatabasePaths.ResolveDatabasePath();
                    var connManager = new SqliteConnectionManager(dbPath);
                    var convRepo = new SqliteConversationRepository(connManager);
                    var msgRepo = new SqliteMessageRepository(connManager, convRepo);
                    var initializer = new DatabaseInitializer(connManager, new SchemaMigrator());
                    var candidate = new ConversationPersistenceService(initializer, connManager, convRepo, msgRepo);
                    candidate.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
                    persistenceService = candidate;
                    Console.WriteLine("[Host] SQLite persistence ready (schema v" + SchemaMigrator.CurrentSchemaVersion + ").");
                }
                catch (Exception dbEx)
                {
                    int? sqliteCode = dbEx is Microsoft.Data.Sqlite.SqliteException se ? (int?)se.SqliteErrorCode : null;
                    DiagnosticLogger.Write("sqlite_init_failed", dbEx.GetType().Name, sqliteCode, null);
                    Console.Error.WriteLine("[Host] SQLite persistence unavailable (" + dbEx.GetType().Name + ") — Host continues with chat/history storage disabled.");
                    persistenceService = null;
                }

                Console.CancelKeyPress += (sender, e) =>
                {
                    e.Cancel = true;
                    shutdownCts.Cancel();
                };

                var modelLimits = new ModelContextLimitResolver(options);
                var tokenEstimator = new KimiTokenEstimator(httpClient, options);
                var server = new IpcServer(pipeName, shutdownCts, kimiProvider, options, persistenceService, modelLimits, tokenEstimator);
                Console.WriteLine("[Host] Starting SolidPilot Application Host (.NET " +
                    Environment.Version + "), pipe=" + pipeName + ", BaseUrl=" + options.BaseUrl);

                try
                {
                    server.RunAsync(shutdownCts.Token).GetAwaiter().GetResult();
                    Console.WriteLine("[Host] Stopped cleanly.");
                    return 0;
                }
                catch (OperationCanceledException)
                {
                    Console.WriteLine("[Host] Stopped via cancellation.");
                    return 0;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.Write("host_fatal_error", ex.GetType().Name, null, null);
                    Console.Error.WriteLine("[Host] Fatal startup/runtime error: " + ex.Message);
                    return 1;
                }
            }
        }
    }
}
