using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Ipc;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Integration;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;
using SolidPilot.Core.Integration;

namespace Pil.G1.Contracts.Tests
{
    internal static partial class Program
    {
        private static string P41CandidatePipe()
        {
            string name = PairingCandidatePipeNames.TestPrefix + Guid.NewGuid().ToString("N");
            PairingCandidatePipeNames.ValidatePipeName(name);
            return name;
        }

        private static PairingCandidateServerOptions P41FastOptions(string expectedImage = null)
        {
            return new PairingCandidateServerOptions
            {
                ExpectedClientProcessName = expectedImage ?? CurrentProcessFileName(),
                PromptTokenTtl = TimeSpan.FromSeconds(30),
                InitialHelloTimeout = TimeSpan.FromSeconds(4),
                HeartbeatTimeout = TimeSpan.FromSeconds(6),
                HandoffWaitTimeout = TimeSpan.FromSeconds(6),
                ExchangeTimeout = TimeSpan.FromSeconds(8)
            };
        }

        private static async Task<bool> P41WaitForAsync(Func<bool> condition, TimeSpan timeout)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (condition()) return true;
                await Task.Delay(40).ConfigureAwait(false);
            }
            return condition();
        }

        private sealed class P41Stack : IDisposable
        {
            public readonly string PipeName = P41CandidatePipe();
            public readonly PilProvisioningCoordinator Coordinator;
            public readonly UIConfirmedPairingConsent Consent;
            public readonly PairingCandidateRegistry Registry;
            private CancellationTokenSource _serverCts;
            private Task _serverTask;

            public P41Stack(
                IAdapterRegistryRepository repo,
                ISecretStore32 hostStore,
                PairingCandidateServerOptions options = null,
                IUserPairingConsent overrideConsent = null,
                bool nullConsent = false,
                Func<DateTimeOffset> clock = null)
            {
                Consent = new UIConfirmedPairingConsent(clock);
                IUserPairingConsent effective = nullConsent ? null : (overrideConsent ?? Consent);
                Coordinator = new PilProvisioningCoordinator(repo, hostStore, effective, clock);
                Registry = new PairingCandidateRegistry(Coordinator, Consent, options ?? P41FastOptions(), clock);
                Consent.SetCandidateGenerationValidator(Registry.IsCandidateGenerationValid);
            }

            public void Start()
            {
                _serverCts = new CancellationTokenSource();
                _serverTask = Task.Run(() => Registry.RunServerAsync(PipeName, _serverCts.Token));
            }

            public void Dispose()
            {
                try { if (_serverCts != null) _serverCts.Cancel(); } catch { }
                try { Registry.Dispose(); } catch { }
                try { if (_serverTask != null) Task.WhenAny(_serverTask, Task.Delay(3000)).GetAwaiter().GetResult(); } catch { }
                try { Coordinator.Dispose(); } catch { }
                try { if (_serverCts != null) _serverCts.Dispose(); } catch { }
            }
        }

        private sealed class P41CandidateClient : IDisposable
        {
            public readonly NamedPipeClientStream Pipe;
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public int StopHbFlag;
            public readonly TaskCompletionSource<bool> HelloSent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<PairingCandidateEnvelope> Approved = new TaskCompletionSource<PairingCandidateEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<string> Closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<ProvisioningClientResult> Provisioned = new TaskCompletionSource<ProvisioningClientResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            public byte[] LastActivatedSecret32;
            public Task Worker;

            public P41CandidateClient(NamedPipeClientStream pipe) { Pipe = pipe; }

            public void Dispose()
            {
                try { Cts.Cancel(); } catch { }
                try { Pipe.Dispose(); } catch { }
                try { if (Worker != null) Task.WhenAny(Worker, Task.Delay(3000)).GetAwaiter().GetResult(); } catch { }
                try { Cts.Dispose(); } catch { }
            }
        }

        private static async Task<P41CandidateClient> P41ConnectCandidateAsync(
            string pipeName, string adapterId, string instanceId, ISecretStore32 addInStore,
            bool autoProvisionOnApprove = true, int heartbeatMs = 100,
            Func<NamedPipeClientStream, P41CandidateClient, Task> manualAfterHelloAsync = null)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var cts = new CancellationTokenSource(5000))
                await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);

            var handle = new P41CandidateClient(pipe);
            handle.Worker = Task.Run(() => RunP41ClientLoopAsync(handle, adapterId, instanceId, addInStore, autoProvisionOnApprove, heartbeatMs, manualAfterHelloAsync));
            return handle;
        }

        private static async Task RunP41ClientLoopAsync(
            P41CandidateClient handle, string adapterId, string instanceId, ISecretStore32 addInStore,
            bool autoProvisionOnApprove, int heartbeatMs,
            Func<NamedPipeClientStream, P41CandidateClient, Task> manualAfterHelloAsync)
        {
            NamedPipeClientStream pipe = handle.Pipe;
            CancellationToken token = handle.Cts.Token;
            var writeGate = new SemaphoreSlim(1, 1);
            try
            {
                await PairingCandidateCodec.WriteAsync(pipe, new PairingCandidateEnvelope
                {
                    Version = PairingCandidateCodec.ProtocolVersion,
                    Kind = PairingCandidateMessageKinds.CandidateHello,
                    AdapterId = adapterId,
                    AdapterInstanceId = instanceId
                }, token).ConfigureAwait(false);
                handle.HelloSent.TrySetResult(true);

                Task hbTask = Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested && Volatile.Read(ref handle.StopHbFlag) == 0)
                    {
                        try { await Task.Delay(heartbeatMs, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                        if (token.IsCancellationRequested || Volatile.Read(ref handle.StopHbFlag) != 0) break;
                        try
                        {
                            await writeGate.WaitAsync(token).ConfigureAwait(false);
                            try
                            {
                                await PairingCandidateCodec.WriteAsync(pipe, new PairingCandidateEnvelope
                                {
                                    Version = PairingCandidateCodec.ProtocolVersion,
                                    Kind = PairingCandidateMessageKinds.CandidateHeartbeat
                                }, token).ConfigureAwait(false);
                            }
                            finally { writeGate.Release(); }
                        }
                        catch { break; }
                    }
                });

                if (manualAfterHelloAsync != null)
                {
                    await manualAfterHelloAsync(pipe, handle).ConfigureAwait(false);
                    handle.Closed.TrySetResult("ManualDone");
                    return;
                }

                while (!token.IsCancellationRequested)
                {
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        readCts.CancelAfter(TimeSpan.FromSeconds(25));
                        PairingCandidateEnvelope frame = await PairingCandidateCodec.ReadAsync(pipe, readCts.Token).ConfigureAwait(false);
                        if (frame == null)
                        {
                            handle.Closed.TrySetResult("EOF");
                            return;
                        }
                        if (string.Equals(frame.Kind, PairingCandidateMessageKinds.CandidateClosed, StringComparison.Ordinal))
                        {
                            handle.Closed.TrySetResult(frame.Status ?? "CandidateClosed");
                            return;
                        }
                        if (string.Equals(frame.Kind, PairingCandidateMessageKinds.CandidateApproved, StringComparison.Ordinal))
                        {
                            handle.Approved.TrySetResult(frame);
                            Volatile.Write(ref handle.StopHbFlag, 1);
                            try { await Task.WhenAny(hbTask, Task.Delay(1500)).ConfigureAwait(false); } catch { }

                            if (autoProvisionOnApprove)
                            {
                                using (var provCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                                {
                                    provCts.CancelAfter(TimeSpan.FromSeconds(20));
                                    ProvisioningClientResult res = await ProvisioningClientCore.RunOverStreamAsync(
                                        pipe, adapterId, instanceId, Guid.NewGuid().ToString("D"),
                                        (aid, sec, ct) => SecretStoreSync.SaveAndVerifyAsync(addInStore, aid, sec, ct),
                                        async (aid, ct) => { try { return await addInStore.DeleteSecretAsync(aid, ct).ConfigureAwait(false); } catch { return false; } },
                                        secret => { handle.LastActivatedSecret32 = (byte[])secret.Clone(); return Task.CompletedTask; },
                                        provCts.Token).ConfigureAwait(false);
                                    handle.Provisioned.TrySetResult(res);
                                }
                            }
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                handle.Closed.TrySetResult("Cancelled");
            }
            catch (Exception ex)
            {
                handle.Closed.TrySetResult("Ex:" + ex.GetType().Name);
            }
            finally
            {
                handle.Closed.TrySetResult("WorkerExited");
                handle.Provisioned.TrySetResult(new ProvisioningClientResult { Success = false, ErrorCode = "ClientLoopEndedBeforeCompletion", Message = "Client worker exited before provisioning completed." });
            }
        }

        private static async Task<NamedPipeClientStream> P41RawConnectAsync(string pipeName)
        {
            var c = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using (var cts = new CancellationTokenSource(5000))
                await c.ConnectAsync(cts.Token).ConfigureAwait(false);
            return c;
        }

        private sealed class P41UiPipeClient : IDisposable
        {
            private readonly NamedPipeClientStream _pipe;
            private readonly Task _reader;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private readonly object _gate = new object();
            private readonly List<IpcEnvelope> _inbox = new List<IpcEnvelope>();
            private readonly SemaphoreSlim _arrived = new SemaphoreSlim(0);
            public readonly List<string> ObservedPayloadJson = new List<string>();
            public readonly List<string> ObservedFullJson = new List<string>();

            private P41UiPipeClient(NamedPipeClientStream pipe)
            {
                _pipe = pipe;
                _reader = Task.Run(async () =>
                {
                    try
                    {
                        while (!_cts.IsCancellationRequested)
                        {
                            byte[] frame = await IpcFraming.ReadFrameAsync(_pipe, _cts.Token).ConfigureAwait(false);
                            if (frame == null) break;
                            var env = IpcMessageCodec.DecodeEnvelope(frame);
                            lock (_gate)
                            {
                                _inbox.Add(env);
                                if (env.Payload != null) ObservedPayloadJson.Add(env.Payload);
                                ObservedFullJson.Add(Encoding.UTF8.GetString(frame));
                            }
                            try { _arrived.Release(); } catch { }
                        }
                    }
                    catch { }
                });
            }

            public static async Task<P41UiPipeClient> ConnectAsync(string pipeName)
            {
                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                using (var cts = new CancellationTokenSource(8000))
                    await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);
                return new P41UiPipeClient(pipe);
            }

            public async Task SendAsync(string type, string requestId, object payload)
            {
                IpcEnvelope env;
                switch (type)
                {
                    case IpcMessageTypes.PairingCandidatesRequest:
                        env = IpcMessageCodec.Create(type, requestId, (EmptyPayload)payload);
                        break;
                    case IpcMessageTypes.PairingDecisionRequest:
                        env = IpcMessageCodec.Create(type, requestId, (PairingDecisionRequestPayload)payload);
                        break;
                    case IpcMessageTypes.PingRequest:
                        env = IpcMessageCodec.Create(type, requestId, (PingRequestPayload)payload);
                        break;
                    case IpcMessageTypes.StartOperationRequest:
                        env = IpcMessageCodec.Create(type, requestId, (StartOperationRequestPayload)payload);
                        break;
                    case IpcMessageTypes.CancelRequest:
                        env = IpcMessageCodec.Create(type, requestId, (CancelRequestPayload)payload);
                        break;
                    case IpcMessageTypes.HostShutdownRequest:
                        env = IpcMessageCodec.Create(type, requestId, (HostShutdownRequestPayload)payload);
                        break;
                    default:
                        throw new InvalidOperationException("Test client unsupported send type " + type);
                }
                byte[] bytes = IpcMessageCodec.Encode(env);
                lock (_gate)
                {
                    ObservedPayloadJson.Add(env.Payload);
                    ObservedFullJson.Add(Encoding.UTF8.GetString(bytes));
                }
                await IpcFraming.WriteFrameAsync(_pipe, bytes, CancellationToken.None).ConfigureAwait(false);
            }

            public async Task<IpcEnvelope> WaitForAsync(string messageType, string requestId, TimeSpan timeout)
            {
                DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
                while (true)
                {
                    lock (_gate)
                    {
                        int idx = _inbox.FindIndex(e =>
                            string.Equals(e.MessageType, messageType, StringComparison.Ordinal)
                            && string.Equals(e.RequestId, requestId, StringComparison.Ordinal));
                        if (idx >= 0)
                        {
                            IpcEnvelope found = _inbox[idx];
                            _inbox.RemoveAt(idx);
                            return found;
                        }
                    }

                    TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                        throw new TimeoutException("Timed out waiting for UI IPC " + messageType + " (req=" + requestId + ")");
                    using (var cts = new CancellationTokenSource(remaining))
                    {
                        try { await _arrived.WaitAsync(cts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { }
                    }
                }
            }

            public void Dispose()
            {
                try { _cts.Cancel(); } catch { }
                try { _pipe.Dispose(); } catch { }
            }
        }

        private sealed class P41IpcHostHandle : IDisposable
        {
            public readonly string PipeName = "SolidPilot.Test.UI." + Guid.NewGuid().ToString("N");
            public readonly CancellationTokenSource HostCts = new CancellationTokenSource();
            public Task ServerTask;
            public IpcServer Server;

            public static async Task<P41IpcHostHandle> StartAsync(PairingUiIpcService service)
            {
                var h = new P41IpcHostHandle();
                h.Server = new IpcServer(h.PipeName, h.HostCts) { PairingUiService = service };
                h.ServerTask = h.Server.RunAsync(h.HostCts.Token);
                await Task.Delay(80).ConfigureAwait(false);
                return h;
            }

            public void Dispose()
            {
                try { HostCts.Cancel(); } catch { }
                try { if (ServerTask != null) Task.WhenAny(ServerTask, Task.Delay(4000)).GetAwaiter().GetResult(); } catch { }
                try { HostCts.Dispose(); } catch { }
            }
        }

        private static string P41ReadNewDiagnosticsLines(long offsetBefore, int maxBytes = 256 * 1024)
        {
            string path = DiagnosticLogger.CurrentLogPath;
            try
            {
                if (!File.Exists(path)) return string.Empty;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < offsetBefore) offsetBefore = 0; // logger truncated on size cap
                    fs.Seek(Math.Min(offsetBefore, fs.Length), SeekOrigin.Begin);
                    int toRead = (int)Math.Min(maxBytes, Math.Max(0, fs.Length - fs.Position));
                    byte[] buf = new byte[toRead];
                    int read = fs.Read(buf, 0, toRead);
                    return Encoding.UTF8.GetString(buf, 0, read);
                }
            }
            catch { return string.Empty; }
        }

        private static long P41DiagnosticsLength()
        {
            try
            {
                string path = DiagnosticLogger.CurrentLogPath;
                return File.Exists(path) ? new FileInfo(path).Length : 0L;
            }
            catch { return 0L; }
        }

        private static string P41RepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 10 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "SolidPilot.sln"))) return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new InvalidOperationException("Could not locate repo root (SolidPilot.sln) from " + AppContext.BaseDirectory);
        }

        // =========================================================================
        // GROUP 32 — Discovery, PID/image, PromptToken rules, identity re-check
        // =========================================================================

        private static void TestP41PairingDiscoveryAndTokenGroup()
        {
            RunTest("P4.1-32.01 Discovery of live unpaired candidate over local pipe with real OS client PID (no LastSession / Bridge PID)", () =>
            {
                using (var db = new G3TempDb())
                using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32()))
                {
                    stack.Start();
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    using (var client = P41ConnectCandidateAsync(stack.PipeName, aid, iid, new FakeSecretStore32()).GetAwaiter().GetResult())
                    {
                        client.HelloSent.Task.GetAwaiter().GetResult();
                        Check(P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "Candidate appeared in live registry");
                        List<PairingCandidateInfo> snap = stack.Registry.GetCandidatesSnapshot();
                        Check(snap.Count == 1, "Exactly one candidate in snapshot");
                        PairingCandidateInfo info = snap[0];
                        int realPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                        Check(info.AdapterId == aid && info.AdapterInstanceId == iid, "Candidate carries AdapterId and AdapterInstanceId from held socket");
                        Check(info.ClientProcessId == realPid, "ClientProcessId comes from OS pipe query (" + info.ClientProcessId + ") and equals test process PID");
                        Check(info.ImageName == CurrentProcessFileName(), "ImageName resolved from OS image path");
                        Check(info.ConnectionGeneration > 0 && info.PromptToken != null && info.PromptToken.Length == 43, "ConnectionGeneration and 43-char PromptToken present");
                        Check(info.PromptToken != info.AdapterId && info.PromptToken != info.AdapterInstanceId, "PromptToken is opaque random token, not ID");
                    }
                    Check(P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 0, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(),
                        "Candidate removed from registry after client disconnects");
                }
            });

            RunTest("P4.1-32.02 OS PID and image checks reject wrong SLDWORKS image or wrong PID and write zero bytes", () =>
            {
                using (var db = new G3TempDb())
                {
                    var opts = new PairingCandidateServerOptions { ExpectedClientProcessName = "SLDWORKS.exe" };
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32(), opts))
                    {
                        stack.Start();
                        using (NamedPipeClientStream raw = P41RawConnectAsync(stack.PipeName).GetAwaiter().GetResult())
                        {
                            string aid = NewLowerGuid(), iid = NewLowerGuid();
                            try
                            {
                                PairingCandidateCodec.WriteAsync(raw, new PairingCandidateEnvelope
                                {
                                    Version = 1, Kind = PairingCandidateMessageKinds.CandidateHello, AdapterId = aid, AdapterInstanceId = iid
                                }, CancellationToken.None).GetAwaiter().GetResult();
                            }
                            catch (IOException)
                            {
                                // Server already closed pipe immediately after OS image check rejection — acceptable Fail-Closed path.
                            }

                            bool gotEofOrBroken = false;
                            bool gotAnyBytes = false;
                            try
                            {
                                using (var rcts = new CancellationTokenSource(3000))
                                {
                                    byte[] got = IpcFraming.ReadFrameAsync(raw, rcts.Token).GetAwaiter().GetResult();
                                    if (got != null && got.Length > 0) gotAnyBytes = true;
                                    else gotEofOrBroken = true;
                                }
                            }
                            catch (IOException) { gotEofOrBroken = true; }
                            Check(!gotAnyBytes && gotEofOrBroken, "Untrusted non-SLDWORKS image gets ZERO bytes written (EOF/broken pipe)");
                            Check(stack.Registry.ActiveCandidateCount == 0, "Wrong image process never appears as candidate");
                            Check(stack.Registry.GetCandidatesSnapshot().Count == 0, "Snapshot empty for wrong image");
                        }
                    }

                    // ExpectedClientProcessId mismatch rejects even when image name matches.
                    var optsPid = P41FastOptions();
                    optsPid.ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id + 12345;
                    using (var stackPid = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32(), optsPid))
                    {
                        stackPid.Start();
                        using (var client = P41ConnectCandidateAsync(stackPid.PipeName, NewLowerGuid(), NewLowerGuid(), new FakeSecretStore32()).GetAwaiter().GetResult())
                        {
                            string closed = client.Closed.Task.GetAwaiter().GetResult();
                            Check(closed != null, "PID mismatch closed candidate connection (" + closed + ")");
                            Check(stackPid.Registry.ActiveCandidateCount == 0, "No candidate registered on PID mismatch");
                        }
                    }

                    // Exact expected OS PID match accepts.
                    var optsExact = P41FastOptions();
                    optsExact.ExpectedClientProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;
                    using (var stackExact = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32(), optsExact))
                    {
                        stackExact.Start();
                        using (var client = P41ConnectCandidateAsync(stackExact.PipeName, NewLowerGuid(), NewLowerGuid(), new FakeSecretStore32()).GetAwaiter().GetResult())
                        {
                            client.HelloSent.Task.GetAwaiter().GetResult();
                            bool ok = P41WaitForAsync(() => stackExact.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            Check(ok, "Matching expected PID and image accepted");
                        }
                    }
                }
            });

            RunTest("P4.1-32.03 Disconnect removes candidate immediately and reconnect creates new ConnectionGeneration", () =>
            {
                using (var db = new G3TempDb())
                using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32()))
                {
                    stack.Start();
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    long firstGen;
                    string firstToken;
                    using (var c1 = P41ConnectCandidateAsync(stack.PipeName, aid, iid, new FakeSecretStore32()).GetAwaiter().GetResult())
                    {
                        c1.HelloSent.Task.GetAwaiter().GetResult();
                        Check(P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "First connection visible");
                        PairingCandidateInfo snap1 = stack.Registry.GetCandidatesSnapshot().Single();
                        firstGen = snap1.ConnectionGeneration;
                        firstToken = snap1.PromptToken;
                        Check(stack.Registry.IsPromptTokenOutstanding(firstToken), "Token outstanding before disconnect");

                        c1.Pipe.Dispose(); // abrupt close of held pipe
                        bool goneAndTokenInvalid = P41WaitForAsync(
                            () => stack.Registry.ActiveCandidateCount == 0 && !stack.Registry.IsPromptTokenOutstanding(firstToken),
                            TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                        Check(goneAndTokenInvalid, "Candidate removed AND its PromptToken invalidated immediately on socket close");
                    }

                    using (var c2 = P41ConnectCandidateAsync(stack.PipeName, aid, iid, new FakeSecretStore32()).GetAwaiter().GetResult())
                    {
                        c2.HelloSent.Task.GetAwaiter().GetResult();
                        Check(P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "Second connection visible");
                        PairingCandidateInfo snap2 = stack.Registry.GetCandidatesSnapshot().Single();
                        Check(snap2.ConnectionGeneration != firstGen, "New connection has a NEW ConnectionGeneration");
                        PairingPromptDecision d = stack.Registry.EvaluateDecision(firstToken, true);
                        Check(d.Kind == PairingPromptDecisionKind.Rejected, "Old connection's token rejected for new connection");
                    }
                }
            });

            RunTest("P4.1-32.04 PromptToken invalidated on connection break: decision fails closed, zero secret writes", () =>
            {
                using (var db = new G3TempDb())
                {
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), hostStore))
                    {
                        stack.Start();
                        string aid = NewLowerGuid(), iid = NewLowerGuid();
                        string token;
                        using (var c = P41ConnectCandidateAsync(stack.PipeName, aid, iid, addInStore).GetAwaiter().GetResult())
                        {
                            c.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            token = stack.Registry.GetCandidatesSnapshot().Single().PromptToken;
                            c.Pipe.Dispose();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 0, TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                        }

                        PairingPromptDecision dec = stack.Registry.EvaluateDecision(token, true);
                        Check(dec.Kind == PairingPromptDecisionKind.Rejected, "Decision on disconnected candidate's token rejected (" + dec.ErrorCode + ")");
                        Check(hostStore.SaveCount == 0 && addInStore.SaveCount == 0, "Zero secret writes after disconnect token attempt");
                        Check(stack.Consent.PendingTicketCount == 0, "No pending consent ticket created");
                    }
                }
            });

            RunTest("P4.1-32.05 PromptToken TTL expiry and one-time atomic consumption under concurrency", () =>
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                Func<DateTimeOffset> manualClock = () => now;
                using (var db = new G3TempDb())
                {
                    var opts = P41FastOptions();
                    opts.PromptTokenTtl = TimeSpan.FromSeconds(5);
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32(), opts, null, false, manualClock))
                    {
                        stack.Start();
                        using (var c1 = P41ConnectCandidateAsync(stack.PipeName, NewLowerGuid(), NewLowerGuid(), new FakeSecretStore32()).GetAwaiter().GetResult())
                        {
                            c1.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            string token = stack.Registry.GetCandidatesSnapshot().Single().PromptToken;
                            now = now.AddSeconds(6);
                            PairingPromptDecision d = stack.Registry.EvaluateDecision(token, true);
                            Check(d.Kind == PairingPromptDecisionKind.Rejected && d.ErrorCode == "PromptTokenExpired", "Expired PromptToken rejected with PromptTokenExpired (got " + d.ErrorCode + ")");
                        }
                    }

                    using (var db2 = new G3TempDb())
                    {
                        var hostStore = new FakeSecretStore32();
                        var addInStore = new FakeSecretStore32();
                        using (var stack2 = new P41Stack(NewTempSqliteRepo(db2), hostStore))
                        {
                            stack2.Start();
                            using (var c2 = P41ConnectCandidateAsync(stack2.PipeName, NewLowerGuid(), NewLowerGuid(), addInStore).GetAwaiter().GetResult())
                            {
                                c2.HelloSent.Task.GetAwaiter().GetResult();
                                P41WaitForAsync(() => stack2.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                                PairingCandidateInfo info = stack2.Registry.GetCandidatesSnapshot().Single();
                                var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() => stack2.Registry.EvaluateDecision(info.PromptToken, true))).ToArray();
                                Task.WaitAll(tasks);
                                int approvedCount = tasks.Count(t => t.Result.Kind == PairingPromptDecisionKind.StartApproved);
                                int rejectedCount = tasks.Count(t => t.Result.Kind == PairingPromptDecisionKind.Rejected);
                                Check(approvedCount == 1 && rejectedCount == 15, "Exactly 1 of 16 concurrent token consumptions approved (approved=" + approvedCount + ")");

                                string winningTicket = tasks.Select(t => t.Result).First(r => r.Kind == PairingPromptDecisionKind.StartApproved).SessionTicketId;
                                PairingOperationResult pr = stack2.Registry.RunPairingSessionAsync(winningTicket, CancellationToken.None).GetAwaiter().GetResult();
                                Check(pr.Success, "Single winning ticket completed Pairing cleanly");
                                Check(hostStore.Count == 1, "Only one secret record in Host store after 16-way race");
                                // Replay same token again -> rejected as consumed:
                                PairingPromptDecision replay = stack2.Registry.EvaluateDecision(info.PromptToken, true);
                                Check(replay.Kind == PairingPromptDecisionKind.Rejected && replay.ErrorCode == "PromptTokenInvalid", "Consumed token cannot be replayed");
                            }
                        }
                    }
                }
            });

            RunTest("P4.1-32.06 Consent binding to AdapterId, AdapterInstanceId, PID and ConnectionGeneration; null consent Fail-Closed", () =>
            {
                using (var db = new G3TempDb())
                using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32()))
                {
                    stack.Start();
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    using (var c = P41ConnectCandidateAsync(stack.PipeName, aid, iid, new FakeSecretStore32()).GetAwaiter().GetResult())
                    {
                        c.HelloSent.Task.GetAwaiter().GetResult();
                        P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                        PairingCandidateInfo info = stack.Registry.GetCandidatesSnapshot().Single();

                        // Discovery alone (without user decision) NEVER yields consent:
                        Check(!stack.Consent.ConfirmPairingAsync(aid, iid, CancellationToken.None).GetAwaiter().GetResult(),
                            "IUserPairingConsent returns false when user never clicked confirm (discovery is not consent)");
                        Check(!stack.Consent.ConfirmPairingAsync(NewLowerGuid(), iid, CancellationToken.None).GetAwaiter().GetResult(),
                            "IUserPairingConsent returns false for different AdapterId");

                        PairingPromptDecision okDec = stack.Registry.EvaluateDecision(info.PromptToken, true);
                        Check(okDec.Kind == PairingPromptDecisionKind.StartApproved, "Approved decision registered ticket");
                        // Ticket is bound to exact (aid, iid):
                        Check(!stack.Consent.ConfirmPairingAsync(aid, NewLowerGuid(), CancellationToken.None).GetAwaiter().GetResult(),
                            "Ticket does not match different AdapterInstanceId");
                        // Correct pair consumes ticket exactly once:
                        Check(stack.Consent.ConfirmPairingAsync(aid, iid, CancellationToken.None).GetAwaiter().GetResult(), "First ConfirmPairingAsync with exact IDs succeeds");
                        Check(!stack.Consent.ConfirmPairingAsync(aid, iid, CancellationToken.None).GetAwaiter().GetResult(), "Second ConfirmPairingAsync fails (one-time ticket)");

                        // Validator rejects nonexistent key / wrong generation:
                        Check(!stack.Registry.IsCandidateGenerationValid("nonexistent-key", info.ConnectionGeneration), "Generation validator rejects unknown candidate key");
                    }
                }

                using (var db2 = new G3TempDb())
                {
                    var hostStore = new FakeSecretStore32();
                    using (var stackNull = new P41Stack(NewTempSqliteRepo(db2), hostStore, null, null, nullConsent: true))
                    {
                        PairingOperationResult r = stackNull.Coordinator.BeginPairingAsync(NewLowerGuid(), NewLowerGuid(), ProvPipeName(), null, CancellationToken.None).GetAwaiter().GetResult();
                        Check(!r.Success && r.ErrorCode == PilIntegrationErrorCodes.PairingConsentDenied, "Coordinator with null IUserPairingConsent fails closed with PairingConsentDenied");
                        Check(hostStore.SaveCount == 0, "Zero secret writes with null consent provider");
                    }
                }
            });

            RunTest("P4.1-32.07 User cancellation (Approved=false) invalidates PromptToken and never starts Pairing", () =>
            {
                using (var db = new G3TempDb())
                {
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), hostStore))
                    {
                        stack.Start();
                        using (var c = P41ConnectCandidateAsync(stack.PipeName, NewLowerGuid(), NewLowerGuid(), addInStore).GetAwaiter().GetResult())
                        {
                            c.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            string token = stack.Registry.GetCandidatesSnapshot().Single().PromptToken;
                            PairingPromptDecision dec = stack.Registry.EvaluateDecision(token, false);
                            Check(dec.Kind == PairingPromptDecisionKind.CancelledByUser, "Approved=false yields CancelledByUser decision");
                            Check(!stack.Registry.IsPromptTokenOutstanding(token), "PromptToken burned after user cancellation");
                            Check(stack.Consent.PendingTicketCount == 0, "No consent ticket registered on cancellation");
                            PairingPromptDecision again = stack.Registry.EvaluateDecision(token, true);
                            Check(again.Kind == PairingPromptDecisionKind.Rejected && again.ErrorCode == "PromptTokenInvalid", "Reusing cancelled token rejected");
                            Check(hostStore.SaveCount == 0 && addInStore.SaveCount == 0, "No secrets written after user cancellation");
                        }
                    }
                }
            });

            RunTest("P4.1-32.08 Discovery malformed input and pipe-name validation Fail-Closed; listener survives bad client and stale timeout", () =>
            {
                AssertThrowsInvalidCandidatePipe(PilProtocol.HostBridgePipeName);
                AssertThrowsInvalidCandidatePipe(PilProtocol.SwAddInPipeName);
                AssertThrowsInvalidCandidatePipe(IpcDefaults.PipeName);
                AssertThrowsInvalidCandidatePipe("ArbitraryCustomPipeWithoutPrefix");
                Check(PairingCandidatePipeNames.ResolveDefaultPipeName(PilProtocol.HostBridgePipeName) == PairingCandidatePipeNames.ProductionPipeName, "Default production candidate pipe is fixed name");
                Check(PairingCandidatePipeNames.ResolveDefaultPipeName("SolidPilot.Test.Bridge.X").StartsWith(PairingCandidatePipeNames.TestPrefix, StringComparison.Ordinal), "Test bridge pipe maps to isolated test candidate prefix");

                using (var db = new G3TempDb())
                using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32()))
                {
                    stack.Start();
                    using (NamedPipeClientStream bad = P41RawConnectAsync(stack.PipeName).GetAwaiter().GetResult())
                    {
                        IpcFraming.WriteFrameAsync(bad, Encoding.UTF8.GetBytes("{\"Version\":99,\"Kind\":\"Bogus\"}"), CancellationToken.None).GetAwaiter().GetResult();
                        try { PairingCandidateEnvelope f = PairingCandidateCodec.ReadAsync(bad, CancellationToken.None).GetAwaiter().GetResult(); Check(f == null, "Malformed initial frame gets EOF"); }
                        catch { Check(true, "Malformed initial frame pipe closed"); }
                    }

                    using (NamedPipeClientStream badGuid = P41RawConnectAsync(stack.PipeName).GetAwaiter().GetResult())
                    {
                        string rawJson = "{\"Version\":1,\"Kind\":\"" + PairingCandidateMessageKinds.CandidateHello + "\",\"AdapterId\":\"not-guid\",\"AdapterInstanceId\":\"" + NewLowerGuid() + "\"}";
                        IpcFraming.WriteFrameAsync(badGuid, Encoding.UTF8.GetBytes(rawJson), CancellationToken.None).GetAwaiter().GetResult();
                        try { PairingCandidateEnvelope f = PairingCandidateCodec.ReadAsync(badGuid, CancellationToken.None).GetAwaiter().GetResult(); Check(f == null, "Non-GUID CandidateHello gets EOF"); }
                        catch { Check(true, "Non-GUID CandidateHello closed"); }
                    }

                    var hbOpts = P41FastOptions();
                    hbOpts.HeartbeatTimeout = TimeSpan.FromMilliseconds(700);
                    using (var dbHb = new G3TempDb())
                    using (var stackHb = new P41Stack(NewTempSqliteRepo(dbHb), new FakeSecretStore32(), hbOpts))
                    {
                        stackHb.Start();
                        using (NamedPipeClientStream silent = P41RawConnectAsync(stackHb.PipeName).GetAwaiter().GetResult())
                        {
                            PairingCandidateCodec.WriteAsync(silent, new PairingCandidateEnvelope
                            {
                                Version = 1, Kind = PairingCandidateMessageKinds.CandidateHello, AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid()
                            }, CancellationToken.None).GetAwaiter().GetResult();
                            Check(P41WaitForAsync(() => stackHb.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "Silent client initially registered");
                            Check(P41WaitForAsync(() => stackHb.Registry.ActiveCandidateCount == 0, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(),
                                "Candidate removed by heartbeat timeout when client goes silent without disconnect");
                        }
                    }

                    using (var good = P41ConnectCandidateAsync(stack.PipeName, NewLowerGuid(), NewLowerGuid(), new FakeSecretStore32()).GetAwaiter().GetResult())
                    {
                        good.HelloSent.Task.GetAwaiter().GetResult();
                        Check(P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(), "Listener still serves valid candidates after malformed inputs");
                    }
                }
            });

            RunTest("P4.1-32.09 Host identity re-check immediately before provisioning rejects ID mismatch and pre-secret identity change", () =>
            {
                // Subcase A: ClientHello on held candidate pipe carries different AdapterInstanceId -> AdapterInstanceMismatch before grant/secret.
                using (var db = new G3TempDb())
                {
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), hostStore))
                    {
                        stack.Start();
                        string aid = NewLowerGuid(), iid = NewLowerGuid();
                        string wrongIid = NewLowerGuid();
                        using (var client = P41ConnectCandidateAsync(stack.PipeName, aid, iid, addInStore, false, 100,
                            async (pipe, h) =>
                            {
                                PairingCandidateEnvelope app = await PairingCandidateCodec.ReadAsync(pipe, h.Cts.Token).ConfigureAwait(false);
                                h.Approved.TrySetResult(app);
                                Volatile.Write(ref h.StopHbFlag, 1);
                                await Task.Delay(200).ConfigureAwait(false); // allow any trailing heartbeats to drain
                                await PilProvisioningCodec.WriteAsync(pipe, new PilProvisioningEnvelope
                                {
                                    Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello,
                                    SessionId = NewLowerGuid(), AdapterId = aid, AdapterInstanceId = wrongIid
                                }, CancellationToken.None).ConfigureAwait(false);
                                // Read until server closes (Abort or EOF):
                                try
                                {
                                    PilProvisioningEnvelope reply = await PilProvisioningCodec.ReadAsync(pipe, h.Cts.Token).ConfigureAwait(false);
                                    if (reply != null && reply.MessageKind == PilProvisioningMessageKinds.Abort)
                                        h.Closed.TrySetResult("Abort:" + reply.Status);
                                }
                                catch { }
                            }).GetAwaiter().GetResult())
                        {
                            client.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            PairingCandidateInfo info = stack.Registry.GetCandidatesSnapshot().Single();
                            PairingPromptDecision d = stack.Registry.EvaluateDecision(info.PromptToken, true);
                            Task<PairingOperationResult> srvTask = Task.Run(() => stack.Registry.RunPairingSessionAsync(d.SessionTicketId, CancellationToken.None));
                            PairingOperationResult r = srvTask.GetAwaiter().GetResult();
                            Check(!r.Success && r.ErrorCode == "AdapterInstanceMismatch", "Mismatched ClientHello AdapterInstanceId rejected with AdapterInstanceMismatch (got " + r.ErrorCode + ")");
                            Check(hostStore.SaveCount == 0 && addInStore.SaveCount == 0, "No secrets written on ClientHello ID mismatch");
                        }
                    }
                }

                // Subcase B: preSecretIdentityRecheckAsync fails after grant redemption but BEFORE Host secret save -> cleanup & Abort, DB never Active.
                using (var db = new G3TempDb())
                {
                    var repo = NewTempSqliteRepo(db);
                    var hostStore = new FakeSecretStore32();
                    var consent = new UIConfirmedPairingConsent();
                    consent.SetCandidateGenerationValidator((k, g) => true);
                    string aid = NewLowerGuid(), iid = NewLowerGuid();
                    consent.RegisterConfirmedPrompt("k3", 3, aid, iid, DateTimeOffset.UtcNow.AddMinutes(1));
                    using (var coordinator = new PilProvisioningCoordinator(repo, hostStore, consent, null))
                    {
                        string pipeName = P41CandidatePipe();
                        using (var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                        using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                        using (var cts = new CancellationTokenSource(8000))
                        {
                            Task waitConn = server.WaitForConnectionAsync(cts.Token);
                            client.ConnectAsync(cts.Token).GetAwaiter().GetResult();
                            waitConn.GetAwaiter().GetResult();
                            int pid = System.Diagnostics.Process.GetCurrentProcess().Id;

                            Task<ProvisioningClientResult> fakeClient = Task.Run(() => ProvisioningClientCore.RunOverStreamAsync(
                                client, aid, iid, NewLowerGuid(),
                                (id, s, ct) => Task.FromResult(false), // not used to activate session
                                (id, ct) => Task.FromResult(true),
                                s => Task.CompletedTask,
                                CancellationToken.None));

                            PairingOperationResult r = coordinator.BeginPairingOnConnectedStreamAsync(
                                aid, iid, server, pid,
                                new PilProvisioningServerOptions { ExpectedClientProcessName = CurrentProcessFileName(), ExchangeTimeout = TimeSpan.FromSeconds(6) },
                                ct => Task.FromResult(false), // identity changed right before provisioning secret write!
                                cts.Token).GetAwaiter().GetResult();
                            ProvisioningClientResult cr = fakeClient.GetAwaiter().GetResult();

                            Check(!r.Success && r.ErrorCode == "CandidateIdentityChanged", "Pre-secret identity recheck failure aborts with CandidateIdentityChanged (got " + r.ErrorCode + ")");
                            Check(!cr.Success, "Client core did NOT succeed/activate secret when server aborted pre-secret");
                            Check(hostStore.Count == 0, "Host store holds zero secret copies after Fail-Closed cleanup");
                            PilAdapterRecord row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                            Check(row == null || row.Status != PilAdapterStatuses.Active, "PilAdapters row is never left Active on identity change");
                        }
                    }
                }
            });
        }

        private static void AssertThrowsInvalidCandidatePipe(string pipeName)
        {
            try
            {
                PairingCandidatePipeNames.ValidatePipeName(pipeName);
                Check(false, "Expected ArgumentException for invalid candidate pipe: " + pipeName);
            }
            catch (ArgumentException)
            {
                Check(true, "Rejected candidate pipe name: " + pipeName);
            }
        }

        // =========================================================================
        // GROUP 33 — Full UI IPC integration, presenter, secret hygiene, XAML
        // =========================================================================

        private static void TestP41EndToEndUiIpcAndPresenterGroup()
        {
            RunTest("P4.1-33.01 Full UI IPC scenario: candidates -> explicit confirm -> coordinator -> Active + result in UI presenter (no secrets in UI)", () =>
            {
                using (var db = new G3TempDb())
                {
                    IAdapterRegistryRepository repo = NewTempSqliteRepo(db);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    using (var stack = new P41Stack(repo, hostStore))
                    {
                        stack.Start();
                        var pairingService = new PairingUiIpcService(stack.Registry);
                        using (var ipcHost = P41IpcHostHandle.StartAsync(pairingService).GetAwaiter().GetResult())
                        using (var uiClient = P41UiPipeClient.ConnectAsync(ipcHost.PipeName).GetAwaiter().GetResult())
                        {
                            long logOffsetBefore = P41DiagnosticsLength();
                            string aid = NewLowerGuid(), iid = NewLowerGuid();
                            using (var candidate = P41ConnectCandidateAsync(stack.PipeName, aid, iid, addInStore).GetAwaiter().GetResult())
                            {
                                candidate.HelloSent.Task.GetAwaiter().GetResult();
                                P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

                                var presenter = new PairingUiPresenter();
                                string refreshId = Guid.NewGuid().ToString("N");
                                presenter.BeginRefreshCandidates(refreshId);
                                uiClient.SendAsync(IpcMessageTypes.PairingCandidatesRequest, refreshId, new EmptyPayload()).GetAwaiter().GetResult();
                                IpcEnvelope respEnv = uiClient.WaitForAsync(IpcMessageTypes.PairingCandidatesResponse, refreshId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                                var resp = IpcMessageCodec.GetPayload<PairingCandidatesResponsePayload>(respEnv);
                                Check(presenter.ApplyCandidatesResponse(refreshId, resp), "Presenter applied candidates response");
                                Check(presenter.Phase == PairingUiPhases.CandidatesShown && presenter.CandidateCount == 1, "Presenter shows exact live candidate");
                                Check(!presenter.CanConfirm, "Presenter does NOT enable confirm before user selects a specific candidate");
                                Check(presenter.SelectCandidate(iid, resp.Candidates[0].ConnectionGeneration) && presenter.CanConfirm, "User selected specific candidate -> CanConfirm true");
                                Check(!presenter.StatusText.Contains(resp.Candidates[0].PromptToken), "Presenter display text never includes PromptToken");

                                // Explicit user confirmation (the ONLY path):
                                string decisionId;
                                PairingDecisionRequestPayload decisionPayload;
                                Check(presenter.TryCreateDecisionPayload(true, out decisionId, out decisionPayload), "User confirm produced decision payload");
                                uiClient.SendAsync(IpcMessageTypes.PairingDecisionRequest, decisionId, decisionPayload).GetAwaiter().GetResult();

                                IpcEnvelope startedEnv = uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, decisionId, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                                var started = IpcMessageCodec.GetPayload<PairingStatusPayload>(startedEnv);
                                Check(started.Outcome == PairingUiOutcomes.Started, "First PairingStatus is Started");
                                Check(presenter.ApplyPairingStatus(decisionId, started) && presenter.Phase == PairingUiPhases.PairingInProgress, "Presenter transitions to PairingInProgress");

                                IpcEnvelope doneEnv = uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, decisionId, TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                                var done = IpcMessageCodec.GetPayload<PairingStatusPayload>(doneEnv);
                                Check(done.Outcome == PairingUiOutcomes.Succeeded && done.Success, "Final PairingStatus is Succeeded (error=" + done.ErrorCode + ", msg=" + done.Message + ")");
                                Check(presenter.ApplyPairingStatus(decisionId, done) && presenter.Phase == PairingUiPhases.Succeeded, "UI presenter displays final Succeeded result to user");

                                ProvisioningClientResult clientRes = candidate.Provisioned.Task.GetAwaiter().GetResult();
                                Check(clientRes.Success, "AddIn client ProvisioningClientCore succeeded");

                                byte[] hostSecret = hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                                byte[] addInSecret = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                                Check(hostSecret != null && hostSecret.Length == 32 && addInSecret != null && PilCryptoPrimitives.FixedTimeEquals(hostSecret, addInSecret),
                                    "Both separate stores hold identical 32-byte AdapterSecret");
                                Check(candidate.LastActivatedSecret32 != null && PilCryptoPrimitives.FixedTimeEquals(hostSecret, candidate.LastActivatedSecret32),
                                    "Secret activated in AddIn client ONLY after Complete(Paired)");

                                PilAdapterRecord row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                                Check(row != null && row.Status == PilAdapterStatuses.Active, "PilAdapters persisted Active row after both stores verified");

                                // Secret and Grant hygiene on ALL UI IPC payloads (both directions) and Host diagnostics log:
                                string hostSecretB64 = PilCryptoPrimitives.EncodeBase64Url(hostSecret);
                                string addInSecretB64 = PilCryptoPrimitives.EncodeBase64Url(addInSecret);
                                bool leakedSecret = false, leakedGrantField = false;
                                foreach (string json in uiClient.ObservedPayloadJson)
                                {
                                    if (json.Contains(hostSecretB64) || json.Contains(addInSecretB64)) leakedSecret = true;
                                    if (json.Contains("\"GrantToken\"") || json.Contains("\"PairingGrant\"") || json.Contains("\"AdapterSecret\"") || json.Contains("\"SecretB64Url\"")) leakedGrantField = true;
                                }
                                Check(!leakedSecret, "No AdapterSecret bytes (Base64URL) ever appeared in UI IPC payloads");
                                Check(!leakedGrantField, "No PairingGrant/secret fields ever appeared in UI IPC payloads");

                                string promptToken = resp.Candidates[0].PromptToken;
                                string newLogs = P41ReadNewDiagnosticsLines(logOffsetBefore);
                                Check(!newLogs.Contains(promptToken), "PromptToken never written to DiagnosticLogger file during Pairing");
                                Check(!newLogs.Contains(hostSecretB64), "AdapterSecret never written to DiagnosticLogger file");
                            }
                        }
                    }
                }
            });

            RunTest("P4.1-33.02 PairingUiPresenter pure state machine rules (no auto-confirm, double-click guard, stale IDs, Fail-Closed)", () =>
            {
                var p = new PairingUiPresenter();
                Check(p.Phase == PairingUiPhases.Idle && !p.CanConfirm, "Initial presenter is Idle and cannot confirm");

                p.BeginRefreshCandidates("req-1");
                Check(p.Phase == PairingUiPhases.LoadingCandidates, "Refresh transitions to LoadingCandidates");
                var candidateDto = new PairingCandidateInfo
                {
                    AdapterId = NewLowerGuid(), AdapterInstanceId = NewLowerGuid(), ClientProcessId = 4321,
                    ImageName = "SLDWORKS.exe", DiscoveredUtc = DateTime.UtcNow.ToString("O"),
                    ConnectionGeneration = 7, PromptToken = PilCryptoPrimitives.GenerateBase64UrlRandom32(),
                    PromptExpiresUtc = DateTime.UtcNow.AddSeconds(30).ToString("O")
                };
                var resp = new PairingCandidatesResponsePayload { Candidates = new List<PairingCandidateInfo> { candidateDto }, ServerTimeUtc = DateTime.UtcNow.ToString("O") };
                Check(!p.ApplyCandidatesResponse("stale-req", resp), "Stale refresh response with wrong RequestId ignored");
                Check(p.ApplyCandidatesResponse("req-1", resp), "Matching refresh response accepted");
                Check(p.Phase == PairingUiPhases.CandidatesShown && !p.CanConfirm, "Candidate shown without auto-selection and without CanConfirm");

                string reqId, dummyId;
                PairingDecisionRequestPayload payload;
                Check(!p.TryCreateDecisionPayload(true, out dummyId, out payload), "Cannot confirm before selecting concrete candidate");
                Check(!p.SelectCandidate(candidateDto.AdapterInstanceId, 999), "Selecting wrong generation rejected");
                Check(p.SelectCandidate(candidateDto.AdapterInstanceId, 7) && p.CanConfirm, "Selecting exact generation enables confirm");
                Check(!p.StatusText.Contains(candidateDto.PromptToken), "PromptToken never in StatusText");

                Check(p.TryCreateDecisionPayload(true, out reqId, out payload) && payload.Approved, "Explicit user confirm builds Approved=true payload");
                Check(payload.PromptToken == candidateDto.PromptToken, "Decision payload carries exact candidate token to Host only");
                Check(p.Phase == PairingUiPhases.ConfirmingDecision, "Presenter enters ConfirmingDecision");
                Check(!p.TryCreateDecisionPayload(true, out dummyId, out payload), "Double-click confirm is ignored (single-shot state)");
                Check(!p.ApplyPairingStatus("some-other-request", new PairingStatusPayload { Outcome = PairingUiOutcomes.Succeeded, Success = true }), "Unrelated PairingStatus RequestId ignored");
                Check(p.ApplyPairingStatus(reqId, new PairingStatusPayload { Outcome = PairingUiOutcomes.Started, Success = true }), "Started accepted for active request");
                Check(p.Phase == PairingUiPhases.PairingInProgress && p.CanCancelInFlight, "Presenter in PairingInProgress with cancel available");
                Check(p.ApplyPairingStatus(reqId, new PairingStatusPayload { Outcome = PairingUiOutcomes.Succeeded, Success = true, AdapterId = candidateDto.AdapterId }), "Succeeded accepted");
                Check(p.Phase == PairingUiPhases.Succeeded && !p.CanConfirm, "Terminal Succeeded phase displayed and confirm disabled");

                // Failure path with concrete ErrorCode
                var pf = new PairingUiPresenter();
                pf.BeginRefreshCandidates("r2");
                pf.ApplyCandidatesResponse("r2", resp);
                pf.SelectCandidate(candidateDto.AdapterInstanceId, 7);
                string rf;
                PairingDecisionRequestPayload pfpl;
                pf.TryCreateDecisionPayload(true, out rf, out pfpl);
                pf.ApplyPairingStatus(rf, new PairingStatusPayload { Outcome = PairingUiOutcomes.Failed, Success = false, ErrorCode = "StorageUnavailable", Message = "store failed" });
                Check(pf.Phase == PairingUiPhases.Failed && pf.ErrorCode == "StorageUnavailable" && pf.StatusText.Contains("StorageUnavailable"),
                    "Failure displayed in presenter with ErrorCode and Fail-Closed");

                // Cancel prompt path
                var pc = new PairingUiPresenter();
                pc.BeginRefreshCandidates("r3");
                pc.ApplyCandidatesResponse("r3", resp);
                pc.SelectCandidate(candidateDto.AdapterInstanceId, 7);
                string rc;
                PairingDecisionRequestPayload pcpl;
                Check(pc.TryCreateDecisionPayload(false, out rc, out pcpl) && !pcpl.Approved, "User cancel builds Approved=false payload");
                pc.ApplyPairingStatus(rc, new PairingStatusPayload { Outcome = PairingUiOutcomes.Cancelled, Success = false, ErrorCode = "PairingConsentDenied" });
                Check(pc.Phase == PairingUiPhases.Cancelled && !pc.CanConfirm, "Cancelled terminal state shown");

                // Transport failure mid-pairing -> Fail-Closed
                var pt = new PairingUiPresenter();
                pt.BeginRefreshCandidates("r4");
                pt.ApplyCandidatesResponse("r4", resp);
                pt.SelectCandidate(candidateDto.AdapterInstanceId, 7);
                string rt;
                PairingDecisionRequestPayload ptpl;
                pt.TryCreateDecisionPayload(true, out rt, out ptpl);
                pt.ApplyPairingStatus(rt, new PairingStatusPayload { Outcome = PairingUiOutcomes.Started, Success = true });
                pt.ApplyTransportFailure("pipe closed");
                Check(pt.Phase == PairingUiPhases.Failed && pt.ErrorCode == "PairingTransportClosed" && !pt.CanConfirm, "Transport loss mid-pairing Fail-Closed");
            });

            RunTest("P4.1-33.03 Re-pairing with rotated secret requires new PromptToken and new explicit confirmation", () =>
            {
                using (var db = new G3TempDb())
                {
                    IAdapterRegistryRepository repo = NewTempSqliteRepo(db);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    using (var stack = new P41Stack(repo, hostStore))
                    {
                        stack.Start();
                        string aid = NewLowerGuid();
                        byte[] firstSecret;

                        // Round 1:
                        using (var c1 = P41ConnectCandidateAsync(stack.PipeName, aid, NewLowerGuid(), addInStore).GetAwaiter().GetResult())
                        {
                            c1.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            PairingCandidateInfo info1 = stack.Registry.GetCandidatesSnapshot().Single();
                            PairingPromptDecision d1 = stack.Registry.EvaluateDecision(info1.PromptToken, true);
                            PairingOperationResult r1 = stack.Registry.RunPairingSessionAsync(d1.SessionTicketId, CancellationToken.None).GetAwaiter().GetResult();
                            Check(r1.Success, "Round 1 Pairing succeeded");
                            firstSecret = hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                            string oldToken1 = info1.PromptToken;
                            // Old token replay fails:
                            Check(stack.Registry.EvaluateDecision(oldToken1, true).Kind == PairingPromptDecisionKind.Rejected, "Round 1 token cannot be reused for re-pairing");
                        }

                        // New AddIn instance connection (new InstanceId, new generation) on same AdapterId -> re-pairing:
                        string iid2 = NewLowerGuid();
                        using (var c2 = P41ConnectCandidateAsync(stack.PipeName, aid, iid2, addInStore).GetAwaiter().GetResult())
                        {
                            c2.HelloSent.Task.GetAwaiter().GetResult();
                            P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                            PairingCandidateInfo info2 = stack.Registry.GetCandidatesSnapshot().Single();
                            Check(info2.AdapterInstanceId == iid2, "New candidate connection shows new AdapterInstanceId before confirmation");

                            // Without new confirmation, consent provider denies (no ticket):
                            Check(!stack.Consent.ConfirmPairingAsync(aid, iid2, CancellationToken.None).GetAwaiter().GetResult(),
                                "Re-pairing denied without new explicit user confirmation");

                            PairingPromptDecision d2 = stack.Registry.EvaluateDecision(info2.PromptToken, true);
                            PairingOperationResult r2 = stack.Registry.RunPairingSessionAsync(d2.SessionTicketId, CancellationToken.None).GetAwaiter().GetResult();
                            Check(r2.Success, "Round 2 re-pairing succeeded after new confirmation");
                            byte[] secondSecret = hostStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                            Check(secondSecret != null && !PilCryptoPrimitives.FixedTimeEquals(firstSecret, secondSecret), "Re-pairing rotated to a fresh 32-byte AdapterSecret");
                            byte[] addInSecond = addInStore.GetSecretAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                            Check(PilCryptoPrimitives.FixedTimeEquals(secondSecret, addInSecond), "AddIn store updated to same rotated secret");
                            PilAdapterRecord row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                            Check(row != null && row.Status == PilAdapterStatuses.Active, "PilAdapters remains single Active row after re-pairing");
                        }
                    }
                }
            });

            RunTest("P4.1-33.04 In-flight Pairing cancel via existing CancelRequest + UI IPC Ping stays responsive during provisioning", () =>
            {
                using (var db = new G3TempDb())
                {
                    IAdapterRegistryRepository repo = NewTempSqliteRepo(db);
                    var hostStore = new FakeSecretStore32();
                    var addInStore = new FakeSecretStore32();
                    var opts = P41FastOptions();
                    opts.ExchangeTimeout = TimeSpan.FromSeconds(20); // long enough that cancel (not timeout) is the cause
                    using (var stack = new P41Stack(repo, hostStore, opts))
                    {
                        stack.Start();
                        var pairingService = new PairingUiIpcService(stack.Registry);
                        using (var ipcHost = P41IpcHostHandle.StartAsync(pairingService).GetAwaiter().GetResult())
                        using (var uiClient = P41UiPipeClient.ConnectAsync(ipcHost.PipeName).GetAwaiter().GetResult())
                        {
                            string aid = NewLowerGuid(), iid = NewLowerGuid();
                            var clientGrantReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                            using (var candidate = P41ConnectCandidateAsync(stack.PipeName, aid, iid, addInStore, false, 100,
                                async (pipe, h) =>
                                {
                                    // Read CandidateApproved, stop heartbeats, send ClientHello, read ServerChallenge, then STALL (never send ClientGrant).
                                    PairingCandidateEnvelope app = await PairingCandidateCodec.ReadAsync(pipe, h.Cts.Token).ConfigureAwait(false);
                                    h.Approved.TrySetResult(app);
                                    Volatile.Write(ref h.StopHbFlag, 1);
                                    await Task.Delay(250).ConfigureAwait(false);
                                    string sid = NewLowerGuid();
                                    await PilProvisioningCodec.WriteAsync(pipe, new PilProvisioningEnvelope
                                    {
                                        Version = 1, MessageKind = PilProvisioningMessageKinds.ClientHello,
                                        SessionId = sid, AdapterId = aid, AdapterInstanceId = iid
                                    }, CancellationToken.None).ConfigureAwait(false);
                                    PilProvisioningEnvelope ch = await PilProvisioningCodec.ReadAsync(pipe, h.Cts.Token).ConfigureAwait(false);
                                    if (ch != null && ch.MessageKind == PilProvisioningMessageKinds.ServerChallenge)
                                        clientGrantReceived.TrySetResult(ch.GrantToken);
                                    // Stall until cancelled/closed:
                                    try { await Task.Delay(TimeSpan.FromSeconds(30), h.Cts.Token).ConfigureAwait(false); } catch { }
                                }).GetAwaiter().GetResult())
                            {
                                candidate.HelloSent.Task.GetAwaiter().GetResult();
                                P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

                                // Discover via UI IPC:
                                string refreshId = Guid.NewGuid().ToString("N");
                                uiClient.SendAsync(IpcMessageTypes.PairingCandidatesRequest, refreshId, new EmptyPayload()).GetAwaiter().GetResult();
                                var listResp = IpcMessageCodec.GetPayload<PairingCandidatesResponsePayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PairingCandidatesResponse, refreshId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                                string promptToken = listResp.Candidates.Single().PromptToken;

                                string decisionId = Guid.NewGuid().ToString("N");
                                uiClient.SendAsync(IpcMessageTypes.PairingDecisionRequest, decisionId,
                                    new PairingDecisionRequestPayload { PromptToken = promptToken, Approved = true }).GetAwaiter().GetResult();
                                var started = IpcMessageCodec.GetPayload<PairingStatusPayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, decisionId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                                Check(started.Outcome == PairingUiOutcomes.Started, "Pairing Started received before stall");

                                // Wait until Host issued ServerChallenge (grant created, waiting on ClientGrant):
                                string grantToken = clientGrantReceived.Task.GetAwaiter().GetResult();

                                // Ping on the SAME UI pipe while Pairing is waiting -> must respond promptly (no head-of-line blocking):
                                string pingId = Guid.NewGuid().ToString("N");
                                uiClient.SendAsync(IpcMessageTypes.PingRequest, pingId, new PingRequestPayload { Message = "ping-during-pairing", ClientTimestampUtc = DateTime.UtcNow.ToString("O") }).GetAwaiter().GetResult();
                                var pong = IpcMessageCodec.GetPayload<PingResponsePayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PingResponse, pingId, TimeSpan.FromSeconds(3)).GetAwaiter().GetResult());
                                Check(pong.Echo == "ping-during-pairing", "PingRequest processed while Pairing in progress (non-blocking UI IPC)");

                                // Cancel via EXISTING CancelRequest (same as UI CancelPairingAsync):
                                uiClient.SendAsync(IpcMessageTypes.CancelRequest, Guid.NewGuid().ToString("N"),
                                    new CancelRequestPayload { TargetRequestId = decisionId, Reason = "User cancelled Pairing" }).GetAwaiter().GetResult();

                                var cancelled = IpcMessageCodec.GetPayload<PairingStatusPayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, decisionId, TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());
                                Check(cancelled.Outcome == PairingUiOutcomes.Cancelled, "In-flight Pairing cancelled by CancelRequest -> PairingStatus(Cancelled) (got " + cancelled.Outcome + ")");
                                Check(hostStore.Count == 0 && addInStore.Count == 0, "Zero secrets saved on cancelled-before-secret Pairing");
                                PilAdapterRecord row = repo.GetAdapterAsync(aid, CancellationToken.None).GetAwaiter().GetResult();
                                Check(row == null || row.Status != PilAdapterStatuses.Active, "No Active trust row after cancelled Pairing");
                                Check(!string.IsNullOrEmpty(grantToken), "Observed grant token locally in test server exchange (never sent to UI)");
                                bool grantInUi = uiClient.ObservedPayloadJson.Any(j => j.Contains(grantToken) || j.Contains("\"GrantToken\""));
                                Check(!grantInUi, "PairingGrant never crossed UI IPC during cancelled Pairing");
                            }
                        }
                    }
                }
            });

            RunTest("P4.1-33.05 Fail-Closed UI IPC paths: unknown token, expired token, missing Pairing service on IpcServer", () =>
            {
                using (var db = new G3TempDb())
                {
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    var opts = P41FastOptions();
                    opts.PromptTokenTtl = TimeSpan.FromSeconds(3);
                    using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32(), opts, null, false, () => now))
                    {
                        stack.Start();
                        using (var ipcHost = P41IpcHostHandle.StartAsync(new PairingUiIpcService(stack.Registry)).GetAwaiter().GetResult())
                        using (var uiClient = P41UiPipeClient.ConnectAsync(ipcHost.PipeName).GetAwaiter().GetResult())
                        {
                            // Unknown token:
                            string r1 = Guid.NewGuid().ToString("N");
                            uiClient.SendAsync(IpcMessageTypes.PairingDecisionRequest, r1,
                                new PairingDecisionRequestPayload { PromptToken = PilCryptoPrimitives.GenerateBase64UrlRandom32(), Approved = true }).GetAwaiter().GetResult();
                            var s1 = IpcMessageCodec.GetPayload<PairingStatusPayload>(
                                uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, r1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                            Check(s1.Outcome == PairingUiOutcomes.Failed && s1.ErrorCode == "PromptTokenInvalid", "Unknown token rejected over UI IPC with PromptTokenInvalid");

                            // Expired token:
                            using (var cand = P41ConnectCandidateAsync(stack.PipeName, NewLowerGuid(), NewLowerGuid(), new FakeSecretStore32()).GetAwaiter().GetResult())
                            {
                                cand.HelloSent.Task.GetAwaiter().GetResult();
                                P41WaitForAsync(() => stack.Registry.ActiveCandidateCount == 1, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                                string refreshId = Guid.NewGuid().ToString("N");
                                uiClient.SendAsync(IpcMessageTypes.PairingCandidatesRequest, refreshId, new EmptyPayload()).GetAwaiter().GetResult();
                                var list = IpcMessageCodec.GetPayload<PairingCandidatesResponsePayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PairingCandidatesResponse, refreshId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                                now = now.AddSeconds(5);
                                string r2 = Guid.NewGuid().ToString("N");
                                uiClient.SendAsync(IpcMessageTypes.PairingDecisionRequest, r2,
                                    new PairingDecisionRequestPayload { PromptToken = list.Candidates.Single().PromptToken, Approved = true }).GetAwaiter().GetResult();
                                var s2 = IpcMessageCodec.GetPayload<PairingStatusPayload>(
                                    uiClient.WaitForAsync(IpcMessageTypes.PairingStatus, r2, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                                Check(s2.Outcome == PairingUiOutcomes.Failed && s2.ErrorCode == "PromptTokenExpired", "Expired token rejected over UI IPC with PromptTokenExpired");
                            }

                            // Existing UI Ping still works right after failures:
                            string rp = Guid.NewGuid().ToString("N");
                            uiClient.SendAsync(IpcMessageTypes.PingRequest, rp, new PingRequestPayload { Message = "after-pairing-errors", ClientTimestampUtc = "" }).GetAwaiter().GetResult();
                            var pong = IpcMessageCodec.GetPayload<PingResponsePayload>(
                                uiClient.WaitForAsync(IpcMessageTypes.PingResponse, rp, TimeSpan.FromSeconds(3)).GetAwaiter().GetResult());
                            Check(pong.Echo == "after-pairing-errors", "UI IPC session remains healthy after Fail-Closed Pairing rejections");
                        }
                    }

                    // IpcServer WITHOUT PairingUiService configured (late-binding default null) -> PairingCandidatesRequest gets PairingUnavailable Fail-Closed, Ping works.
                    using (var ipcHostPlain = P41IpcHostHandle.StartAsync(null).GetAwaiter().GetResult())
                    using (var uiClient2 = P41UiPipeClient.ConnectAsync(ipcHostPlain.PipeName).GetAwaiter().GetResult())
                    {
                        string rq = Guid.NewGuid().ToString("N");
                        uiClient2.SendAsync(IpcMessageTypes.PairingCandidatesRequest, rq, new EmptyPayload()).GetAwaiter().GetResult();
                        var st = IpcMessageCodec.GetPayload<PairingStatusPayload>(
                            uiClient2.WaitForAsync(IpcMessageTypes.PairingStatus, rq, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                        Check(st.Outcome == PairingUiOutcomes.Failed && st.ErrorCode == "PairingUnavailable", "Missing pairing service on IpcServer returns PairingUnavailable (no silent hang)");
                    }
                }
            });

            RunTest("P4.1-33.06 No regression of existing UI IPC messages, IsKnown/direction separation and CancelRequest for unknown op", () =>
            {
                Check(IpcMessageTypes.IsKnown(IpcMessageTypes.PairingCandidatesRequest)
                    && IpcMessageTypes.IsKnown(IpcMessageTypes.PairingDecisionRequest)
                    && IpcMessageTypes.IsKnown(IpcMessageTypes.PairingCandidatesResponse)
                    && IpcMessageTypes.IsKnown(IpcMessageTypes.PairingStatus), "All 4 new Pairing UI IPC types are known in IpcMessageTypes");
                Check(!PilMessageTypes.IsKnown(IpcMessageTypes.PairingCandidatesRequest)
                    && !PilMessageTypes.IsKnown(IpcMessageTypes.PairingDecisionRequest)
                    && !PilMessageTypes.IsKnown(IpcMessageTypes.PairingCandidatesResponse)
                    && !PilMessageTypes.IsKnown(IpcMessageTypes.PairingStatus), "None of the new UI Pairing message types are PIL session message types");
                AssertThrowsCode(IpcErrorCodes.UnknownMessageType, () =>
                    PilMessageCodec.Create(IpcMessageTypes.PairingDecisionRequest, Guid.NewGuid().ToString("N"), new PairingDecisionRequestPayload { PromptToken = "x", Approved = true }),
                    "PIL codec rejects UI Pairing message type");

                // Unknown arbitrary string still rejected by IsKnown and IpcMessageCodec.ValidateEnvelope:
                Check(!IpcMessageTypes.IsKnown("PairingWhateverUnknown"), "Unknown string not accepted by IsKnown");

                using (var db = new G3TempDb())
                using (var stack = new P41Stack(NewTempSqliteRepo(db), new FakeSecretStore32()))
                {
                    stack.Start();
                    using (var ipcHost = P41IpcHostHandle.StartAsync(new PairingUiIpcService(stack.Registry)).GetAwaiter().GetResult())
                    using (var uiClient = P41UiPipeClient.ConnectAsync(ipcHost.PipeName).GetAwaiter().GetResult())
                    {
                        // Ping
                        string pingId = Guid.NewGuid().ToString("N");
                        uiClient.SendAsync(IpcMessageTypes.PingRequest, pingId, new PingRequestPayload { Message = "ui-regression", ClientTimestampUtc = "" }).GetAwaiter().GetResult();
                        Check(IpcMessageCodec.GetPayload<PingResponsePayload>(
                            uiClient.WaitForAsync(IpcMessageTypes.PingResponse, pingId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()).Echo == "ui-regression", "Ping round-trip unchanged");

                        // StartOperationRequest -> OperationStarted -> OperationCompleted
                        string opId = Guid.NewGuid().ToString("N");
                        uiClient.SendAsync(IpcMessageTypes.StartOperationRequest, opId, new StartOperationRequestPayload { TotalSteps = 3, StepDelayMilliseconds = 20 }).GetAwaiter().GetResult();
                        uiClient.WaitForAsync(IpcMessageTypes.OperationStarted, opId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                        var opDone = IpcMessageCodec.GetPayload<OperationCompletedPayload>(
                            uiClient.WaitForAsync(IpcMessageTypes.OperationCompleted, opId, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
                        Check(opDone.Outcome == OperationOutcomes.Succeeded && opDone.CompletedSteps == 3, "Long operation completed via existing UI IPC unchanged");

                        // CancelRequest for unknown target still returns OperationFailed OperationNotFound (not swallowed by Pairing service)
                        string cancelUnknownId = Guid.NewGuid().ToString("N");
                        string missingTarget = Guid.NewGuid().ToString("N");
                        uiClient.SendAsync(IpcMessageTypes.CancelRequest, cancelUnknownId, new CancelRequestPayload { TargetRequestId = missingTarget, Reason = "test" }).GetAwaiter().GetResult();
                        var fail = IpcMessageCodec.GetPayload<OperationFailedPayload>(
                            uiClient.WaitForAsync(IpcMessageTypes.OperationFailed, missingTarget, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
                        Check(fail.ErrorCode == IpcErrorCodes.OperationNotFound, "CancelRequest for non-Pairing unknown target keeps existing OperationNotFound behavior");
                    }
                }
            });

            RunTest("P4.1-33.07 WPF MainWindow.xaml well-formedness, Pairing control names, handler methods and no secret/token bindings", () =>
            {
                string root = P41RepoRoot();
                string xamlPath = Path.Combine(root, "src", "SolidPilot.UI", "MainWindow.xaml");
                string csPath = Path.Combine(root, "src", "SolidPilot.UI", "MainWindow.xaml.cs");
                Check(File.Exists(xamlPath) && File.Exists(csPath), "UI XAML and code-behind files exist");

                var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
                doc.Load(xamlPath); // throws on malformed XML
                var nsmgr = new XmlNamespaceManager(doc.NameTable);
                nsmgr.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml");
                Check(doc.DocumentElement != null && doc.DocumentElement.LocalName == "Window", "XAML root is Window");

                string[] expectedNames = { "FindPairingCandidatesButton", "PairingCandidatesListBox", "ConfirmPairingButton", "CancelPairingPromptButton", "PairingStatusText", "CancelActivePairingButton" };
                foreach (string name in expectedNames)
                {
                    XmlNodeList nodes = doc.SelectNodes("//*[@x:Name='" + name + "']", nsmgr);
                    Check(nodes != null && nodes.Count == 1, "Exactly one XAML element with x:Name=" + name);
                }

                string csText = File.ReadAllText(csPath, Encoding.UTF8);
                int checkedHandlers = 0;
                foreach (XmlNode node in doc.SelectNodes("//*"))
                {
                    if (node.Attributes == null) continue;
                    foreach (XmlAttribute attr in node.Attributes)
                    {
                        if (attr.Name == "Click" || attr.Name == "SelectionChanged" || attr.Name == "KeyDown")
                        {
                            string handler = attr.Value;
                            Check(Regex.IsMatch(csText, @"\b" + Regex.Escape(handler) + @"\s*\("), "XAML handler method exists in code-behind: " + handler);
                            checkedHandlers++;
                        }
                        if (attr.Name == "Text" && attr.Value.Contains("{Binding"))
                        {
                            Check(!attr.Value.Contains("PromptToken") && !attr.Value.Contains("Grant") && !attr.Value.Contains("Secret"),
                                "XAML never binds secrets or PromptToken in Text: " + attr.Value);
                        }
                    }
                }
                Check(checkedHandlers >= 12, "Verified XAML event handlers bound to code-behind methods (count=" + checkedHandlers + ")");
            });
        }
    }
}
