using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Context;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Ipc;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Core.Integration;

namespace SolidPilot.ApplicationHost
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            string pipeName = IpcDefaults.PipeName;
            string bridgePipeName = PilProtocol.HostBridgePipeName;
            string addinPipeName = PilProtocol.SwAddInPipeName;
            string bridgeExePath = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (i + 1 >= args.Length) break;
                if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
                {
                    pipeName = args[i + 1];
                }
                else if (string.Equals(args[i], "--bridge-pipe", StringComparison.OrdinalIgnoreCase))
                {
                    bridgePipeName = args[i + 1];
                }
                else if (string.Equals(args[i], "--addin-pipe", StringComparison.OrdinalIgnoreCase))
                {
                    addinPipeName = args[i + 1];
                }
                else if (string.Equals(args[i], "--bridge-exe", StringComparison.OrdinalIgnoreCase))
                {
                    bridgeExePath = args[i + 1];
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
                SqliteConnectionManager connManager = null;

                try
                {
                    SQLitePCL.Batteries_V2.Init();
                    string dbPath = DatabasePaths.ResolveDatabasePath();
                    connManager = new SqliteConnectionManager(dbPath);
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
                    // G-4 Foundation V1: dedicated PIL Host<->Bridge pipe beside unchanged UI IpcServer.
                    // TestOnly handshake/consent is hard-gated to SolidPilot.Test.* pipe names; production pipe names
                    // get no test secret store and no consent provider (Default Deny, never auto-Ready, never writes trust).
                    bool testBridgeMode = bridgePipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal);
                    IAdapterSecretStore bridgeSecretStore = testBridgeMode ? new PilTestFixtureSecretStore() : null;
                    IPairingConsentProvider bridgeConsent = testBridgeMode ? new TestOnlyPairingConsentProvider(bridgePipeName) : null;
                    var adapterRegistry = connManager != null ? new SqliteAdapterRegistryRepository(connManager) : null;
                    var bridgeRules = new List<PilPermissionRule>
                    {
                        new PilPermissionRule { Command = "Diagnostic.Ping", Effect = "Allow", Scope = PilPermissionScopes.Session },
                        new PilPermissionRule { Command = "Diagnostic.GetCadStatus", Effect = "Allow", Scope = PilPermissionScopes.ActiveDocument }
                    };
                    var bridgeServerOptions = new PilBridgeServerOptions
                    {
                        ExpectedClientImagePath = (!string.IsNullOrWhiteSpace(bridgeExePath) && System.IO.File.Exists(bridgeExePath)) ? bridgeExePath : null
                    };
                    var handshakeService = new PilHandshakeService(bridgeSecretStore);
                    var bridgeServer = new PilBridgeServer(bridgePipeName, (stream, token) => new PilBridgeSession(
                        stream,
                        bridgePipeName,
                        handshakeService,
                        adapterRegistry,
                        bridgeConsent,
                        new PilBridgeSessionOptions
                        {
                            TestOnlyMode = testBridgeMode,
                            PermissionRules = new List<PilPermissionRule>(bridgeRules)
                        }), bridgeServerOptions);
                    var bridgeProcessController = new BridgeProcessController(bridgeExePath, bridgePipeName, addinPipeName);
                    CancellationTokenSource bridgeCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                    Task bridgeTask = RunBridgeIntegrationSafelyAsync(bridgeServer, bridgeProcessController, bridgeCts.Token);

                    try
                    {
                        await server.RunAsync(shutdownCts.Token).ConfigureAwait(false);
                        Console.WriteLine("[Host] Stopped cleanly.");
                        return 0;
                    }
                    finally
                    {
                        try { bridgeCts.Cancel(); } catch { }
                        try { await bridgeProcessController.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                        try { await Task.WhenAny(bridgeTask, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false); } catch { }
                        bridgeCts.Dispose();
                        bridgeProcessController.Dispose();
                    }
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
        private static async Task RunBridgeIntegrationSafelyAsync(
            PilBridgeServer bridgeServer,
            BridgeProcessController bridgeProcess,
            CancellationToken bridgeToken)
        {
            // Own error boundary: a failure of the Bridge server must NEVER fault Main or stop UI IpcServer chat (plan F.1 line 643).
            try
            {
                bridgeProcess.Start();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[Host] Bridge process start failed (" + ex.GetType().Name + ") — Bridge disabled for this run.");
            }

            try
            {
                await bridgeServer.RunAsync(bridgeToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (bridgeToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[Host] Bridge server stopped on error (" + ex.GetType().Name + ") — UI chat continues.");
            }
        }
    }
}
