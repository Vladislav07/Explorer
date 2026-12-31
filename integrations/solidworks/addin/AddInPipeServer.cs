using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Production AddIn Named Pipe server for leg T2 (server pipe = AddIn, client = Bridge per B.2).
    /// PipeOptions.CurrentUserOnly, maxNumberOfServerInstances = 1, IpcFraming (4B LE, up to 1 MiB).
    /// Single reader per connection on its own loop thread; writes serialized under per-connection SemaphoreSlim.
    /// Stop() disposes the listening/connected pipe streams and cancels token to guarantee unblocking on .NET 4.8
    /// (both while waiting for a client and while a client holds a silent open connection).
    /// </summary>
    public sealed class AddInPipeServer : IDisposable
    {
        public sealed class ConnectionContext
        {
            public Stream Stream { get; internal set; }
            public SemaphoreSlim WriteGate { get; } = new SemaphoreSlim(1, 1);
            public long Generation { get; internal set; }
            public int ClientPid { get; internal set; }

            // Per-connection diagnostic milestones (fresh ConnectionContext per accepted T2 client; never used for auth logic).
            internal bool AuthReached;
            internal bool ReadyReached;
            internal string HostSessionIdAtReady;
            internal string BridgeInstanceId;

            private int _closed;
            public bool IsClosed => Volatile.Read(ref _closed) == 1;

            internal void CloseStream()
            {
                if (Interlocked.Exchange(ref _closed, 1) != 0) return;
                try { if (Stream != null) Stream.Dispose(); } catch { }
            }
        }

        private readonly string _pipeName;
        private readonly AddInRuntimeController _owner;
        private readonly CancellationTokenSource _stopCts = new CancellationTokenSource();
        private readonly object _gate = new object();
        private readonly TimeSpan _preAuthTimeout = TimeSpan.FromSeconds(PilProtocol.PreAuthTimeoutSeconds);

        private NamedPipeServerStream _listeningServer;
        private ConnectionContext _activeConnection;
        private Task _loopTask;
        private int _loopThreadId;
        private int _stopping;
        private int _acceptedConnectionCount;
        private int _lastClientPid;

        public string PipeName => _pipeName;
        public Task LoopTask => _loopTask;
        public bool IsLoopCompleted => _loopTask != null && _loopTask.IsCompleted;
        public int AcceptedConnectionCount => Volatile.Read(ref _acceptedConnectionCount);
        public int LastClientPid => Volatile.Read(ref _lastClientPid);
        public bool IsClientConnected { get { lock (_gate) return _activeConnection != null && !_activeConnection.IsClosed; } }

        public AddInPipeServer(string pipeName, AddInRuntimeController owner)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("pipeName required.", nameof(pipeName));
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _pipeName = pipeName;
        }

        public void Start()
        {
            if (_loopTask != null) throw new InvalidOperationException("AddInPipeServer already started.");
            _loopTask = Task.Run(() => ServeLoopAsync());
        }

        public async Task<bool> WaitForLoopExitAsync(TimeSpan timeout)
        {
            Task t = _loopTask;
            if (t == null) return true;
            Task completed = await Task.WhenAny(t, Task.Delay(timeout)).ConfigureAwait(false);
            return ReferenceEquals(completed, t) || t.IsCompleted;
        }

        private async Task ServeLoopAsync()
        {
            _loopThreadId = Thread.CurrentThread.ManagedThreadId;

            while (Volatile.Read(ref _stopping) == 0)
            {
                NamedPipeServerStream server = null;
                ConnectionContext conn = null;
                try
                {
                    server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        65536,
                        65536,
                        CreateCurrentUserOnlyPipeSecurity());

                    lock (_gate) { _listeningServer = server; }

                    using (_stopCts.Token.Register(delegate { try { server.Dispose(); } catch { } }))
                    {
                        await server.WaitForConnectionAsync(_stopCts.Token).ConfigureAwait(false);
                    }

                    if (Volatile.Read(ref _stopping) != 0) break;

                    conn = new ConnectionContext
                    {
                        Stream = server,
                        ClientPid = TryGetClientPid(server)
                    };
                    lock (_gate)
                    {
                        _listeningServer = null;
                        _activeConnection = conn;
                    }

                    Interlocked.Increment(ref _acceptedConnectionCount);
                    Volatile.Write(ref _lastClientPid, conn.ClientPid);

                    string endReason = await HandleOneConnectionAsync(conn).ConfigureAwait(false);
                    // HandleOneConnectionAsync closes conn in its own finally and transitions session to Suspended (unless Stopping).
                    AddInDiagnostics.WriteConnectionFinished(_owner.Session, conn, endReason);
                }
                catch (OperationCanceledException) when (Volatile.Read(ref _stopping) != 0 || _stopCts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    if (conn != null) { try { _owner.Session.EnterSuspended("PipeLoopException"); } catch { } }
                    if (Volatile.Read(ref _stopping) != 0) break;
                }
                finally
                {
                    if (conn != null)
                    {
                        conn.CloseStream();
                        lock (_gate)
                        {
                            if (ReferenceEquals(_activeConnection, conn)) _activeConnection = null;
                        }
                    }
                    else if (server != null)
                    {
                        try { server.Dispose(); } catch { }
                    }
                    lock (_gate)
                    {
                        if (ReferenceEquals(_listeningServer, server)) _listeningServer = null;
                    }
                }

                if (Volatile.Read(ref _stopping) == 0)
                {
                    try { await Task.Delay(30, _stopCts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task<string> HandleOneConnectionAsync(ConnectionContext conn)
        {
            string lossReason = "EOF";
            try
            {
                // 1) Read Bridge T2 transport greeting (open PilHello from pipe client Bridge carrying BridgeInstanceId).
                byte[] greetingRaw = await ReadFrameWithTimeoutAsync(conn.Stream, _preAuthTimeout, _stopCts.Token).ConfigureAwait(false);
                if (greetingRaw == null) return "EOF";
                if (IsProtectedWireFrame(greetingRaw)) return "ProtectedBeforeGreeting";

                IpcEnvelope greetingEnv = PilMessageCodec.DecodeEnvelope(greetingRaw);
                PilMessageCodec.ValidateEnvelope(greetingEnv);
                if (!string.Equals(greetingEnv.MessageType, PilMessageTypes.PilHello, StringComparison.Ordinal))
                    return "ExpectedBridgeGreetingHello";

                PilHelloPayload greeting = PilMessageCodec.GetPayload<PilHelloPayload>(greetingEnv);
                if (string.IsNullOrWhiteSpace(greeting.BridgeInstanceId))
                    return "BridgeInstanceIdMissing";

                string bridgeId = greeting.BridgeInstanceId;
                conn.Generation = _owner.Session.BeginPhysicalConnection(bridgeId);
                conn.BridgeInstanceId = bridgeId;

                // 2) AddIn E2E PilHello back over T2 (Bridge relays bytes unchanged to Host on T1).
                PilHelloPayload hello = _owner.Session.BuildClientHello();
                string ctxId = _owner.Session.HandshakeContextId;
                await WriteOpenEnvelopeAsync(conn, PilMessageCodec.Create(PilMessageTypes.PilHello, ctxId, hello)).ConfigureAwait(false);
                _owner.Session.NoteHelloSentOnWire();
                AddInDiagnostics.WriteConnectionEvent("addin_handshake_started", _owner.Session, conn.ClientPid, "PilHelloSent", null, null, null);

                // 3) Receive PilChallenge and apply strict F-MIN-01 ServerProof gate BEFORE ClientProof/keys.
                byte[] challengeRaw = await ReadFrameWithTimeoutAsync(conn.Stream, _preAuthTimeout, _stopCts.Token).ConfigureAwait(false);
                if (challengeRaw == null) return "EOF";
                if (IsProtectedWireFrame(challengeRaw)) return "ProtectedInPreAuth";

                IpcEnvelope challengeEnv = PilMessageCodec.DecodeEnvelope(challengeRaw);
                PilMessageCodec.ValidateEnvelope(challengeEnv);
                if (!string.Equals(challengeEnv.MessageType, PilMessageTypes.PilChallenge, StringComparison.Ordinal))
                    return "ExpectedPilChallenge";

                PilChallengePayload challenge = PilMessageCodec.GetPayload<PilChallengePayload>(challengeEnv);
                string failCode;
                if (!_owner.Session.VerifyServerProofOrReject(challenge, out failCode))
                {
                    // F-MIN-01: immediate refusal — writes NOTHING back (no PilAuthResponse, no ClientProof, no keys) and closes T2 pipe.
                    AddInDiagnostics.WriteConnectionEvent("addin_server_proof_rejected", _owner.Session, conn.ClientPid, "ServerProofRejected", failCode, null, null);
                    return "ServerProofRejected";
                }
                AddInDiagnostics.WriteConnectionEvent("addin_server_proof_verified", _owner.Session, conn.ClientPid, "ServerProofVerified", null, null, null);

                // 4) Only after ServerProof verified: compute ClientProof and send PilAuthResponse.
                string clientProof = _owner.Session.ComputeVerifiedClientProof(challenge.ServerNonce);
                await WriteOpenEnvelopeAsync(conn, PilMessageCodec.Create(
                    PilMessageTypes.PilAuthResponse,
                    Guid.NewGuid().ToString("N"),
                    new PilAuthResponsePayload { AdapterInstanceId = _owner.Session.AdapterInstanceId, ClientProof = clientProof, PairingGrant = null }))
                    .ConfigureAwait(false);
                _owner.Session.NoteAuthResponseSentOnWire();

                // 5) Receive PilAuthResult.
                byte[] authResultRaw = await ReadFrameWithTimeoutAsync(conn.Stream, _preAuthTimeout, _stopCts.Token).ConfigureAwait(false);
                if (authResultRaw == null) return "EOF";
                if (IsProtectedWireFrame(authResultRaw)) return "ProtectedBeforeAuthResultDone";

                IpcEnvelope authEnv = PilMessageCodec.DecodeEnvelope(authResultRaw);
                PilMessageCodec.ValidateEnvelope(authEnv);
                if (!string.Equals(authEnv.MessageType, PilMessageTypes.PilAuthResult, StringComparison.Ordinal))
                    return "ExpectedPilAuthResult";

                PilAuthResultPayload authResult = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                if (!_owner.Session.CompleteHandshakeAuthResult(authResult, challenge.ServerNonce))
                {
                    AddInDiagnostics.WriteConnectionEvent("addin_authentication_failed", _owner.Session, conn.ClientPid, "AuthResultRejected", _owner.Session.LastHandshakeErrorCode, null, null);
                    return "AuthResultRejected";
                }
                conn.AuthReached = true;
                AddInDiagnostics.WriteConnectionEvent("addin_authenticated", _owner.Session, conn.ClientPid, "IsAuthenticated", null, null, "isAuthenticated=" + (_owner.Session.IsAuthenticated ? "true" : "false"));

                // 6) Protected AdapterRegistration -> Bridge -> Host.
                byte[] regBytes = _owner.Session.CreateProtectedDtoBytes(
                    PilMessageTypes.AdapterRegistration,
                    Guid.NewGuid().ToString("N"),
                    new AdapterRegistrationPayload
                    {
                        AdapterId = _owner.Session.AdapterId,
                        AdapterInstanceId = _owner.Session.AdapterInstanceId,
                        AdapterKind = "solidworks",
                        ContractVersion = PilProtocol.ProtocolVersion,
                        BridgeInstanceId = bridgeId,
                        Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" }
                    });
                await WriteRawFrameAsync(conn, regBytes).ConfigureAwait(false);

                // 7) Receive protected AdapterRegistrationResult (MAC + direction + sequence verified by session endpoint).
                byte[] regResRaw = await ReadFrameWithTimeoutAsync(conn.Stream, TimeSpan.FromSeconds(10), _stopCts.Token).ConfigureAwait(false);
                if (regResRaw == null) return "EOF";
                string verifyErr;
                IpcEnvelope regResEnv = _owner.Session.VerifyInboundProtected(regResRaw, out verifyErr);
                if (regResEnv == null || !string.Equals(regResEnv.MessageType, PilMessageTypes.AdapterRegistrationResult, StringComparison.Ordinal))
                    return "RegistrationResultRejectedOrWrongType";

                AdapterRegistrationResultPayload regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regResEnv);
                AddInDiagnostics.WriteConnectionEvent(
                    "addin_registration_result_received",
                    _owner.Session,
                    conn.ClientPid,
                    regRes.Accepted ? "RegistrationAccepted" : "RegistrationDenied",
                    regRes.ErrorCode,
                    regRes.HostSessionId,
                    "accepted=" + (regRes.Accepted ? "true" : "false"));
                if (!regRes.Accepted || !_owner.Session.CanAttemptSourceStateSync(regRes.HostSessionId, regRes.AdapterInstanceId))
                    return "RegistrationNotAcceptedByAddIn";

                // Mandatory explicit Source state sync on STA before entering Ready (D.2 step 6/8).
                bool syncOk = await _owner.RunSourceStateSyncOnStaAsync(_stopCts.Token).ConfigureAwait(false);
                AddInDiagnostics.WriteConnectionEvent("addin_source_state_sync", _owner.Session, conn.ClientPid, syncOk ? "SourceStateSyncPassed" : "SourceStateSyncFailed", null, regRes.HostSessionId, "syncOk=" + (syncOk ? "true" : "false"));
                if (!syncOk) return "SourceStateSyncFailed";

                if (!_owner.Session.CompleteRegistrationToReady(regRes.HostSessionId, conn.Generation))
                    return "SessionChangedDuringSourceSync";

                conn.ReadyReached = true;
                conn.HostSessionIdAtReady = regRes.HostSessionId;
                AddInDiagnostics.WriteConnectionEvent(
                    "addin_ready_entered",
                    _owner.Session,
                    conn.ClientPid,
                    "ReadyEntered",
                    null,
                    regRes.HostSessionId,
                    "state=" + (_owner.Session.State ?? "-") + "; isAuthenticated=" + (_owner.Session.IsAuthenticated ? "true" : "false"));

                // 8) Protected session working loop on the pipe read thread.
                lossReason = await RunProtectedLoopAsync(conn).ConfigureAwait(false);
                return lossReason;
            }
            catch (OperationCanceledException) when (_stopCts.IsCancellationRequested)
            {
                return "Stopping";
            }
            catch (OperationCanceledException)
            {
                return "Timeout";
            }
            catch (Exception ex)
            {
                return "PipeError:" + ex.GetType().Name;
            }
            finally
            {
                _owner.Session.EnterSuspended(lossReason);
                conn.CloseStream();
            }
        }

        private async Task<string> RunProtectedLoopAsync(ConnectionContext conn)
        {
            while (!_stopCts.IsCancellationRequested && !conn.IsClosed)
            {
                byte[] raw;
                try
                {
                    raw = await IpcFraming.ReadFrameAsync(conn.Stream, _stopCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return Volatile.Read(ref _stopping) != 0 ? "Stopping" : "Cancelled";
                }
                catch (Exception)
                {
                    return "EOF";
                }

                if (raw == null) return "EOF";

                if (IsProtectedWireFrame(raw))
                {
                    string verr;
                    IpcEnvelope inner = _owner.Session.VerifyInboundProtected(raw, out verr);
                    if (inner == null)
                        return "ProtectedVerifyRejected:" + verr; // never dispatch bad MAC/replay/direction

                    switch (inner.MessageType)
                    {
                        case PilMessageTypes.PilGetCadStatus:
                            _owner.HandleGetCadStatusOnReadThread(conn, inner);
                            break;

                        case PilMessageTypes.PilCancelOperation:
                        {
                            PilCancelOperationPayload cancel = PilMessageCodec.GetPayload<PilCancelOperationPayload>(inner);
                            _owner.Session.HandleCancelOperationOnReadThread(cancel.OperationId, cancel.Reason);
                            break;
                        }

                        case PilMessageTypes.PilPing:
                        {
                            PilPingRequestPayload ping = PilMessageCodec.GetPayload<PilPingRequestPayload>(inner);
                            byte[] pongBytes = _owner.Session.CreateProtectedDtoBytes(
                                PilMessageTypes.PilPingResponse,
                                inner.RequestId,
                                new PilPingResponsePayload
                                {
                                    Echo = ping.Message,
                                    ResponderRole = "AddIn",
                                    RespondedUtc = DateTime.UtcNow.ToString("o"),
                                    SenderTimestampUtc = ping.SenderTimestampUtc
                                });
                            await WriteRawFrameAsync(conn, pongBytes).ConfigureAwait(false);
                            break;
                        }

                        case PilMessageTypes.PilLinkEvent:
                            // Protected session-level PilLinkEvent (MAC/sequence verified above).
                            _owner.Session.NoteProtectedLinkEvent();
                            return "ProtectedLinkEvent";

                        default:
                            return "UnexpectedInnerMessageType";
                    }
                }
                else
                {
                    // Open post-handshake frame: ONLY transport-loss notification PilLinkEvent from Bridge is accepted as a link signal.
                    IpcEnvelope openEnv;
                    try
                    {
                        openEnv = PilMessageCodec.DecodeEnvelope(raw);
                        PilMessageCodec.ValidateEnvelope(openEnv);
                    }
                    catch
                    {
                        _owner.Session.NoteRejectedOpenPostHandshake();
                        return "MalformedOpenFramePostHandshake";
                    }

                    if (string.Equals(openEnv.MessageType, PilMessageTypes.PilLinkEvent, StringComparison.Ordinal))
                    {
                        PilLinkEventPayload ev = PilMessageCodec.GetPayload<PilLinkEventPayload>(openEnv);
                        _owner.Session.NoteTransportLinkNotice(ev.WhichLink, ev.EventKind);
                        // Link loss signal -> identical transition path to EOF (Suspended, cancel attempt, HostSessionId cleared).
                        return "TransportLinkLossNotice";
                    }

                    _owner.Session.NoteRejectedOpenPostHandshake();
                    return "RejectedOpenNonLinkEventPostHandshake";
                }
            }

            return "ConnectionClosedOrStopping";
        }

        public async Task WriteOpenEnvelopeAsync(ConnectionContext conn, IpcEnvelope env)
        {
            byte[] bytes = PilMessageCodec.Encode(env);
            await WriteRawFrameAsync(conn, bytes).ConfigureAwait(false);
        }

        public async Task WriteRawFrameAsync(ConnectionContext conn, byte[] frameBytes)
        {
            if (conn == null || conn.IsClosed) throw new IOException("Connection is closed.");
            await conn.WriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (conn.IsClosed) throw new IOException("Connection closed before write.");
                using (var wcts = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token))
                {
                    wcts.CancelAfter(TimeSpan.FromSeconds(5));
                    await IpcFraming.WriteFrameAsync(conn.Stream, frameBytes, wcts.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                try { conn.WriteGate.Release(); } catch { }
            }
        }

        private static async Task<byte[]> ReadFrameWithTimeoutAsync(Stream stream, TimeSpan timeout, CancellationToken ct)
        {
            using (var rcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                rcts.CancelAfter(timeout);
                return await IpcFraming.ReadFrameAsync(stream, rcts.Token).ConfigureAwait(false);
            }
        }

        internal static bool IsProtectedWireFrame(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return false;
            try
            {
                PilProtectedFrame f = PilProtectedFrameCodec.Decode(raw);
                return f != null;
            }
            catch
            {
                return false;
            }
        }

        public void Stop(TimeSpan waitTimeout)
        {
            Interlocked.Exchange(ref _stopping, 1);
            try { _stopCts.Cancel(); } catch { }

            // Closing streams is the reliable way to unblock WaitForConnectionAsync / ReadAsync on .NET Framework 4.8.
            NamedPipeServerStream listening;
            ConnectionContext active;
            lock (_gate)
            {
                listening = _listeningServer;
                active = _activeConnection;
            }
            try { if (listening != null) listening.Dispose(); } catch { }
            if (active != null) active.CloseStream();

            Task t = _loopTask;
            if (t != null && _loopThreadId != Thread.CurrentThread.ManagedThreadId)
            {
                try { t.Wait(waitTimeout); } catch { }
            }

            // P-8.6.1 (F-01): bounded drain of queued AddIn diagnostics on graceful server stop; no file I/O on this thread,
            // never blocks beyond the fixed timeout. Background writer stays available if AddIn is re-activated in-process.
            try { AddInDiagnostics.FlushPending(1500); } catch { }
        }

        public void Dispose()
        {
            Stop(TimeSpan.FromSeconds(2));
            try { _stopCts.Dispose(); } catch { }
        }

        /// <summary>
        /// .NET Framework 4.8 BCL does not define PipeOptions.CurrentUserOnly (introduced in .NET Core). The exact equivalent
        /// on net48 is a protected DACL containing ONLY an Allow rule for the current Windows user SID (no inherited rules).
        /// </summary>
        private static PipeSecurity CreateCurrentUserOnlyPipeSecurity()
        {
            SecurityIdentifier userSid = WindowsIdentity.GetCurrent().User;
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(userSid);
            security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
            return security;
        }

        private static int TryGetClientPid(NamedPipeServerStream server)
        {
            try
            {
                uint pid;
                if (GetNamedPipeClientProcessId(server.SafePipeHandle, out pid) && pid <= int.MaxValue)
                    return (int)pid;
            }
            catch { }
            return 0;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle Pipe, out uint ClientProcessId);
    }

    /// <summary>
    /// AddIn-local file diagnostics into addin-diagnostics.log (inside SLDWORKS.exe process, PID reported in pid= column).
    /// Uses the exact same SOLIDPILOT_DIAGNOSTICS_DIR / SOLIDPILOT_TEST_ISOLATION directory rules as Host and Bridge.
    /// P-8.6.1 (F-01): bounded async queue (DropNewest overflow, bounded enqueue lock wait) + background writer thread.
    /// Handshake, pipe reader and STA callers never execute file I/O. Lost/dropped and failed events are counted.
    /// Uses only existing Session flags/IDs and safe codes; never logs secrets, proofs, nonces or Payloads; never throws.
    /// </summary>
    internal static class AddInDiagnostics
    {
        private const string DiagnosticsDirEnvironmentVariable = "SOLIDPILOT_DIAGNOSTICS_DIR";
        private const string TestIsolationEnvironmentVariable = "SOLIDPILOT_TEST_ISOLATION";
        private const string LogFileName = "addin-diagnostics.log";
        private const long MaxLogBytes = 2 * 1024 * 1024;

        private const int MaxQueueCapacity = 2048;
        private const int MaxBatchSize = 64;
        private const int EnqueueLockTimeoutMilliseconds = 5;
        private const int MutexWaitTimeoutMilliseconds = 1500;
        private const int WriterIdleWaitMilliseconds = 100; // periodic wake for lock-free deferred attempt closures

        private enum AttemptOutcome
        {
            Written = 0,
            Dropped = 1,
            WriteFailure = 2,
            MutexFailure = 3
        }

        private sealed class PendingLine
        {
            public readonly byte[] Bytes;
            public readonly long AttemptSeq;
            public PendingLine(byte[] bytes, long attemptSeq) { Bytes = bytes; AttemptSeq = attemptSeq; }
        }

        private static readonly object Sync = new object();
        private static readonly int CurrentProcessIdValue = System.Diagnostics.Process.GetCurrentProcess().Id;
        private static readonly Queue<PendingLine> PendingLines = new Queue<PendingLine>();
        private static readonly SortedSet<long> OpenAttempts = new SortedSet<long>();
        private static long _lastRegisteredAttemptSeq;

        // Lock-free deferred closures for registered attempts that timed out on Sync TryEnter (never block on Sync).
        private static readonly ConcurrentQueue<KeyValuePair<long, AttemptOutcome>> PendingAttemptCloses =
            new ConcurrentQueue<KeyValuePair<long, AttemptOutcome>>();

        private static long _minDropAttemptSeq = long.MaxValue;
        private static long _minWriteFailureAttemptSeq = long.MaxValue;
        private static long _minMutexFailureAttemptSeq = long.MaxValue;

        // Non-readonly private field for isolated test fault injection via reflection (production behavior unchanged).
        private static System.Text.UTF8Encoding Utf8NoBom = new System.Text.UTF8Encoding(false);

        // Private thread-start delegate (default calls Thread.Start()). Not public API; enables deterministic startup-failure injection in tests.
        private static Action<Thread> WriterThreadStarter = delegate(Thread t) { t.Start(); };
        private static Mutex _writeMutex;

        private static long _enqueuedCount;
        private static long _completedCount;
        private static long _writtenCount;
        private static long _writeFailedCount;
        private static long _mutexFailureCount;
        private static long _droppedCount;
        private static bool _writerStarted;
        private static Thread _writerThread;

        static AddInDiagnostics()
        {
            try { _writeMutex = new Mutex(false, @"Local\SolidPilot.AddInDiagnostics.Write.v1"); }
            catch { _writeMutex = null; }

            try { AppDomain.CurrentDomain.ProcessExit += delegate { FlushPending(1500); }; }
            catch { }
        }

        public static string ResolveLogDirectory()
        {
            string overrideDir = Environment.GetEnvironmentVariable(DiagnosticsDirEnvironmentVariable);
            if (overrideDir != null)
            {
                if (string.IsNullOrWhiteSpace(overrideDir)) return null;
                try
                {
                    string full = Path.GetFullPath(overrideDir.Trim());
                    return Path.IsPathRooted(full) ? full : null;
                }
                catch
                {
                    return null;
                }
            }

            if (string.Equals(Environment.GetEnvironmentVariable(TestIsolationEnvironmentVariable), "1", StringComparison.Ordinal))
            {
                return null;
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidPilot",
                "logs");
        }

        internal static string CurrentLogPath
        {
            get
            {
                string dir = ResolveLogDirectory();
                return dir == null ? null : Path.Combine(dir, LogFileName);
            }
        }

        internal static long EnqueuedCount { get { return Interlocked.Read(ref _enqueuedCount); } }
        internal static long WrittenCount { get { return Interlocked.Read(ref _writtenCount); } }
        internal static long WriteFailedCount { get { return Interlocked.Read(ref _writeFailedCount); } }
        internal static long MutexFailureCount { get { return Interlocked.Read(ref _mutexFailureCount); } }
        internal static long DroppedCount { get { return Interlocked.Read(ref _droppedCount); } }
        internal static int PendingCount { get { lock (Sync) { return PendingLines.Count; } } }

        public static void WriteConnectionEvent(
            string eventName,
            AddInSessionState session,
            int bridgePid,
            string reason,
            string code,
            string sessionIdOverride,
            string extraDetail)
        {
            try
            {
                string adapterId = session != null ? session.AdapterId : null;
                string instanceId = session != null ? session.AdapterInstanceId : null;
                string bridgeId = session != null ? session.BridgeInstanceId : null;
                string sessionId = string.IsNullOrWhiteSpace(sessionIdOverride)
                    ? (session != null ? session.CurrentHostSessionId : null)
                    : sessionIdOverride;
                WriteRaw(eventName, BuildDetail(reason, code, adapterId, instanceId, bridgeId, sessionId, bridgePid, extraDetail));
            }
            catch
            {
                // Diagnostics never affect AddIn handshake or session behavior.
            }
        }

        public static void WriteConnectionFinished(AddInSessionState session, AddInPipeServer.ConnectionContext conn, string endReason)
        {
            try
            {
                if (conn == null) return;
                string stateNow = session != null ? session.State : null;
                string adapterId = session != null ? session.AdapterId : null;
                string instanceId = session != null ? session.AdapterInstanceId : null;
                string bridgeId = !string.IsNullOrWhiteSpace(conn.BridgeInstanceId)
                    ? conn.BridgeInstanceId
                    : (session != null ? session.BridgeInstanceId : null);
                string sessionId = conn.HostSessionIdAtReady;

                // 1) Fact and cause of connection loss for this specific T2 connection (uses fresh endReason, not sticky LastLossReason).
                WriteRaw("addin_connection_ended", BuildDetail(endReason, null, adapterId, instanceId, bridgeId, sessionId, conn.ClientPid, null));

                // 2) ReadyLost is emitted ONLY if THIS connection actually entered Ready and is no longer in Ready.
                if (conn.ReadyReached && !string.Equals(stateNow, "Ready", StringComparison.Ordinal))
                {
                    WriteRaw("addin_ready_lost", BuildDetail(endReason, null, adapterId, instanceId, bridgeId, sessionId, conn.ClientPid, null));
                }

                // 3) Fact of Suspended state after connection closure, with this connection's disconnect cause.
                if (string.Equals(stateNow, "Suspended", StringComparison.Ordinal))
                {
                    WriteRaw("addin_suspended", BuildDetail(endReason, null, adapterId, instanceId, bridgeId, sessionId, conn.ClientPid, "state=Suspended"));
                }
            }
            catch
            {
                // Diagnostics never affect AddIn connection loop or Suspended transitions.
            }
        }

        private static string BuildDetail(
            string reason,
            string code,
            string adapterId,
            string instanceId,
            string bridgeId,
            string sessionId,
            int bridgePid,
            string extraDetail)
        {
            string detail = string.Format(
                "reason={0}; code={1}; adapterId={2}; instanceId={3}; bridgeId={4}; sessionId={5}; bridgePid={6}",
                Safe(reason),
                Safe(code),
                Safe(adapterId),
                Safe(instanceId),
                Safe(bridgeId),
                Safe(sessionId),
                bridgePid);
            if (!string.IsNullOrWhiteSpace(extraDetail)) detail += "; " + extraDetail;
            return detail;
        }

        private static string Safe(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();
        }

        private static void WriteRaw(string eventName, string detail)
        {
            try
            {
                string dir = ResolveLogDirectory();
                if (dir == null) return; // isolation fail-closed: never fall back to user log directory

                long attemptSeq = RegisterAttempt();
                if (attemptSeq < 0) return; // already closed with Failure due to writer start failure (no double counting)
                if (attemptSeq == 0)
                {
                    Interlocked.Increment(ref _droppedCount); // registration lock timeout -> not a registered attempt
                    return;
                }

                RunRegisteredAttempt(attemptSeq, eventName, detail);
            }
            catch
            {
                // Never propagate logging failures to handshake, STA, or pipe loops.
            }
        }

        // Single linearization point of attempt registration, guarded by lock(Sync) taken with bounded TryEnter (F-01 fix).
        // If Sync cannot be acquired within EnqueueLockTimeoutMilliseconds, returns 0 (attempt NOT registered).
        private static long RegisterAttempt()
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (!lockTaken) return 0;
                long attemptSeq = ++_lastRegisteredAttemptSeq;
                OpenAttempts.Add(attemptSeq);
                bool writerOk;
                try { writerOk = EnsureWriterStartedLocked(); }
                catch { writerOk = false; }

                if (!writerOk)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                    return -1;
                }
                return attemptSeq;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        private static void RunRegisteredAttempt(long attemptSeq, string eventName, string detail)
        {
            bool outcomeHandled = false;
            try
            {
                string safeDetail = Sanitize(detail);
                string line = string.Format(
                    "{0:O}\t{1}\tcat=PIL\tstatus=-\tcomponent=AddIn; pid={2}; {3}{4}",
                    DateTime.UtcNow,
                    Sanitize(eventName),
                    CurrentProcessIdValue,
                    safeDetail,
                    Environment.NewLine);

                byte[] bytes = Utf8NoBom.GetBytes(line);
                TryEnqueueRegistered(bytes, attemptSeq);
                outcomeHandled = true; // enqueued (writer owns completion) or Drop closed synchronously
            }
            catch
            {
                // Closed by finally below.
            }
            finally
            {
                if (!outcomeHandled) CloseFailedAttemptSafe(attemptSeq);
            }
        }

        private static bool TryEnqueueRegistered(byte[] bytes, long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (!lockTaken)
                {
                    CloseDropAttemptWithLock(attemptSeq);
                    return false;
                }

                if (!EnsureWriterStartedLocked())
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                    return false;
                }

                if (PendingLines.Count >= MaxQueueCapacity)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.Dropped);
                    Monitor.PulseAll(Sync);
                    return false; // DropNewest overflow policy
                }

                PendingLines.Enqueue(new PendingLine(bytes, attemptSeq));
                Interlocked.Increment(ref _enqueuedCount);
                Monitor.Pulse(Sync);
                return true;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // F-02 fix: bounded TryEnter only — never unbounded lock(Sync). On lock timeout the attempt STAYS in OpenAttempts
        // (Flush continues treating it as unresolved, never false Success) and its outcome is deferred via lock-free queue.
        private static void CloseDropAttemptWithLock(long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (lockTaken)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.Dropped);
                    Monitor.PulseAll(Sync);
                }
                else
                {
                    PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.Dropped));
                }
            }
            catch
            {
                try { PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.Dropped)); } catch { }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        private static void CloseFailedAttemptSafe(long attemptSeq)
        {
            bool lockTaken = false;
            try
            {
                lockTaken = Monitor.TryEnter(Sync, EnqueueLockTimeoutMilliseconds);
                if (lockTaken)
                {
                    CompleteAttemptLocked(attemptSeq, AttemptOutcome.WriteFailure);
                    Monitor.PulseAll(Sync);
                }
                else
                {
                    PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteFailure));
                }
            }
            catch
            {
                try { PendingAttemptCloses.Enqueue(new KeyValuePair<long, AttemptOutcome>(attemptSeq, AttemptOutcome.WriteFailure)); } catch { }
            }
            finally
            {
                if (lockTaken) Monitor.Exit(Sync);
            }
        }

        // MUST be called under lock(Sync). Single point updating outcome minimums/counters and removing from OpenAttempts.
        // Guarded by OpenAttempts.Remove: a second close attempt for the same attemptSeq never double-counts.
        private static bool CompleteAttemptLocked(long attemptSeq, AttemptOutcome outcome)
        {
            if (!OpenAttempts.Remove(attemptSeq)) return false;

            switch (outcome)
            {
                case AttemptOutcome.Written:
                    Interlocked.Increment(ref _writtenCount);
                    break;
                case AttemptOutcome.Dropped:
                    Interlocked.Increment(ref _droppedCount);
                    if (attemptSeq < _minDropAttemptSeq) _minDropAttemptSeq = attemptSeq;
                    break;
                case AttemptOutcome.WriteFailure:
                    Interlocked.Increment(ref _writeFailedCount);
                    if (attemptSeq < _minWriteFailureAttemptSeq) _minWriteFailureAttemptSeq = attemptSeq;
                    break;
                case AttemptOutcome.MutexFailure:
                    Interlocked.Increment(ref _mutexFailureCount);
                    if (attemptSeq < _minMutexFailureAttemptSeq) _minMutexFailureAttemptSeq = attemptSeq;
                    break;
            }
            Interlocked.Increment(ref _completedCount);
            return true;
        }

        /// <summary>
        /// P-8.6.4 bounded attempt-resolution barrier. Captures attemptBoundary under lock(Sync) (the same lock that
        /// registers attempts). Returns true ONLY when NO registered attempt with attemptSeq &lt;= attemptBoundary remains
        /// unresolved in OpenAttempts AND no failure/drop minimum falls within its sticky boundary. Bounded wait: returns
        /// false on timeout or stopped writer. Performs NO file I/O on the caller thread and never consumes shared state.
        /// </summary>
        internal static bool FlushPending(int timeoutMilliseconds = 1500)
        {
            try
            {
                if (timeoutMilliseconds < 0) timeoutMilliseconds = 0;
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

                long attemptBoundary;
                lock (Sync) { attemptBoundary = _lastRegisteredAttemptSeq; }

                while (true)
                {
                    lock (Sync)
                    {
                        if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                        {
                            return !(_minWriteFailureAttemptSeq <= attemptBoundary
                                || _minMutexFailureAttemptSeq <= attemptBoundary
                                || _minDropAttemptSeq <= attemptBoundary);
                        }
                    }

                    Thread wt = _writerThread;
                    if (_writerStarted && (wt == null || !wt.IsAlive)) return false; // writer stopped/unavailable

                    long remainingMs = timeoutMilliseconds - (long)sw.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        lock (Sync)
                        {
                            if (!HasUnresolvedAttemptInBoundaryLocked(attemptBoundary))
                            {
                                return !(_minWriteFailureAttemptSeq <= attemptBoundary
                                    || _minMutexFailureAttemptSeq <= attemptBoundary
                                    || _minDropAttemptSeq <= attemptBoundary);
                            }
                        }
                        return false; // timeout with unresolved attempts -> NEVER true
                    }

                    int waitMs = remainingMs > 50 ? 50 : (int)remainingMs;
                    lock (Sync)
                    {
                        if (HasUnresolvedAttemptInBoundaryLocked(attemptBoundary)) Monitor.Wait(Sync, waitMs);
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool HasUnresolvedAttemptInBoundaryLocked(long attemptBoundary)
        {
            return OpenAttempts.Count > 0 && OpenAttempts.Min <= attemptBoundary;
        }

        // MUST be called under lock(Sync). Returns true iff writer thread is started and alive after the call.
        // P-8.6.4.2: _writerStarted and _writerThread are set ONLY after successful thread start; any startup exception
        // rolls back to (_writerStarted = false, _writerThread = null) so a later Write can retry starting the writer.
        // Never starts a second concurrent writer while an existing writer thread is alive. Queue and PendingAttemptCloses
        // are never cleared here (their items survive a failed start and are processed once a writer starts).
        private static bool EnsureWriterStartedLocked()
        {
            if (_writerStarted)
            {
                Thread existing = _writerThread;
                if (existing != null && existing.IsAlive) return true;
                _writerStarted = false;
                _writerThread = null;
            }

            try
            {
                var t = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "SolidPilot.AddInDiagnostics.Writer"
                };

                Action<Thread> starter = WriterThreadStarter;
                starter(t);

                _writerThread = t;
                _writerStarted = true;
                return true;
            }
            catch
            {
                _writerStarted = false;
                _writerThread = null;
                return false;
            }
        }

        private static void WriterLoop()
        {
            while (true)
            {
                if (!PendingAttemptCloses.IsEmpty)
                {
                    List<KeyValuePair<long, AttemptOutcome>> closes = null;
                    KeyValuePair<long, AttemptOutcome> kv;
                    while (PendingAttemptCloses.TryDequeue(out kv))
                    {
                        if (closes == null) closes = new List<KeyValuePair<long, AttemptOutcome>>();
                        closes.Add(kv);
                    }
                    if (closes != null && closes.Count > 0)
                    {
                        lock (Sync)
                        {
                            for (int i = 0; i < closes.Count; i++) CompleteAttemptLocked(closes[i].Key, closes[i].Value);
                            Monitor.PulseAll(Sync);
                        }
                    }
                }

                List<PendingLine> batch = null;
                lock (Sync)
                {
                    if (PendingLines.Count == 0)
                    {
                        Monitor.Wait(Sync, WriterIdleWaitMilliseconds);
                        continue;
                    }
                    int take = PendingLines.Count < MaxBatchSize ? PendingLines.Count : MaxBatchSize;
                    batch = new List<PendingLine>(take);
                    for (int i = 0; i < take; i++) batch.Add(PendingLines.Dequeue());
                }

                int raw = 1;
                try { raw = WriteBatchToFile(batch); } catch { raw = 1; }
                AttemptOutcome outcome = raw == 0
                    ? AttemptOutcome.Written
                    : (raw == 2 ? AttemptOutcome.MutexFailure : AttemptOutcome.WriteFailure);

                lock (Sync)
                {
                    for (int i = 0; i < batch.Count; i++) CompleteAttemptLocked(batch[i].AttemptSeq, outcome);
                    Monitor.PulseAll(Sync);
                }
            }
        }

        // 0 = written, 1 = write/directory error, 2 = mutex unavailable (never written without ownership)
        private static int WriteBatchToFile(List<PendingLine> batch)
        {
            string dir = ResolveLogDirectory();
            if (dir == null) return 1; // directory unavailable: events NOT written
            if (_writeMutex == null) return 2; // fail-closed: never write without mutex

            int totalBytes = 0;
            foreach (PendingLine p in batch) totalBytes += p.Bytes.Length;
            byte[] combined = new byte[totalBytes];
            int offset = 0;
            foreach (PendingLine p in batch)
            {
                Buffer.BlockCopy(p.Bytes, 0, combined, offset, p.Bytes.Length);
                offset += p.Bytes.Length;
            }

            bool mutexHeld = false;
            try
            {
                try { mutexHeld = _writeMutex.WaitOne(MutexWaitTimeoutMilliseconds); }
                catch (AbandonedMutexException) { mutexHeld = true; }
                catch { mutexHeld = false; }

                if (!mutexHeld) return 2; // mutex timeout/error: never touch file

                try
                {
                    string logPath = Path.Combine(dir, LogFileName);
                    Directory.CreateDirectory(dir);
                    using (var fs = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        fs.Seek(0, SeekOrigin.End);
                        if (fs.Length > MaxLogBytes)
                        {
                            fs.SetLength(0);
                            fs.Seek(0, SeekOrigin.Begin);
                        }
                        fs.Write(combined, 0, combined.Length);
                        fs.Flush();
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }
            finally
            {
                if (mutexHeld) { try { _writeMutex.ReleaseMutex(); } catch { } }
            }
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string s = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return s.Length > 300 ? s.Substring(0, 300) : s;
        }
    }
}
