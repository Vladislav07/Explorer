using System;
using System.Collections.Generic;
using System.IO;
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
using SolidPilot.Contracts.Pil.Provisioning;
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
            string candidatePipeName = null;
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
                else if (string.Equals(args[i], "--candidates-pipe", StringComparison.OrdinalIgnoreCase))
                {
                    candidatePipeName = args[i + 1];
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
                    var liveCmStore = testBridgeMode ? null : new WindowsCredentialManagerAdapterSecretStore();
                    IAdapterSecretStore bridgeSecretStore = testBridgeMode ? (IAdapterSecretStore)new PilTestFixtureSecretStore() : liveCmStore;
                    var adapterRegistry = connManager != null ? new SqliteAdapterRegistryRepository(connManager) : null;
                    string effectiveCandidatePipeName = PairingCandidatePipeNames.ResolveDefaultPipeName(bridgePipeName);
                    if (!string.IsNullOrWhiteSpace(candidatePipeName))
                    {
                        try
                        {
                            PairingCandidatePipeNames.ValidatePipeName(candidatePipeName);
                            effectiveCandidatePipeName = candidatePipeName;
                        }
                        catch (Exception)
                        {
                            DiagnosticLogger.Write("candidate_pipe_invalid", "Pairing", null, "Invalid --candidates-pipe override ignored.");
                        }
                    }

                    // P-4.1: real UI-backed IUserPairingConsent (one-time PromptToken tickets, never null).
                    // Pairing runs only when the user explicitly confirms a concrete candidate from UI.
                    var uiPairingConsent = new UIConfirmedPairingConsent();
                    var pairingCoordinator = new PilProvisioningCoordinator(adapterRegistry, liveCmStore, uiPairingConsent, null);
                    var candidateRegistry = new PairingCandidateRegistry(pairingCoordinator, uiPairingConsent, new PairingCandidateServerOptions(), null);
                    uiPairingConsent.SetCandidateGenerationValidator(candidateRegistry.IsCandidateGenerationValid);
                    server.PairingUiService = new PairingUiIpcService(candidateRegistry);
                    CancellationTokenSource candidateCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                    Task candidatesTask = RunCandidateServerSafelyAsync(candidateRegistry, effectiveCandidatePipeName, candidateCts.Token);
                    IPairingConsentProvider bridgeConsent = testBridgeMode
                        ? new TestOnlyPairingConsentProvider(bridgePipeName)
                        : pairingCoordinator.CreateSessionConsentProvider();

                    // Bridge path selection (P-2 / OQ-V1-07): --bridge-exe is test-only; standard path is fixed relative to Host exe dir.
                    bool explicitBridgeExe = !string.IsNullOrWhiteSpace(bridgeExePath);
                    string effectiveBridgeExePath = explicitBridgeExe ? bridgeExePath : null;
                    string[] standardMissingPublish = null;
                    bool standardPathResolveFailed = false;
                    if (!explicitBridgeExe)
                    {
                        try { effectiveBridgeExePath = BridgeProcessController.ResolveStandardBridgeExePathFromProcess(); }
                        catch { effectiveBridgeExePath = null; }
                        if (string.IsNullOrWhiteSpace(effectiveBridgeExePath))
                            standardPathResolveFailed = true;
                        else
                            standardMissingPublish = BridgeProcessController.GetMissingPublishFiles(Path.GetDirectoryName(effectiveBridgeExePath));
                    }

                    var bridgeRules = new List<PilPermissionRule>
                    {
                        new PilPermissionRule { Command = "Diagnostic.Ping", Effect = "Allow", Scope = PilPermissionScopes.Session },
                        new PilPermissionRule { Command = "Diagnostic.GetCadStatus", Effect = "Allow", Scope = PilPermissionScopes.ActiveDocument }
                    };
                    var bridgeServerOptions = new PilBridgeServerOptions
                    {
                        ExpectedClientImagePath = (!string.IsNullOrWhiteSpace(effectiveBridgeExePath) && File.Exists(effectiveBridgeExePath))
                            ? Path.GetFullPath(effectiveBridgeExePath)
                            : null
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
                    var bridgeProcessController = new BridgeProcessController(effectiveBridgeExePath, bridgePipeName, addinPipeName);
                    CancellationTokenSource bridgeCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                    Task bridgeTask = RunBridgeIntegrationSafelyAsync(
                        bridgeServer,
                        bridgeProcessController,
                        bridgeCts.Token,
                        explicitBridgeExe,
                        standardPathResolveFailed,
                        standardMissingPublish);

                    try
                    {
                        await server.RunAsync(shutdownCts.Token).ConfigureAwait(false);
                        Console.WriteLine("[Host] Stopped cleanly.");
                        return 0;
                    }
                    finally
                    {
                        // P-2 requirement: _stopping flag is set BEFORE closing IPC / bridgeCts and before initiating Bridge termination.
                        try { bridgeProcessController.BeginGracefulStop(); } catch { }
                        try { candidateCts.Cancel(); } catch { }
                        try { candidateRegistry.Dispose(); } catch { }
                        try { bridgeCts.Cancel(); } catch { }
                        try { await bridgeProcessController.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                        try { await Task.WhenAny(bridgeTask, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false); } catch { }
                        try { await Task.WhenAny(candidatesTask, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false); } catch { }
                        try { pairingCoordinator.Dispose(); } catch { }
                        try { candidateCts.Dispose(); } catch { }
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
        private static async Task RunCandidateServerSafelyAsync(
            PairingCandidateRegistry registry,
            string candidatePipeName,
            CancellationToken token)
        {
            // Own error boundary: discovery listener failure never stops UI Chat or Host.
            try
            {
                await registry.RunServerAsync(candidatePipeName, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                try { DiagnosticLogger.Write("candidate_server_error", "Pairing", null, ex.GetType().Name); } catch { }
                Console.Error.WriteLine("[Host] Pairing candidate listener stopped on error (" + ex.GetType().Name + ") — Pairing unavailable; AI Chat continues.");
            }
        }

        private static async Task RunBridgeIntegrationSafelyAsync(
            PilBridgeServer bridgeServer,
            BridgeProcessController bridgeProcess,
            CancellationToken bridgeToken,
            bool explicitBridgeExe,
            bool standardPathResolveFailed,
            string[] standardMissingPublish)
        {
            // Own error boundary: any failure of Bridge process/server must NEVER fault Main or stop UI IpcServer chat.
            // Subscribe BEFORE Start() so even an instantly failing Bridge process is observed with its ExitCode.
            bridgeProcess.BridgeExited += exitCode =>
            {
                try
                {
                    string ipcState = "None";
                    try { ipcState = bridgeServer.LastSession != null ? bridgeServer.LastSession.SessionState : "None"; } catch { }
                    string detail = "unexpected=" + bridgeProcess.ExitedUnexpectedly + "; ipc=" + ipcState + "; gracefulStop=" + bridgeProcess.IsStopping;
                    DiagnosticLogger.Write("bridge_process_exited", "Bridge", exitCode, detail);
                    Console.Error.WriteLine("[Host] Bridge exited (code=" + (exitCode.HasValue ? exitCode.Value.ToString() : "unknown")
                        + ", unexpected=" + bridgeProcess.ExitedUnexpectedly + ", ipc=" + ipcState + ") — integration unavailable, AI Chat continues.");
                }
                catch { }
            };

            bool allowStart = true;
            if (!explicitBridgeExe)
            {
                // Standard mode (no --bridge-exe): fixed relative path + mandatory 5-file publish check before launching anything.
                if (standardPathResolveFailed)
                {
                    allowStart = false;
                    try { DiagnosticLogger.Write("bridge_path_resolve_failed", "Bridge", null, "Host exe directory could not be resolved."); } catch { }
                    Console.Error.WriteLine("[Host] Bridge path could not be resolved — integration unavailable; Host and AI Chat continue.");
                }
                else if (standardMissingPublish != null && standardMissingPublish.Length > 0)
                {
                    allowStart = false;
                    try { DiagnosticLogger.Write("bridge_publish_incomplete", "Bridge", null, string.Join(",", standardMissingPublish)); } catch { }
                    Console.Error.WriteLine("[Host] Bridge publish set incomplete (" + string.Join(",", standardMissingPublish) + ") — integration unavailable; Host and AI Chat continue.");
                }
            }

            if (allowStart)
            {
                try
                {
                    bool started = bridgeProcess.Start();
                    if (!started && explicitBridgeExe)
                    {
                        try { DiagnosticLogger.Write("bridge_start_failed", "Bridge", null, "BridgeProcessController.Start returned false."); } catch { }
                    }
                }
                catch (Exception ex)
                {
                    try { DiagnosticLogger.Write("bridge_start_failed", "Bridge", null, ex.GetType().Name); } catch { }
                    Console.Error.WriteLine("[Host] Bridge process start failed (" + ex.GetType().Name + ") — Bridge disabled for this run.");
                }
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
                try { DiagnosticLogger.Write("bridge_server_error", "Bridge", null, ex.GetType().Name); } catch { }
                Console.Error.WriteLine("[Host] Bridge server stopped on error (" + ex.GetType().Name + ") — UI chat continues.");
            }
        }
    }
}
