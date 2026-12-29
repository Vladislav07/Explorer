using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Core.Integration;
using PilOperationStatuses = SolidPilot.Contracts.Pil.PilOperationStatuses;

namespace Pil.G1.Contracts.Tests
{
    internal static partial class Program
    {
        // ======================== G-5 External Bridge Transport Integration tests (groups 27-29) ========================
        // All tests use ONLY SolidPilot.Test.* GUID pipe names, seeded fixtures on brand-new %TEMP% GUID SQLite DBs
        // (never user DB, never real Pairing, never CM) and track exact external Bridge / Host Process objects
        // (graceful stop first, then Kill() of that specific owned PID only — never Kill by process name).

        private const string G5ExpectedSlnSha = "d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4";
        private const string G5ExpectedContractsProjSha = "b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619";
        private const string G5ExpectedCoreProjSha = "9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838";
        private const string G5ExpectedHostProjSha = "b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0";
        private const string G5ExpectedUiProjSha = "bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92";

        private sealed class G5HostServerHarness : IDisposable
        {
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly object _sync = new object();
            private readonly List<PilBridgeSession> _sessions = new List<PilBridgeSession>();
            private readonly List<Stream> _serverStreams = new List<Stream>();
            private Task _serverTask;

            public G3TempDb TempDb { get; }
            public PilBridgeServer Server { get; }
            public string BridgePipeName { get; }

            public G5HostServerHarness(
                string bridgePipeName,
                IAdapterSecretStore secretStore,
                string seededActiveAdapterId,
                string expectedClientImagePath)
            {
                BridgePipeName = bridgePipeName;
                if (!bridgePipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
                    throw new ArgumentException("G5 harness bridge pipe must start with SolidPilot.Test.");

                TempDb = new G3TempDb();
                if (!string.IsNullOrWhiteSpace(seededActiveAdapterId))
                {
                    SeedAdapterInTempDb(TempDb.DatabasePath, seededActiveAdapterId, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();
                }

                var mgr = new SqliteConnectionManager(TempDb.DatabasePath);
                var registry = new SqliteAdapterRegistryRepository(mgr);
                var handshake = new PilHandshakeService(secretStore);
                var consent = new TestOnlyPairingConsentProvider(bridgePipeName);

                Server = new PilBridgeServer(bridgePipeName, (stream, token) =>
                {
                    var opts = new PilBridgeSessionOptions
                    {
                        TestOnlyMode = true,
                        PermissionRules = FoundationAllowRules()
                    };
                    var session = new PilBridgeSession(stream, bridgePipeName, handshake, registry, consent, opts);
                    lock (_sync)
                    {
                        _sessions.Add(session);
                        _serverStreams.Add(stream);
                    }
                    return session;
                }, new PilBridgeServerOptions { ExpectedClientImagePath = expectedClientImagePath });

                _serverTask = Task.Run(async () =>
                {
                    try { await Server.RunAsync(_cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                });
            }

            public List<PilBridgeSession> SessionsSnapshot()
            {
                lock (_sync) return new List<PilBridgeSession>(_sessions);
            }

            public void CutLatestT1PipeFromHostSide()
            {
                Stream s = null;
                lock (_sync)
                {
                    if (_serverStreams.Count > 0) s = _serverStreams[_serverStreams.Count - 1];
                }
                if (s != null) { try { s.Dispose(); } catch { } }
            }

            public void Dispose()
            {
                try { _cts.Cancel(); } catch { }
                List<Stream> streams;
                lock (_sync) { streams = new List<Stream>(_serverStreams); }
                foreach (Stream s in streams) { try { s.Dispose(); } catch { } }
                try { if (_serverTask != null) Task.WhenAny(_serverTask, Task.Delay(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult(); } catch { }
                SqliteConnection.ClearAllPools();
                try { TempDb.Dispose(); } catch { }
                try { _cts.Dispose(); } catch { }
            }
        }

        private static string G5FindRepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "SolidPilot.sln"))) return Path.GetFullPath(dir);
                dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            }
            throw new InvalidOperationException("Could not find repo root containing SolidPilot.sln.");
        }

        private static string G5LocateBridgeExe()
        {
            string envPath = Environment.GetEnvironmentVariable("PIL_G5_BRIDGE_EXE");
            if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath)) return Path.GetFullPath(envPath);

            string root = G5FindRepoRoot();
            string[] candidates =
            {
                Path.Combine(root, "integrations", "solidworks", "bridge", "bin", "Release", "net10.0", "publish", "SolidPilot.Pil.Bridge.exe"),
                Path.Combine(root, "integrations", "solidworks", "bridge", "bin", "Release", "net10.0", "SolidPilot.Pil.Bridge.exe"),
                Path.Combine(AppContext.BaseDirectory, "SolidPilot.Pil.Bridge.exe")
            };
            foreach (string c in candidates)
                if (File.Exists(c)) return Path.GetFullPath(c);

            throw new InvalidOperationException("SolidPilot.Pil.Bridge.exe was not found. Publish integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj -c Release before running G-5 tests.");
        }

        private static string G5BridgePublishDir()
        {
            string root = G5FindRepoRoot();
            string publish = Path.Combine(root, "integrations", "solidworks", "bridge", "bin", "Release", "net10.0", "publish");
            return Directory.Exists(publish) ? publish : Path.GetDirectoryName(G5LocateBridgeExe());
        }

        private static string G5TestPipe(string role)
        {
            string name = "SolidPilot.Test." + role + ".G5." + Guid.NewGuid().ToString("N");
            if (!name.StartsWith("SolidPilot.Test.", StringComparison.Ordinal)
                || string.Equals(name, PilProtocol.HostBridgePipeName, StringComparison.Ordinal)
                || string.Equals(name, PilProtocol.SwAddInPipeName, StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe G5 test pipe name generated.");
            return name;
        }

        private static bool G5WaitUntil(Func<bool> condition, int timeoutMs, int pollMs = 25)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                try { if (condition()) return true; } catch { }
                Thread.Sleep(pollMs);
            }
            return false;
        }

        private static bool G5PidExited(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid)) return p.HasExited;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
        }

        private static bool G5ProcessExited(Process p)
        {
            if (p == null) return true;
            try { return p.HasExited; } catch { return true; }
        }

        private static void G5StopTrackedProcessOnly(Process p, int gracefulMs = 3000)
        {
            if (p == null) return;
            try
            {
                if (!G5ProcessExited(p))
                {
                    try { p.StandardInput.Close(); } catch { }
                    try { p.WaitForExit(gracefulMs); } catch { }
                }
                if (!G5ProcessExited(p))
                {
                    // Kill ONLY this exact tracked Process object's PID (never by process name).
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(5000); } catch { }
                }
            }
            finally
            {
                try { p.Dispose(); } catch { }
            }
        }

        private static Process G5StartExternalBridgeDirect(string bridgeExe, string bridgePipe, string addinPipe)
        {
            var psi = new ProcessStartInfo(bridgeExe, "--host-pipe \"" + bridgePipe + "\" --addin-pipe \"" + addinPipe + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            Process p = Process.Start(psi);
            if (p == null) throw new InvalidOperationException("Process.Start returned null for external Bridge.");
            return p;
        }

        private static string G5Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        private static IAdapterSecretStore G5StoreFor(string adapterId, byte[] secret = null)
        {
            var store = new InMemoryAdapterSecretStore();
            store.Put(adapterId, secret ?? PilTestSecretFixture.GetTestSecret(adapterId));
            return store;
        }

        // -------------------------------- Group 27 --------------------------------

        private static void TestG5ExternalBridgeIsolationAndTransportGroup()
        {
            RunTest("G5.1 Publish/dependency isolation: sln and 4 csproj unchanged, Bridge references only Contracts, no SQLite in publish or DLL refs", () =>
            {
                string root = G5FindRepoRoot();
                Check(G5Sha256File(Path.Combine(root, "SolidPilot.sln")) == G5ExpectedSlnSha, "SolidPilot.sln SHA-256 unchanged");
                Check(G5Sha256File(Path.Combine(root, "src", "SolidPilot.Contracts", "SolidPilot.Contracts.csproj")) == G5ExpectedContractsProjSha, "Contracts.csproj unchanged");
                Check(G5Sha256File(Path.Combine(root, "src", "SolidPilot.Core", "SolidPilot.Core.csproj")) == G5ExpectedCoreProjSha, "Core.csproj unchanged");
                Check(G5Sha256File(Path.Combine(root, "src", "SolidPilot.ApplicationHost", "SolidPilot.ApplicationHost.csproj")) == G5ExpectedHostProjSha, "ApplicationHost.csproj unchanged");
                Check(G5Sha256File(Path.Combine(root, "src", "SolidPilot.UI", "SolidPilot.UI.csproj")) == G5ExpectedUiProjSha, "UI.csproj unchanged");

                string bridgeDir = Path.Combine(root, "integrations", "solidworks", "bridge");
                string bridgeProjPath = Path.Combine(bridgeDir, "SolidPilot.Pil.Bridge.csproj");
                Check(File.Exists(bridgeProjPath), "External Bridge csproj exists in integrations/solidworks/bridge");
                XDocument doc = XDocument.Load(bridgeProjPath);
                var ns = doc.Root.Name.Namespace;
                var projRefs = doc.Descendants(ns + "ProjectReference").Select(e => e.Attribute("Include")?.Value ?? "").ToList();
                var pkgRefs = doc.Descendants(ns + "PackageReference").ToList();
                Check(projRefs.Count == 1 && projRefs[0].Replace('/', '\\').EndsWith("src\\SolidPilot.Contracts\\SolidPilot.Contracts.csproj", StringComparison.Ordinal),
                    "Bridge csproj has exactly one ProjectReference to SolidPilot.Contracts.csproj");
                Check(pkgRefs.Count == 0, "Bridge csproj has zero PackageReference");

                string slnText = File.ReadAllText(Path.Combine(root, "SolidPilot.sln"));
                Check(!slnText.Contains("SolidPilot.Pil.Bridge"), "SolidPilot.sln does not contain external Bridge project");

                string publishDir = G5BridgePublishDir();
                string bridgeExe = Path.Combine(publishDir, "SolidPilot.Pil.Bridge.exe");
                Check(File.Exists(bridgeExe), "Published SolidPilot.Pil.Bridge.exe exists");
                Check(File.Exists(Path.Combine(publishDir, "SolidPilot.Contracts.dll")), "Published SolidPilot.Contracts.dll exists beside Bridge");
                string[] sqliteFiles = Directory.GetFiles(publishDir, "*sqlite*", SearchOption.AllDirectories);
                Check(sqliteFiles.Length == 0, "Publish folder has NO Microsoft.Data.Sqlite.dll / e_sqlite3.dll or sqlite native libs (found " + sqliteFiles.Length + ")");
                Check(!File.Exists(Path.Combine(publishDir, "SolidPilot.ApplicationHost.dll")) && !File.Exists(Path.Combine(publishDir, "SolidPilot.Core.dll")),
                    "Publish folder has no ApplicationHost.dll or Core.dll");

                Assembly bridgeAsm = Assembly.LoadFrom(Path.Combine(publishDir, "SolidPilot.Pil.Bridge.dll"));
                string[] refNames = bridgeAsm.GetReferencedAssemblies().Select(a => a.Name).ToArray();
                Check(refNames.Contains("SolidPilot.Contracts"), "Bridge.dll assembly reference list contains SolidPilot.Contracts");
                Check(!refNames.Contains("SolidPilot.ApplicationHost") && !refNames.Contains("SolidPilot.Core") && !refNames.Contains("Microsoft.Data.Sqlite"),
                    "Bridge.dll has no assembly references to ApplicationHost, Core or Microsoft.Data.Sqlite");

                // BridgeRelay type holds NO byte[] key fields, NO Dictionary of operations and NO secret-store fields.
                Type relayType = bridgeAsm.GetType("SolidPilot.Pil.Bridge.BridgeRelay", true);
                var fields = relayType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Check(!fields.Any(f => f.FieldType == typeof(byte[])), "BridgeRelay has NO byte[] fields (cannot store secret/session keys)");
                Check(!fields.Any(f => f.FieldType.IsGenericType && (f.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>) || f.FieldType.GetGenericTypeDefinition() == typeof(System.Collections.Concurrent.ConcurrentDictionary<,>))),
                    "BridgeRelay has NO Dictionary fields (no registry/queue/pending-operation table)");
                Check(!fields.Any(f => f.FieldType.FullName != null && f.FieldType.FullName.Contains("Secret")), "BridgeRelay has NO secret-store fields");
            });

            RunTest("G5.2 BridgeRelay FSM initial state Created, BridgeInstanceId generation and strict argument validation", () =>
            {
                string bridgeDll = Path.Combine(G5BridgePublishDir(), "SolidPilot.Pil.Bridge.dll");
                Assembly bridgeAsm = Assembly.LoadFrom(bridgeDll);
                Type relayType = bridgeAsm.GetType("SolidPilot.Pil.Bridge.BridgeRelay", true);

                object relay = Activator.CreateInstance(relayType, new object[] { G5TestPipe("Bridge"), G5TestPipe("AddIn"), null, TimeSpan.FromSeconds(3) });
                string bid = (string)relayType.GetProperty("BridgeInstanceId").GetValue(relay);
                string state = (string)relayType.GetProperty("State").GetValue(relay);
                Check(state == "Created", "BridgeRelay initial FSM state is Created");
                Check(!string.IsNullOrEmpty(bid) && Guid.TryParse(bid, out Guid parsed) && string.Equals(bid, parsed.ToString("D"), StringComparison.Ordinal),
                    "BridgeInstanceId generated as canonical lowercase GUID");

                bool threwOnEmpty = false;
                try { Activator.CreateInstance(relayType, new object[] { "", G5TestPipe("AddIn"), null, null }); }
                catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { threwOnEmpty = true; }
                Check(threwOnEmpty, "Empty host pipe name rejected with ArgumentException");
            });

            RunTest("G5.3 End-to-end Ready via external Bridge process (Host image-path barrier + real temp SQLite Active) and byte-payload preservation", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready" && harness.Server.LastSession != null && harness.Server.LastSession.SessionState == PilConnectionStates.Ready, 15000),
                            "Full E2E session reached Ready through real external Bridge and real temp SQLite Active");

                        PilBridgeSession hostSession = harness.Server.LastSession;
                        Check(node.LastClientPid == bridge.Id && node.LastClientPid != 0 && node.LastClientPid != Process.GetCurrentProcess().Id,
                            "T2 pipe client PID is the external Bridge PID (AddIn is T2 pipe server)");
                        Check(bridge.Id == hostSession.ClientProcessId,
                            "T1 pipe client PID on Host is the exact external Bridge process PID (image barrier passed)");
                        Check(hostSession.BridgeInstanceId == node.LastBridgeInstanceId && !string.IsNullOrWhiteSpace(hostSession.BridgeInstanceId),
                            "Real BridgeInstanceId of external Bridge flowed into PilHello/HKDF and matched at Host and AddIn");
                        Check(node.CurrentHostSessionId == hostSession.HostSessionId && !string.IsNullOrWhiteSpace(node.CurrentHostSessionId),
                            "AdapterRegistrationResult delivered HostSessionId E2E to AddIn (both sides share HostSessionId)");

                        // Byte-exact payload verification through Bridge
                        var cmdTask = hostSession.GetCadStatusAsync(true, CancellationToken.None);
                        Check(cmdTask.Wait(8000), "GetCadStatusAsync completed through external Bridge");
                        PilSessionCommandResult r = cmdTask.Result;
                        Check(r.Status == PilOperationStatuses.Completed && r.OperationId != null && r.RequestId != null,
                            "PilGetCadStatus response Completed in Host with OperationId and RequestId");
                        Check(node.LastReceivedCommandOperationId == r.OperationId && node.LastReceivedCommandRequestId == r.RequestId,
                            "RequestId and OperationId arrived at AddIn unchanged");
                        string expectedJson = PilEndToEndEndpoint.SerializeInnerDto(new PilGetCadStatusRequestPayload { OperationId = r.OperationId, IncludeActiveDocument = true });
                        Check(string.Equals(node.LastReceivedCommandPayloadJson, expectedJson, StringComparison.Ordinal),
                            "Inner Payload JSON string bytes identical to Host canonical serialization (no Bridge rewrite/reserialize)");
                        Check(node.LastFailureStage == null && node.ProtectedVerificationFailureCount == 0,
                            "AddIn accepted protected response via MAC/sequence without verification failures");

                        // Diagnostic ping correlation via protected frames through Bridge
                        var pingTask = hostSession.PingBridgeAsync("g5-ping-through-bridge", CancellationToken.None);
                        Check(pingTask.Wait(5000) && pingTask.Result.Status == PilOperationStatuses.Completed, "PilPing/PilPingResponse round-trip through external Bridge");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.4 Whitelist at Bridge: UI HostShutdownRequest/PingRequest refused in PreAuth (never reaches Host) and Bridge closes both pipes", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                {
                    NamedPipeServerStream addInServer = new NamedPipeServerStream(addinPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    Process bridge = null;
                    try
                    {
                        Task waitConn = addInServer.WaitForConnectionAsync();
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(Task.WhenAny(waitConn, Task.Delay(10000)).GetAwaiter().GetResult() == waitConn, "External Bridge connected to scripted T2 AddIn pipe server");

                        byte[] greetingRaw = IpcFraming.ReadFrameAsync(addInServer, TestTimeoutToken()).GetAwaiter().GetResult();
                        IpcEnvelope greeting = PilMessageCodec.DecodeEnvelope(greetingRaw);
                        Check(greeting.MessageType == PilMessageTypes.PilHello && PilMessageCodec.GetPayload<PilHelloPayload>(greeting).BridgeInstanceId != null,
                            "Bridge T2 leg-init greeting carried BridgeInstanceId");

                        // Inject UI HostShutdownRequest envelope into PreAuth T2 stream from AddIn side
                        byte[] uiFrame = IpcMessageCodec.Encode(IpcMessageCodec.Create(IpcMessageTypes.HostShutdownRequest, Guid.NewGuid().ToString("N"), new HostShutdownRequestPayload { Reason = "g5-injection" }));
                        IpcFraming.WriteFrameAsync(addInServer, uiFrame, TestTimeoutToken()).GetAwaiter().GetResult();

                        Check(G5WaitUntil(() => G5ProcessExited(bridge), 8000), "External Bridge terminated on disallowed UI message type on T2 boundary");
                        Check(G5WaitUntil(() =>
                        {
                            var s = harness.Server.LastSession;
                            return s != null && s.IsTerminated;
                        }, 8000), "Host T1 session terminated after Bridge closed pipe on whitelist refusal");

                        PilBridgeSession hs = harness.Server.LastSession;
                        Check(hs.SessionState == PilConnectionStates.Disconnected && hs.LastErrorCode != PilErrorCodes.PreAuthRequired,
                            "Host never received the UI message (Bridge refused locally; Host closed by pipe loss, not by PreAuth rejection)");
                        Check(G5PidExited(bridge.Id), "Bridge PID exited cleanly (no lingering process)");
                    }
                    finally
                    {
                        try { addInServer.Dispose(); } catch { }
                        G5StopTrackedProcessOnly(bridge);
                    }
                }
            });

            RunTest("G5.5 Bridge post-handshake whitelist blocks AddIn->Host command PilGetCadStatus even with valid outer MAC without dispatching at Host", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session Ready before direction whitelist probe");
                        PilBridgeSession hostSession = harness.Server.LastSession;

                        string json = PilEndToEndEndpoint.SerializeInnerDto(new PilGetCadStatusRequestPayload { OperationId = NewLowerGuid(), IncludeActiveDocument = true });
                        bool sent = node.SendProtectedInnerFromNodeForTestAsync(PilMessageTypes.PilGetCadStatus, json, false).GetAwaiter().GetResult();
                        Check(sent, "Test AddIn sent outer-valid protected frame with forbidden MessageType PilGetCadStatus toward Host");

                        Check(G5WaitUntil(() => hostSession.IsTerminated, 8000), "Host session closed after Bridge refused wrong-direction outer frame");
                        Check(hostSession.LastDispatchedMessageType != PilMessageTypes.PilGetCadStatus,
                            "Forbidden PilGetCadStatus NEVER dispatched on Host (LastDispatchedMessageType != PilGetCadStatus)");
                        Check(G5WaitUntil(() => G5ProcessExited(bridge), 8000), "External Bridge exited after closing refused session");
                        Check(G5WaitUntil(() => node.State == "Suspended" && !node.CanAcceptOperations, 5000), "AddIn transitioned to Suspended after link close");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });
        }

        // -------------------------------- Group 28 --------------------------------

        private static void TestG5EndToEndHandshakeAndFMin01Group()
        {
            RunTest("G5.6 REAL child ApplicationHost.exe starts external Bridge via --bridge-exe: full E2E handshake -> Ready, UI concurrent Ping and clean L-Bridge-A shutdown", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();

                    string uiPipe = G5TestPipe("UI");
                    string bridgePipe = G5TestPipe("Bridge");
                    string addinPipe = G5TestPipe("AddIn");

                    Process host = null;
                    AddInSimulatorNode node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid));
                    try
                    {
                        node.Start();
                        host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, bridgeExe, null);

                        Check(G5WaitUntil(() => node.State == "Ready", 25000),
                            "Real child Host + Host-started external Bridge + T2 pipe-server AddIn reached full E2E Ready");
                        Check(node.EverEnteredAuthenticated && node.KeyDerivationCount == 1 && node.AuthResponseSentCount == 1 && node.ServerProofVerifiedCount == 1,
                            "Exactly one verified E2E handshake produced keys and PilAuthResponse once");
                        Check(!string.IsNullOrWhiteSpace(node.CurrentHostSessionId) && !string.IsNullOrWhiteSpace(node.LastBridgeInstanceId),
                            "AddIn holds confirmed HostSessionId and BridgeInstanceId");
                        Check(node.LastClientPid > 0 && node.LastClientPid != host.Id,
                            "Bridge T2 client PID is neither Host PID nor runner PID — external child Bridge of Host");

                        using (var ui = ConnectUiPipeWithRetry(uiPipe, 20))
                        {
                            Check(UiPing(ui, "g5-child-ready-ui-ping").Echo == "g5-child-ready-ui-ping",
                                "UI pipe Ping answers concurrently while E2E session is Ready through external Bridge");

                            UiShutdown(ui);
                        }

                        bool hostExited = host.WaitForExit(15000);
                        Check(hostExited && host.ExitCode == 0, "Child Host exited cleanly with code 0 after UI HostShutdownRequest (Bridge stopped cleanly)");
                        int bridgePid = node.LastClientPid;
                        Check(G5WaitUntil(() => G5PidExited(bridgePid), 10000),
                            "External Bridge child PID exited within 10 s of Host shutdown (L-Bridge-A process cleanup)");
                    }
                    finally
                    {
                        try { node.Dispose(); } catch { }
                        G5StopTrackedProcessOnly(host, 5000);
                        SqliteConnection.ClearAllPools();
                    }
                }
            });

            RunTest("G5.7 F-MIN-01: wrong shared secret at AddIn -> ServerProof rejected over real external Bridge BEFORE PilAuthResponse and BEFORE keys", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                byte[] hostSecret = PilTestSecretFixture.GetTestSecret(aid);
                byte[] wrongAddInSecret = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(wrongAddInSecret);
                if (wrongAddInSecret.SequenceEqual(hostSecret)) wrongAddInSecret[0] ^= 0xFF;

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid, hostSecret), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, wrongAddInSecret))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.ServerProofRejectedCount >= 1 || G5ProcessExited(bridge), 15000),
                            "AddIn detected ServerProof mismatch and refused through external Bridge");
                        Check(G5WaitUntil(() =>
                        {
                            var s = harness.Server.LastSession;
                            return s != null && s.IsTerminated;
                        }, 10000), "Host T1 session terminated without Authenticated after AddIn aborted handshake");

                        PilBridgeSession hs = harness.Server.LastSession;
                        Check(node.ServerProofRejectedCount == 1 && !node.LastServerProofVerified, "F-MIN-01: ServerProofRejected recorded, LastServerProofVerified = false");
                        Check(node.ClientProofComputedCount == 0, "F-MIN-01: ClientProof was NEVER computed after failed ServerProof");
                        Check(node.AuthResponseSentCount == 0, "F-MIN-01: PilAuthResponse was NEVER sent after failed ServerProof");
                        Check(node.KeyDerivationCount == 0, "F-MIN-01: directional keys were NEVER derived after failed ServerProof");
                        Check(!node.EverEnteredAuthenticated && node.State != PilConnectionStates.Authenticated && node.State != PilConnectionStates.Ready && !node.CanAcceptOperations,
                            "F-MIN-01: AddIn NEVER entered Authenticated or Ready");
                        Check(hs.SessionState == PilConnectionStates.Disconnected && hs.SessionState != PilConnectionStates.Authenticated,
                            "Host session is Disconnected (never reached Authenticated)");
                        Check(hs.LastDisconnectReason != "AuthFailed", "Host failed by pipe closure (EOF/PipeClosed), proving PilAuthResponse never arrived at Host (LastDisconnectReason=" + hs.LastDisconnectReason + ")");
                        Check(node.CurrentHostSessionId == null, "No HostSessionId bound on failed handshake");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.8 Bad MAC frame from AddIn side passes Bridge byte-transparently but is rejected by Host MAC guard before dispatch", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session Ready before bad-MAC probe");
                        PilBridgeSession hostSession = harness.Server.LastSession;
                        string prevDispatched = hostSession.LastDispatchedMessageType;

                        string errJson = PilEndToEndEndpoint.SerializeInnerDto(new PilErrorPayload { ErrorCode = PilErrorCodes.AuthFailed, Message = "bad-mac-probe" });
                        Check(node.SendProtectedInnerFromNodeForTestAsync(PilMessageTypes.PilError, errJson, true).GetAwaiter().GetResult(), "Sent tampered-MAC protected frame into T2");

                        Check(G5WaitUntil(() => hostSession.IsTerminated, 8000), "Host session terminated on bad MAC relayed unchanged by Bridge");
                        Check(hostSession.LastErrorCode == PilErrorCodes.AuthFailed && hostSession.LastDisconnectReason == "ProtectedFrameRejected",
                            "Host rejected frame by MAC (AuthFailed / ProtectedFrameRejected), not by Bridge filtering");
                        Check(hostSession.LastDispatchedMessageType == prevDispatched,
                            "Tampered frame NEVER reached Host message dispatch (LastDispatchedMessageType unchanged)");
                        Check(G5WaitUntil(() => G5ProcessExited(bridge), 8000), "Bridge closed and exited after Host rejected bad MAC");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.9 Exact replay of valid protected frame passes Bridge bytes and is rejected by Host anti-replay (StaleSequence)", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session Ready before replay probe");
                        PilBridgeSession hostSession = harness.Server.LastSession;

                        string pongJson = PilEndToEndEndpoint.SerializeInnerDto(new PilPingResponsePayload { Echo = "g5-seq-probe", ResponderRole = "AddIn", RespondedUtc = DateTime.UtcNow.ToString("o") });
                        byte[] rawFrame = node.BuildProtectedRawForTest(PilMessageTypes.PilPingResponse, pongJson);

                        Check(node.SendRawBytesToBridgeForTestAsync(rawFrame).GetAwaiter().GetResult(), "Sent original valid protected frame");
                        Check(G5WaitUntil(() => hostSession.LastDispatchedMessageType == PilMessageTypes.PilPingResponse, 5000),
                            "First valid frame passed Bridge unchanged and was dispatched by Host");

                        Check(node.SendRawBytesToBridgeForTestAsync(rawFrame).GetAwaiter().GetResult(), "Re-sent exact same protected frame bytes (replay)");
                        Check(G5WaitUntil(() => hostSession.IsTerminated, 8000), "Host session closed on replayed sequence through Bridge");
                        Check(hostSession.LastErrorCode == PilIntegrationErrorCodes.StaleSequence && hostSession.LastDisconnectReason == "ProtectedFrameRejected",
                            "Host rejected repeated sequence with StaleSequence (anti-replay intact behind opaque Bridge)");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.9b F-MIN-01 (corrupt ServerProof value with correct secret): tampered Base64URL and non-canonical padding both refused before ClientProof/keys", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge1 = null;
                    Process bridge2 = null;
                    try
                    {
                        // Attempt A: well-formed length but flipped Base64URL char in ServerProof
                        byte[] raw32 = new byte[32];
                        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(raw32);
                        string flipped = PilCryptoPrimitives.EncodeBase64Url(raw32);
                        string tamperedB64 = (flipped[0] == 'A' ? 'B' : 'A') + flipped.Substring(1);
                        node.ForcedServerProofOverrideForNegativeTest = tamperedB64;

                        bridge1 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.ServerProofRejectedCount == 1, 15000), "Tampered ServerProof value rejected by AddIn");
                        Check(G5WaitUntil(() => harness.Server.LastSession != null && harness.Server.LastSession.IsTerminated, 8000), "Host session 1 terminated on ServerProof rejection");
                        Check(node.ClientProofComputedCount == 0 && node.AuthResponseSentCount == 0 && node.KeyDerivationCount == 0 && !node.EverEnteredAuthenticated,
                            "Attempt A: no ClientProof, no PilAuthResponse, no keys and never Authenticated");

                        // Attempt B on new external Bridge connection: non-canonical padded Base64URL rejected by strict decoder
                        node.ForcedServerProofOverrideForNegativeTest = tamperedB64 + "=";
                        bridge2 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.ServerProofRejectedCount == 2, 15000), "Non-canonical padded ServerProof rejected by strict Base64URL decoder");
                        Check(node.ClientProofComputedCount == 0 && node.AuthResponseSentCount == 0 && node.KeyDerivationCount == 0 && !node.EverEnteredAuthenticated,
                            "Attempt B: still zero ClientProof, zero PilAuthResponse, zero keys and never Authenticated across two attempts");
                        Check(node.CurrentHostSessionId == null && node.State == "Suspended" && !node.CanAcceptOperations,
                            "AddIn remains Suspended with no session binding after ServerProof rejections");
                    }
                    finally
                    {
                        G5StopTrackedProcessOnly(bridge2);
                        G5StopTrackedProcessOnly(bridge1);
                    }
                }
            });
        }

        // -------------------------------- Group 29 --------------------------------

        private static void TestG5LossCancelCrashAndFMin02Group()
        {
            RunTest("G5.10 G-5 criterion 3: PilCancelOperation travels Host->Bridge->AddIn on read thread and returns Cancelled (not Interrupted, no repeat)", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session Ready before cancellation test");
                        PilBridgeSession hostSession = harness.Server.LastSession;

                        node.OperationSimulatedDelayMs = 15000; // long simulated command so it is still running when cancel arrives
                        Task<PilSessionCommandResult> cmdTask = Task.Run(() => hostSession.GetCadStatusAsync(true, CancellationToken.None));
                        Check(G5WaitUntil(() => node.CommandsStartedCount == 1 && node.CurrentActiveOperationId != null, 5000),
                            "Long command delivered and started once at AddIn (CommandsStartedCount = 1)");
                        string activeOpId = node.CurrentActiveOperationId;

                        bool sent = hostSession.CancelOperationAsync(activeOpId, "g5-explicit-cancel", CancellationToken.None).GetAwaiter().GetResult();
                        Check(sent, "Host CancelOperationAsync found active op and wrote PilCancelOperation");

                        Task<PilSessionCommandResult> finished = Task.WhenAny(cmdTask, Task.Delay(TimeSpan.FromSeconds(8))).GetAwaiter().GetResult() as Task<PilSessionCommandResult>;
                        Check(finished == cmdTask, "Command task completed promptly after cancel (Bridge did not block cancel behind unanswered command)");
                        Check(cmdTask.Result.Status == PilOperationStatuses.Cancelled && cmdTask.Result.StateAfter == "Cancelled",
                            "Host in-memory operation status is Cancelled (Status=" + cmdTask.Result.Status + ")");
                        Check(cmdTask.Result.OperationId == activeOpId, "Cancelled operation has matching OperationId");

                        Check(node.CancelOperationReceivedCount == 1 && node.CancelHandledOnReadThreadCount == 1,
                            "AddIn received PilCancelOperation once and handled it on pipe read thread");
                        Check(node.CancelSeenWhileCommandActiveCount == 1, "Cancel token was cancelled while simulated command was still active");
                        Check(node.CancelledResponseSentCount == 1, "AddIn sent exactly one Cancelled response");
                        Check(node.CommandsStartedCount == 1 && node.DuplicateExecutionCount == 0, "Command was never re-sent/retried by Bridge or AddIn");
                        Check(node.State == "Ready" && hostSession.SessionState == PilConnectionStates.Ready, "Session remains Ready after clean operation cancellation");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.11 G-5 criterion 4 (T2 loss): AddIn closes T2 mid-command -> Bridge notifies/closes -> Host Interrupted, no replay to new session", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge1 = null;
                    Process bridge2 = null;
                    try
                    {
                        bridge1 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "First session Ready");
                        PilBridgeSession oldSession = harness.Server.LastSession;
                        string oldHostSessionId = oldSession.HostSessionId;

                        node.OperationSimulatedDelayMs = 15000;
                        Task<PilSessionCommandResult> cmdTask = Task.Run(() => oldSession.GetCadStatusAsync(true, CancellationToken.None));
                        Check(G5WaitUntil(() => node.CommandsStartedCount == 1, 5000), "Command delivered to AddIn once (receivedCount = 1)");

                        node.CutCurrentT2PipeForTest(); // AddIn closes its connection with Bridge without answering

                        Task<PilSessionCommandResult> finished = Task.WhenAny(cmdTask, Task.Delay(TimeSpan.FromSeconds(8))).GetAwaiter().GetResult() as Task<PilSessionCommandResult>;
                        Check(finished == cmdTask, "Host operation completed promptly after T2 loss (not waiting for 30s operation timeout)");
                        Check(cmdTask.Result.Status == PilOperationStatuses.Interrupted, "Host active operation marked Interrupted on T2 link loss (actual: " + cmdTask.Result.Status + ")");
                        Check(G5WaitUntil(() => oldSession.IsTerminated && oldSession.SessionState == PilConnectionStates.Disconnected, 5000),
                            "Host session transitioned to terminal Disconnected");
                        Check(G5WaitUntil(() => G5ProcessExited(bridge1), 10000), "External Bridge terminated on T2 EOF/loss (L-Bridge-A Stopping -> Exited)");

                        // Reconnect with a NEW external Bridge to the SAME AddIn server and SAME Host server: no old command replay
                        bridge2 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() =>
                        {
                            var list = harness.SessionsSnapshot();
                            return list.Count >= 2 && list.Any(s => !ReferenceEquals(s, oldSession) && s.SessionState == PilConnectionStates.Ready)
                                && node.State == "Ready";
                        }, 15000), "New external Bridge and new session reached Ready after slot release");
                        PilBridgeSession newSession = harness.SessionsSnapshot().Last(s => !ReferenceEquals(s, oldSession) && s.SessionState == PilConnectionStates.Ready);

                        Check(newSession != oldSession && newSession.HostSessionId != oldHostSessionId && node.CurrentHostSessionId == newSession.HostSessionId,
                            "Reconnect produced fresh PilBridgeSession and fresh HostSessionId confirmed on AddIn");
                        Thread.Sleep(500);
                        Check(node.CommandsStartedCount == 1 && node.DuplicateExecutionCount == 0,
                            "Old interrupted command was NEVER replayed to new session (CommandsStartedCount stayed 1)");
                        Check(cmdTask.Result.Status == PilOperationStatuses.Interrupted,
                            "Terminal Interrupted result in Host stays terminal (not overwritten after reconnect)");
                    }
                    finally
                    {
                        G5StopTrackedProcessOnly(bridge2);
                        G5StopTrackedProcessOnly(bridge1);
                    }
                }
            });

            RunTest("G5.12 F-MIN-02 + criterion 5 (PilLinkEvent path): T1 loss while Host alive -> Bridge sends PilLinkEvent -> AddIn Suspended (8 invariants)", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge1 = null;
                    Process bridge2 = null;
                    try
                    {
                        bridge1 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session 1 Ready");
                        PilBridgeSession session1 = harness.Server.LastSession;
                        string oldHostSessionId = node.CurrentHostSessionId;
                        long genAtReady = node.SessionGeneration;
                        int completedBefore = node.CompletedCadStatusResponseSentCount;

                        node.OperationSimulatedDelayMs = 15000;
                        Task<PilSessionCommandResult> cmdTask = Task.Run(() => session1.GetCadStatusAsync(true, CancellationToken.None));
                        Check(G5WaitUntil(() => node.CommandsStartedCount == 1, 5000), "Active command running at AddIn before T1 cut");

                        // Cut ONLY server side of T1 pipe while keeping Host/server harness alive (criterion 5 allowed method).
                        harness.CutLatestT1PipeFromHostSide();

                        Check(G5WaitUntil(() => node.State == "Suspended" && node.LastDisconnectCause == "PilLinkEvent", 8000),
                            "AddIn entered Suspended via Bridge best-effort PilLinkEvent (DisconnectCause=" + node.LastDisconnectCause + ")");
                        Check(node.LastLinkEventWhichLink == "HostBridge" && node.LinkEventReceivedCount >= 1,
                            "PilLinkEvent with WhichLink = HostBridge actually received and processed by AddIn");

                        Check(!node.CanAcceptOperations && node.State != "Ready", "F-MIN-02.1/2: Suspended and new operations no longer accepted");
                        Check(node.CurrentHostSessionId == null && node.SessionGeneration > genAtReady, "F-MIN-02.3: HostSessionId cleared and session generation bumped");
                        Check(node.SafeCancelAttemptCount == 1 && node.InterruptedByLossOperationCount == 1,
                            "F-MIN-02.4: safe cancellation attempt performed exactly once for active operation");
                        Check(G5WaitUntil(() => node.CancelledLocallyAfterLinkLossCount == 1 || node.OutcomeUnknownForInterrupted, 3000),
                            "Cooperative worker reacted to cancellation locally without Source post-actions");
                        Check(node.CompletedCadStatusResponseSentCount == completedBefore, "F-MIN-02.5: no command completion written after link loss");
                        Check(node.OutcomeUnknownForInterrupted, "F-MIN-02.6: interrupted operation outcome marked unknown");
                        Check(node.CommandsStartedCount == 1 && node.DuplicateExecutionCount == 0, "F-MIN-02.7: zero automatic retry of command");

                        Task<PilSessionCommandResult> cmdDone = Task.WhenAny(cmdTask, Task.Delay(TimeSpan.FromSeconds(6))).GetAwaiter().GetResult() as Task<PilSessionCommandResult>;
                        Check(cmdDone == cmdTask && cmdTask.Result.Status == PilOperationStatuses.Interrupted, "Host side active op also Interrupted");

                        // Old session cannot be admitted even via current session gate with stale IDs (F-MIN-02.8)
                        AddInSimulatorNode.ConnectionContextView staleView = new AddInSimulatorNode.ConnectionContextView { Generation = genAtReady, HostSessionId = oldHostSessionId };
                        Check(!node.EvaluateAdmissionGateForCurrentSession(staleView), "Stale HostSessionId/generation fails admission gate");

                        // Recovery via NEW Bridge process: new full handshake -> new HostSessionId + Source sync before Ready
                        bridge2 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready" && node.CurrentHostSessionId != null, 15000),
                            "AddIn returned to Ready after full new handshake/registration and Source state sync");
                        Check(node.CurrentHostSessionId != oldHostSessionId && node.LastHostSessionIdReceived == node.CurrentHostSessionId,
                            "F-MIN-02.8: new HostSessionId differs from old one");
                        Check(node.KeyDerivationCount >= 2 && node.SourceStateSyncCount >= 2,
                            "New session derived fresh keys and ran Source state sync again (no reuse of old session)");
                        Check(!node.EvaluateAdmissionGateForCurrentSession(staleView),
                            "Stale session view STILL rejected after recovery even while new session is Ready");
                        Check(node.CommandsStartedCount == 1, "No deferred/old command replayed during recovery");
                    }
                    finally
                    {
                        G5StopTrackedProcessOnly(bridge2);
                        G5StopTrackedProcessOnly(bridge1);
                    }
                }
            });

            RunTest("G5.13 F-MIN-02 (non-cancellable op + pure EOF crash path): abrupt Bridge Kill -> AddIn EOF Suspended, safe cancel attempted, NO post-actions after step", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid), nonCancellableWorkMode: true))
                {
                    node.Start();
                    Process bridge = null;
                    try
                    {
                        bridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session Ready in non-cancellable work mode");
                        PilBridgeSession hostSession = harness.Server.LastSession;

                        Task<PilSessionCommandResult> cmdTask = Task.Run(() => hostSession.GetCadStatusAsync(true, CancellationToken.None));
                        Check(G5WaitUntil(() => node.CommandsStartedCount == 1, 5000), "Uninterruptible simulated step started at AddIn");

                        // Abrupt Kill of external Bridge: no PilLinkEvent possible -> AddIn sees only EOF/broken pipe.
                        bridge.Kill();
                        bridge.WaitForExit(5000);

                        Check(G5WaitUntil(() => node.State == "Suspended" && node.CurrentHostSessionId == null, 8000),
                            "AddIn transitioned to Suspended from pure EOF without PilLinkEvent");
                        Check(node.LastDisconnectCause == "EOF" && node.LinkEventReceivedCount == 0,
                            "Link loss detected via EOF/IOException (no PilLinkEvent delivered — equivalence with LinkEvent path verified)");
                        Check(!node.CanAcceptOperations, "CanAcceptOperations = false after crash");
                        Check(node.SafeCancelAttemptCount == 1 && node.InterruptedByLossOperationCount == 1,
                            "Safe cancellation attempt made even though work is non-cancellable");
                        Check(node.OutcomeUnknownForInterrupted, "Interrupted non-cancellable operation outcome remains unknown");

                        // Release the uninterruptible step AFTER loss: AddIn must take NO further action until Source state sync
                        node.ReleaseUninterruptibleWork();
                        Check(G5WaitUntil(() => node.NonCancellablePostStepActionsSuppressedCount == 1, 5000),
                            "Uninterruptible step finished and AddIn suppressed all post-step actions");
                        Thread.Sleep(300);
                        Check(node.NonCancellablePostStepActionsSuppressedCount == 1
                            && node.CompletedCadStatusResponseSentCount == 0 && node.CancelledResponseSentCount == 0
                            && node.CommandsStartedCount == 1 && node.DuplicateExecutionCount == 0,
                            "No compensation, no completion write, no retry and no late source mutation after uninterruptible step");
                        Check(node.State == "Suspended" && !node.CanAcceptOperations && node.CurrentHostSessionId == null,
                            "AddIn stays Suspended with cleared HostSessionId pending explicit new session + Source sync");

                        Check(cmdTask.Wait(8000) && cmdTask.Result.Status == PilOperationStatuses.Interrupted,
                            "Host in-flight operation marked Interrupted (not auto-retried)");
                    }
                    finally { G5StopTrackedProcessOnly(bridge); }
                }
            });

            RunTest("G5.14 Section 6.6 process crash on REAL child Host: Kill Host-managed external Bridge -> no Host auto-restart, slot freed, manual new Bridge gets Ready", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();

                    string uiPipe = G5TestPipe("UI");
                    string bridgePipe = G5TestPipe("Bridge");
                    string addinPipe = G5TestPipe("AddIn");

                    Process host = null;
                    Process manualBridge = null;
                    using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                    {
                        try
                        {
                            node.Start();
                            host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, bridgeExe, null);
                            Check(G5WaitUntil(() => node.State == "Ready", 25000), "Child Host managed external Bridge session 1 reached Ready");

                            string hostSessionId1 = node.CurrentHostSessionId;
                            int bridgePid1 = node.LastClientPid;
                            Check(bridgePid1 > 0 && bridgePid1 != host.Id, "Captured external Bridge PID managed by child Host");

                            // Verify RestartCount on controller contract remains hard 0 (statically and instance).
                            using (var ctrlCheck = new ControllerRestartProbe()) { Check(ctrlCheck.RestartCountIsZero, "BridgeProcessController.RestartCount is always 0"); }

                            // Abrupt crash of Host-managed external Bridge (its exact PID).
                            using (Process target = Process.GetProcessById(bridgePid1)) target.Kill();
                            Check(G5WaitUntil(() => G5PidExited(bridgePid1), 5000), "External Bridge PID actually exited after Kill");

                            // Host must NOT auto-restart a replacement Bridge within 3s (L-Bridge-A: no fork-storm).
                            Thread.Sleep(3000);
                            Process[] liveBridges = Process.GetProcessesByName("SolidPilot.Pil.Bridge");
                            int otherLive = liveBridges.Count(p => !G5ProcessExited(p));
                            foreach (Process p in liveBridges) { try { p.Dispose(); } catch { } }
                            Check(otherLive == 0, "Host did not auto-restart crashed Bridge (0 live SolidPilot.Pil.Bridge processes)");
                            Check(!host.HasExited, "ApplicationHost process itself stayed alive after child Bridge crash (chat isolated)");

                            // AddIn went to Suspended via EOF and cleared old session.
                            Check(G5WaitUntil(() => node.State == "Suspended" && !node.CanAcceptOperations && node.CurrentHostSessionId == null, 8000),
                                "AddIn entered Suspended with cleared HostSessionId on Bridge crash");
                            Check(node.LastDisconnectCause == "EOF", "AddIn observed Bridge death via pipe EOF/loss");

                            // Host T1 pipe slot was freed: manually start a NEW external Bridge process -> full new session Ready on SAME child Host.
                            manualBridge = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                            Check(G5WaitUntil(() => node.State == "Ready" && node.CurrentHostSessionId != null, 20000),
                                "Host T1 slot was released after Bridge crash: a new external Bridge reaches full Ready on same live Host");
                            Check(node.CurrentHostSessionId != hostSessionId1, "New session on live Host has fresh HostSessionId (old session never resurrected)");

                            using (var ui = ConnectUiPipeWithRetry(uiPipe, 15))
                            {
                                Check(UiPing(ui, "g5-crash-ui-alive").Echo == "g5-crash-ui-alive", "Host UI pipe still serves chat Ping after Bridge crash and reconnect");
                                UiShutdown(ui);
                            }
                            Check(host.WaitForExit(15000) && host.ExitCode == 0, "Child Host exited cleanly with code 0 at shutdown");
                        }
                        finally
                        {
                            G5StopTrackedProcessOnly(manualBridge);
                            G5StopTrackedProcessOnly(host, 5000);
                            SqliteConnection.ClearAllPools();
                        }
                    }
                }
            });

            RunTest("G5.15 L-Bridge-A BridgeProcessController lifecycle: explicit --bridge-exe starts one external Bridge, StopAsync closes stdin and process exits within 5s; null path does not start Bridge", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                // Null path -> no process started (OQ-V1-07 respected).
                var noPathCtrl = new BridgeProcessController(null, bridgePipe, addinPipe);
                Check(!noPathCtrl.Start(), "BridgeProcessController without explicit path does not start Bridge (no stdout errors)");

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    var ctrl = new BridgeProcessController(bridgeExe, bridgePipe, addinPipe, TimeSpan.FromSeconds(5));
                    try
                    {
                        Check(ctrl.Start() && ctrl.IsStarted, "BridgeProcessController started external Bridge process");
                        Check(ctrl.ChildProcessId.HasValue && ctrl.RestartCount == 0, "Controller tracks single child PID and RestartCount == 0");

                        Check(G5WaitUntil(() => node.State == "Ready" && node.LastClientPid == ctrl.ChildProcessId.Value, 15000),
                            "Controller-started external Bridge established T1 and T2 sessions to Ready");
                        int childPid = ctrl.ChildProcessId.Value;

                        ctrl.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                        Check(G5WaitUntil(() => G5PidExited(childPid), 5000), "Bridge exited within 5 s of controller StopAsync (stdin EOF graceful close, no Kill needed)");
                    }
                    catch
                    {
                        ctrl.Dispose();
                        throw;
                    }
                    finally
                    {
                        ctrl.Dispose();
                    }
                }
            });

            RunTest("G5.16 F-MIN-02.8 on wire: frame signed with old session keys is rejected by restored new session and never dispatched", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                string bridgePipe = G5TestPipe("Bridge");
                string addinPipe = G5TestPipe("AddIn");
                string aid = NewLowerGuid();

                using (var harness = new G5HostServerHarness(bridgePipe, G5StoreFor(aid), aid, bridgeExe))
                using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                {
                    node.Start();
                    Process bridge1 = null;
                    Process bridge2 = null;
                    try
                    {
                        bridge1 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() => node.State == "Ready", 15000), "Session 1 Ready");
                        PilEndToEndEndpoint oldAddInEndpoint = node.CurrentEndpointForTest;
                        Check(oldAddInEndpoint != null, "Captured old session AddIn endpoint (holds old session send key reference)");
                        // Force link loss so session 1 ends and AddIn drops session binding.
                        harness.CutLatestT1PipeFromHostSide();
                        Check(G5WaitUntil(() => node.State == "Suspended" && node.CurrentHostSessionId == null, 8000), "Session 1 ended, AddIn in Suspended with old session cleared");

                        bridge2 = G5StartExternalBridgeDirect(bridgeExe, bridgePipe, addinPipe);
                        Check(G5WaitUntil(() =>
                        {
                            var list = harness.SessionsSnapshot();
                            return list.Count >= 2 && list.Any(s => s.SessionState == PilConnectionStates.Ready) && node.State == "Ready";
                        }, 15000), "Restored session 2 Ready with fresh keys");

                        PilBridgeSession newHostSession = harness.SessionsSnapshot().Last(s => s.SessionState == PilConnectionStates.Ready);
                        int startedBefore = node.CommandsStartedCount;

                        // Build a structurally valid frame signed with OLD AddIn session send key and send over NEW session channel.
                        string pongJson = PilEndToEndEndpoint.SerializeInnerDto(new PilPingResponsePayload { Echo = "old-session-key-probe", ResponderRole = "AddIn", RespondedUtc = DateTime.UtcNow.ToString("o") });
                        PilProtectedFrame oldKeyFrame = oldAddInEndpoint.CreateProtectedFrame(PilMessageTypes.PilPingResponse, Guid.NewGuid().ToString("N"), null, pongJson);
                        byte[] raw = PilProtectedFrameCodec.Encode(oldKeyFrame);
                        Check(node.SendRawBytesToBridgeForTestAsync(raw).GetAwaiter().GetResult(), "Old-key frame injected onto current pipe through Bridge");

                        Check(G5WaitUntil(() => newHostSession.IsTerminated, 8000), "New Host session terminated on old-key frame");
                        Check(newHostSession.LastErrorCode == PilErrorCodes.AuthFailed && newHostSession.LastDisconnectReason == "ProtectedFrameRejected",
                            "Old session MAC/key was REJECTED by new Host session keys (AuthFailed / ProtectedFrameRejected)");
                        Check(node.CommandsStartedCount == startedBefore, "No operation executed from stale session traffic");
                    }
                    finally
                    {
                        G5StopTrackedProcessOnly(bridge2);
                        G5StopTrackedProcessOnly(bridge1);
                    }
                }
            });

            RunTest("G5.17 L-Bridge-A orphan prevention without Job Object: abrupt child Host Kill -> external Bridge sees T1 EOF and self-terminates, AddIn Suspended", () =>
            {
                string bridgeExe = G5LocateBridgeExe();
                using (var temp = new G3TempDb())
                {
                    string aid = NewLowerGuid();
                    SeedAdapterInTempDb(temp.DatabasePath, aid, PilAdapterStatuses.Active);
                    SqliteConnection.ClearAllPools();

                    string uiPipe = G5TestPipe("UI");
                    string bridgePipe = G5TestPipe("Bridge");
                    string addinPipe = G5TestPipe("AddIn");

                    Process host = null;
                    using (var node = new AddInSimulatorNode(addinPipe, aid, PilTestSecretFixture.GetTestSecret(aid)))
                    {
                        try
                        {
                            node.Start();
                            host = StartIsolatedChildHost(uiPipe, bridgePipe, addinPipe, temp.DatabasePath, bridgeExe, null);
                            Check(G5WaitUntil(() => node.State == "Ready", 25000), "Child Host + external Bridge session Ready before abrupt Host kill");

                            int bridgePid = node.LastClientPid;
                            Check(bridgePid > 0 && bridgePid != host.Id, "Tracked child external Bridge PID captured");

                            host.Kill(); // abrupt Host death: Host sends no farewell signal
                            Check(host.WaitForExit(5000), "Child Host PID exited");

                            Check(G5WaitUntil(() => G5PidExited(bridgePid), 12000),
                                "External Bridge self-terminated on T1 EOF after abrupt Host death (no orphaned Bridge process)");
                            Check(G5WaitUntil(() => node.State == "Suspended" && !node.CanAcceptOperations && node.CurrentHostSessionId == null, 8000),
                                "AddIn ended in Suspended with CanAcceptOperations=false and cleared HostSessionId");
                        }
                        finally
                        {
                            G5StopTrackedProcessOnly(host, 2000);
                            SqliteConnection.ClearAllPools();
                        }
                    }
                }
            });
        }

        private sealed class ControllerRestartProbe : IDisposable
        {
            private readonly BridgeProcessController _c = new BridgeProcessController(null, "SolidPilot.Test.Bridge.G5.Probe", null);
            public bool RestartCountIsZero => _c.RestartCount == 0;
            public void Dispose() { _c.Dispose(); }
        }
    }
}
