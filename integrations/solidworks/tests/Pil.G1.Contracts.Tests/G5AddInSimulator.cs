using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace Pil.G1.Contracts.Tests
{
    /// <summary>
    /// G-5 AddIn simulator endpoint running as the T2 Named Pipe SERVER (server = AddIn, client = Bridge per B.2).
    /// Implements the end-to-end Host &lt;-&gt; AddIn client side of handshake over T2 through external Bridge,
    /// strict F-MIN-01 ServerProof refusal (before ClientProof computation, before PilAuthResponse send and before HKDF key derivation),
    /// E.2 session state machine (Idle / Ready / Suspended / Stopping), HostSessionId binding, single-flight operation tracking,
    /// read-thread PilCancelOperation handling and L-Bridge-A loss behavior (LinkEvent and EOF paths).
    /// Test-only: never touches SOLIDWORKS COM, CM, real SQLite or production pipe names.
    /// </summary>
    internal sealed class AddInSimulatorNode : IDisposable
    {
        private sealed class ActiveSimOperation
        {
            public string OperationId;
            public string RequestId;
            public long Generation;
            public string Status;
            public CancellationTokenSource Cts;
            public int DelayMs;
            public bool CancelRequestedSeen;
        }

        private sealed class ConnectionContext
        {
            public NamedPipeServerStream ServerStream;
            public SemaphoreSlim WriteGate = new SemaphoreSlim(1, 1);
            public long Generation;
            public string BridgeInstanceId;
            public string HostSessionId;
            public PilEndToEndEndpoint Endpoint;
            public volatile bool SuspendedDone;
            public volatile bool HandshakeHelloSent;
        }

        private readonly string _addInPipeName;
        private readonly string _adapterId;
        private readonly string _adapterInstanceId;
        private readonly byte[] _sharedSecret;
        private readonly bool _nonCancellableWorkMode;
        private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();
        private readonly object _stateGate = new object();
        private readonly ManualResetEventSlim _uninterruptibleReleaseGate = new ManualResetEventSlim(false);
        private readonly HashSet<string> _startedOperationIds = new HashSet<string>(StringComparer.Ordinal);

        private Task _serveTask;
        private ConnectionContext _currentConn;
        private NamedPipeServerStream _listeningServer;
        private ActiveSimOperation _activeOperation;
        private string _state = "Idle";
        private string _currentHostSessionId;
        private int _canAcceptOperations;
        private long _generation;
        private int _operationDelayMs = 30;

        // Counters / observations (Interlocked or guarded by _stateGate)
        private int _pilHelloSentCount;
        private int _serverProofVerifiedCount;
        private int _serverProofRejectedCount;
        private int _clientProofComputedCount;
        private int _authResponseSentCount;
        private int _keyDerivationCount;
        private int _everEnteredAuthenticated;
        private int _everEnteredReady;
        private int _commandsReceivedCount;
        private int _commandsStartedCount;
        private int _duplicateExecutionCount;
        private int _cancelOperationReceivedCount;
        private int _cancelHandledOnReadThreadCount;
        private int _cancelSeenWhileCommandActiveCount;
        private int _safeCancelAttemptCount;
        private int _interruptedByLossOperationCount;
        private int _nonCancellablePostStepActionsSuppressedCount;
        private int _cancelledLocallyAfterLinkLossCount;
        private int _commandsRejectedWhileNotReady;
        private int _unprotectedOrInvalidFrameRejectedCount;
        private int _protectedVerificationFailureCount;
        private int _linkEventReceivedCount;
        private int _sourceStateSyncCount;
        private int _pilPingReceivedCount;
        private int _completedCadStatusResponseSentCount;
        private int _cancelledResponseSentCount;
        private int _outcomeUnknownForInterrupted;
        private int _lastServerProofVerified;

        public string LastFailureStage { get; private set; }
        public string LastDisconnectCause { get; private set; }
        public string LastVerifyErrorCode { get; private set; }
        public string LastLinkEventKind { get; private set; }
        public string LastLinkEventWhichLink { get; private set; }
        public string LastLinkEventReason { get; private set; }
        public string LastBridgeInstanceId { get; private set; }
        public string LastHostSessionIdReceived { get; private set; }
        public bool? LastAuthResultSuccess { get; private set; }
        public string LastReceivedCommandPayloadJson { get; private set; }
        public string LastReceivedCommandRequestId { get; private set; }
        public string LastReceivedCommandOperationId { get; private set; }
        public string CurrentActiveOperationId { get { lock (_stateGate) return _activeOperation != null ? _activeOperation.OperationId : null; } }
        public int LastClientPid { get; private set; }

        public string AddInPipeName => _addInPipeName;
        public string AdapterId => _adapterId;
        public string AdapterInstanceId => _adapterInstanceId;
        public string NonCancellableWorkModeInfo => _nonCancellableWorkMode ? "NonCancellable" : "Cancellable";
        public bool NonCancellableWorkMode => _nonCancellableWorkMode;

        public string State { get { lock (_stateGate) return _state; } }
        public bool CanAcceptOperations => Volatile.Read(ref _canAcceptOperations) == 1 && State == "Ready";
        public string CurrentHostSessionId { get { lock (_stateGate) return _currentHostSessionId; } }
        public long SessionGeneration => Interlocked.Read(ref _generation);

        public int PilHelloSentCount => Volatile.Read(ref _pilHelloSentCount);
        public int ServerProofVerifiedCount => Volatile.Read(ref _serverProofVerifiedCount);
        public int ServerProofRejectedCount => Volatile.Read(ref _serverProofRejectedCount);
        public int ClientProofComputedCount => Volatile.Read(ref _clientProofComputedCount);
        public int AuthResponseSentCount => Volatile.Read(ref _authResponseSentCount);
        public int KeyDerivationCount => Volatile.Read(ref _keyDerivationCount);
        public bool EverEnteredAuthenticated => Volatile.Read(ref _everEnteredAuthenticated) == 1;
        public bool EverEnteredReady => Volatile.Read(ref _everEnteredReady) == 1;
        public int CommandsReceivedCount => Volatile.Read(ref _commandsReceivedCount);
        public int CommandsStartedCount => Volatile.Read(ref _commandsStartedCount);
        public int DuplicateExecutionCount => Volatile.Read(ref _duplicateExecutionCount);
        public int CancelOperationReceivedCount => Volatile.Read(ref _cancelOperationReceivedCount);
        public int CancelHandledOnReadThreadCount => Volatile.Read(ref _cancelHandledOnReadThreadCount);
        public int CancelSeenWhileCommandActiveCount => Volatile.Read(ref _cancelSeenWhileCommandActiveCount);
        public int SafeCancelAttemptCount => Volatile.Read(ref _safeCancelAttemptCount);
        public int InterruptedByLossOperationCount => Volatile.Read(ref _interruptedByLossOperationCount);
        public int NonCancellablePostStepActionsSuppressedCount => Volatile.Read(ref _nonCancellablePostStepActionsSuppressedCount);
        public int CancelledLocallyAfterLinkLossCount => Volatile.Read(ref _cancelledLocallyAfterLinkLossCount);
        public int CommandsRejectedWhileNotReady => Volatile.Read(ref _commandsRejectedWhileNotReady);
        public int UnprotectedOrInvalidFrameRejectedCount => Volatile.Read(ref _unprotectedOrInvalidFrameRejectedCount);
        public int ProtectedVerificationFailureCount => Volatile.Read(ref _protectedVerificationFailureCount);
        public int LinkEventReceivedCount => Volatile.Read(ref _linkEventReceivedCount);
        public int SourceStateSyncCount => Volatile.Read(ref _sourceStateSyncCount);
        public int PilPingReceivedCount => Volatile.Read(ref _pilPingReceivedCount);
        public int CompletedCadStatusResponseSentCount => Volatile.Read(ref _completedCadStatusResponseSentCount);
        public int CancelledResponseSentCount => Volatile.Read(ref _cancelledResponseSentCount);
        public bool OutcomeUnknownForInterrupted => Volatile.Read(ref _outcomeUnknownForInterrupted) == 1;
        public bool LastServerProofVerified => Volatile.Read(ref _lastServerProofVerified) == 1;

        public int OperationSimulatedDelayMs
        {
            get { return Volatile.Read(ref _operationDelayMs); }
            set { Volatile.Write(ref _operationDelayMs, value); }
        }

        public AddInSimulatorNode(string addInPipeName, string adapterId, byte[] sharedSecret, bool nonCancellableWorkMode = false)
        {
            if (string.IsNullOrWhiteSpace(addInPipeName)) throw new ArgumentException("addInPipeName required.", nameof(addInPipeName));
            if (string.IsNullOrWhiteSpace(adapterId) || !string.Equals(Guid.Parse(adapterId).ToString("D"), adapterId, StringComparison.Ordinal))
                throw new ArgumentException("adapterId must be canonical lowercase GUID 'D'.", nameof(adapterId));
            if (sharedSecret == null || sharedSecret.Length != 32) throw new ArgumentException("sharedSecret must be 32 bytes.", nameof(sharedSecret));

            _addInPipeName = addInPipeName;
            _adapterId = adapterId;
            _adapterInstanceId = Guid.NewGuid().ToString("D");
            _sharedSecret = (byte[])sharedSecret.Clone();
            _nonCancellableWorkMode = nonCancellableWorkMode;
        }

        public void Start()
        {
            if (_serveTask != null) throw new InvalidOperationException("Simulator already started.");
            _serveTask = Task.Run(() => ServeLoopAsync(_lifetimeCts.Token));
        }

        public void ReleaseUninterruptibleWork()
        {
            try { _uninterruptibleReleaseGate.Set(); } catch { }
        }

        /// <summary>
        /// Unit-level check of the exact read-thread admission gate (same predicate used by the pipe loop).
        /// </summary>
        public bool EvaluateAdmissionGateForCurrentSession(ConnectionContextView view)
        {
            return CanAcceptNewOperationForConnection(view.Generation, view.HostSessionId);
        }

        internal sealed class ConnectionContextView
        {
            public long Generation;
            public string HostSessionId;
        }

        public bool TryGetCurrentConnectionView(out ConnectionContextView view)
        {
            lock (_stateGate)
            {
                if (_currentConn == null) { view = null; return false; }
                view = new ConnectionContextView { Generation = _currentConn.Generation, HostSessionId = _currentConn.HostSessionId };
                return true;
            }
        }

        private bool CanAcceptNewOperationForConnection(long generation, string connHostSessionId)
        {
            lock (_stateGate)
            {
                return Volatile.Read(ref _canAcceptOperations) == 1
                    && _state == "Ready"
                    && _currentConn != null
                    && !connHostSessionIdIsNull(connHostSessionId)
                    && string.Equals(connHostSessionId, _currentHostSessionId, StringComparison.Ordinal)
                    && generation == Interlocked.Read(ref _generation);
            }
        }

        private static bool connHostSessionIdIsNull(string s) { return string.IsNullOrWhiteSpace(s); }

        /// <summary>
        /// Test-only helper: writes raw frame bytes to Bridge on the currently accepted T2 pipe connection
        /// (used to prove Bridge relays tampered/replayed frames byte-for-byte to Host and Host's MAC/sequence guard rejects them).
        /// </summary>
        public async Task<bool> SendRawBytesToBridgeForTestAsync(byte[] rawBytes)
        {
            ConnectionContext conn;
            lock (_stateGate) { conn = _currentConn; }
            if (conn == null || conn.SuspendedDone || conn.ServerStream == null) return false;
            try
            {
                await conn.WriteGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    using (var wcts = new CancellationTokenSource(5000))
                        await IpcFraming.WriteFrameAsync(conn.ServerStream, rawBytes, wcts.Token).ConfigureAwait(false);
                    return true;
                }
                finally { conn.WriteGate.Release(); }
            }
            catch { return false; }
        }

        /// <summary>
        /// Test-only helper: sends a protected frame from the AddIn endpoint; with badMac=true replaces one Base64URL char of Mac
        /// (keeps structure and 43-char canonical Base64URL valid so Bridge outer inspection passes it unchanged to Host).
        /// </summary>
        public void CutCurrentT2PipeForTest()
        {
            ConnectionContext conn;
            lock (_stateGate) { conn = _currentConn; }
            if (conn != null && conn.ServerStream != null)
            {
                try { conn.ServerStream.Dispose(); } catch { }
            }
        }

        public byte[] BuildProtectedRawForTest(string messageType, string payloadJson)
        {
            ConnectionContext conn;
            lock (_stateGate) { conn = _currentConn; }
            if (conn == null || conn.Endpoint == null || conn.SuspendedDone) throw new InvalidOperationException("No active AddIn session for building test frame.");
            PilProtectedFrame frame = conn.Endpoint.CreateProtectedFrame(messageType, Guid.NewGuid().ToString("N"), PilEndToEndEndpoint.ExtractOperationId(payloadJson), payloadJson);
            return PilProtectedFrameCodec.Encode(frame);
        }

        public async Task<bool> SendProtectedInnerFromNodeForTestAsync(string messageType, string payloadJson, bool badMac)
        {
            ConnectionContext conn;
            lock (_stateGate) { conn = _currentConn; }
            if (conn == null || conn.Endpoint == null || conn.SuspendedDone) return false;
            try
            {
                PilProtectedFrame frame = conn.Endpoint.CreateProtectedFrame(messageType, Guid.NewGuid().ToString("N"), PilEndToEndEndpoint.ExtractOperationId(payloadJson), payloadJson);
                if (badMac)
                {
                    char first = frame.Mac[0];
                    frame.Mac = (first == 'A' ? 'B' : 'A') + frame.Mac.Substring(1);
                }
                byte[] raw = PilProtectedFrameCodec.Encode(frame);
                await conn.WriteGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    using (var wcts = new CancellationTokenSource(5000))
                        await IpcFraming.WriteFrameAsync(conn.ServerStream, raw, wcts.Token).ConfigureAwait(false);
                    return true;
                }
                finally { conn.WriteGate.Release(); }
            }
            catch { return false; }
        }

        private async Task ServeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        _addInPipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    lock (_stateGate) { _listeningServer = server; }
                    using (ct.Register(() => { try { server.Dispose(); } catch { } }))
                    {
                        await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    }

                    LastClientPid = TryGetPipeClientPid(server);
                    await HandleOneConnectionAsync(server, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    // Connection/IO error treated as link loss -> Suspended by connection finally, loop recreates server pipe.
                }
                finally
                {
                    lock (_stateGate)
                    {
                        if (ReferenceEquals(_listeningServer, server)) _listeningServer = null;
                    }
                    try { if (server != null) server.Dispose(); } catch { }
                }

                if (!ct.IsCancellationRequested)
                {
                    try { await Task.Delay(40, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
        }

        private async Task HandleOneConnectionAsync(NamedPipeServerStream server, CancellationToken lifetimeToken)
        {
            var conn = new ConnectionContext
            {
                ServerStream = server,
                Generation = Interlocked.Increment(ref _generation)
            };
            string localCause = "EOF";

            lock (_stateGate)
            {
                // Never reuse an old session's endpoint or HostSessionId on a new physical connection.
                _currentHostSessionId = null;
                Volatile.Write(ref _canAcceptOperations, 0);
                _currentConn = conn;
                if (_state != "Stopping") _state = _everEnteredReady == 1 || StateIsSuspendedForNewAttempt() ? "Suspended" : "Idle";
            }

            try
            {
                // 1) Read Bridge T2 transport greeting (open PilHello carrying BridgeInstanceId; consumed locally).
                byte[] greetingBytes = await ReadFrameTimeoutAsync(server, TimeSpan.FromSeconds(8), lifetimeToken).ConfigureAwait(false);
                if (greetingBytes == null || LooksProtected(greetingBytes))
                {
                    localCause = "EOF";
                    return;
                }
                IpcEnvelope greetingEnv = PilMessageCodec.DecodeEnvelope(greetingBytes);
                PilMessageCodec.ValidateEnvelope(greetingEnv);
                if (!string.Equals(greetingEnv.MessageType, PilMessageTypes.PilHello, StringComparison.Ordinal))
                {
                    localCause = "UnexpectedBridgeGreeting";
                    return;
                }
                PilHelloPayload greeting = PilMessageCodec.GetPayload<PilHelloPayload>(greetingEnv);
                if (string.IsNullOrWhiteSpace(greeting.BridgeInstanceId))
                {
                    localCause = "MissingBridgeInstanceIdInGreeting";
                    return;
                }
                conn.BridgeInstanceId = greeting.BridgeInstanceId;
                LastBridgeInstanceId = greeting.BridgeInstanceId;

                // 2) Send AddIn E2E PilHello (fresh ClientNonce, own AdapterInstanceId, Bridge's BridgeInstanceId).
                string handshakeContextId = Guid.NewGuid().ToString("N");
                var hello = new PilHelloPayload
                {
                    AdapterKind = "solidworks",
                    AdapterInstanceId = _adapterInstanceId,
                    ClientNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32(),
                    AdapterId = _adapterId,
                    BridgeInstanceId = conn.BridgeInstanceId,
                    ClientVersion = "simulated-addin-g5-1.0"
                };
                string helloRequestId = Guid.NewGuid().ToString("N");
                handshakeContextId = helloRequestId; // handshakeContextId = PilHello RequestId (normative OQ-V1-03)
                await WriteOpenEnvelopeAsync(conn, PilMessageCodec.Create(PilMessageTypes.PilHello, helloRequestId, hello), lifetimeToken).ConfigureAwait(false);
                conn.HandshakeHelloSent = true;
                Interlocked.Increment(ref _pilHelloSentCount);

                // 3) Receive PilChallenge — STRICT F-MIN-01: verify ServerProof BEFORE ClientProof and BEFORE key derivation.
                byte[] challengeBytes = await ReadFrameTimeoutAsync(server, TimeSpan.FromSeconds(8), lifetimeToken).ConfigureAwait(false);
                if (challengeBytes == null || LooksProtected(challengeBytes)) { localCause = "EOF"; return; }
                IpcEnvelope chEnv = PilMessageCodec.DecodeEnvelope(challengeBytes);
                PilMessageCodec.ValidateEnvelope(chEnv);
                if (!string.Equals(chEnv.MessageType, PilMessageTypes.PilChallenge, StringComparison.Ordinal))
                {
                    LastFailureStage = "ExpectedPilChallenge";
                    localCause = "UnexpectedHandshakeMessage";
                    return;
                }
                PilChallengePayload challenge = PilMessageCodec.GetPayload<PilChallengePayload>(chEnv);

                bool proofOk = false;
                try
                {
                    string expectedB64 = PilCryptoPrimitives.ComputeServerProofBase64Url(
                        _sharedSecret, _adapterId, _adapterInstanceId, conn.BridgeInstanceId,
                        hello.ClientNonce, challenge.ServerNonce, handshakeContextId);
                    byte[] expectedBytes = PilCryptoPrimitives.DecodeBase64UrlCanonical(expectedB64);
                    string effectiveServerProof = ForcedServerProofOverrideForNegativeTest ?? challenge.ServerProof;
                    byte[] actualBytes = string.IsNullOrWhiteSpace(effectiveServerProof) ? null : PilCryptoPrimitives.DecodeBase64UrlCanonical(effectiveServerProof);
                    bool instanceMatches = string.Equals(challenge.AdapterInstanceId, _adapterInstanceId, StringComparison.Ordinal);
                    bool noncePresent = !string.IsNullOrWhiteSpace(challenge.ServerNonce);
                    proofOk = instanceMatches && noncePresent && actualBytes != null && PilCryptoPrimitives.FixedTimeEquals(expectedBytes, actualBytes);
                }
                catch
                {
                    proofOk = false;
                }

                if (!proofOk)
                {
                    // F-MIN-01 REFUSAL: no ClientProof computed, no PilAuthResponse sent, no HKDF keys derived.
                    Interlocked.Increment(ref _serverProofRejectedCount);
                    Volatile.Write(ref _lastServerProofVerified, 0);
                    LastFailureStage = "ServerProof";
                    localCause = "ServerProofRejected";
                    lock (_stateGate)
                    {
                        Volatile.Write(ref _canAcceptOperations, 0);
                        _currentHostSessionId = null;
                        conn.HostSessionId = null;
                        conn.Endpoint = null;
                        _state = "Suspended";
                    }
                    return; // connection stream closed by ServeLoop finally -> Bridge sees T2 EOF -> closes T1 to Host
                }

                Volatile.Write(ref _lastServerProofVerified, 1);
                Interlocked.Increment(ref _serverProofVerifiedCount);

                // Only after ServerProof verified: compute ClientProof and send PilAuthResponse.
                string clientProof = PilCryptoPrimitives.ComputeClientProofBase64Url(
                    _sharedSecret, _adapterId, _adapterInstanceId, conn.BridgeInstanceId,
                    hello.ClientNonce, challenge.ServerNonce, handshakeContextId);
                Interlocked.Increment(ref _clientProofComputedCount);
                await WriteOpenEnvelopeAsync(conn, PilMessageCodec.Create(
                    PilMessageTypes.PilAuthResponse,
                    Guid.NewGuid().ToString("N"),
                    new PilAuthResponsePayload { AdapterInstanceId = _adapterInstanceId, ClientProof = clientProof, PairingGrant = null }),
                    lifetimeToken).ConfigureAwait(false);
                Interlocked.Increment(ref _authResponseSentCount);

                // 4) Receive PilAuthResult.
                byte[] authResBytes = await ReadFrameTimeoutAsync(server, TimeSpan.FromSeconds(8), lifetimeToken).ConfigureAwait(false);
                if (authResBytes == null || LooksProtected(authResBytes)) { localCause = "EOF"; return; }
                IpcEnvelope authEnv = PilMessageCodec.DecodeEnvelope(authResBytes);
                PilMessageCodec.ValidateEnvelope(authEnv);
                if (!string.Equals(authEnv.MessageType, PilMessageTypes.PilAuthResult, StringComparison.Ordinal))
                {
                    LastFailureStage = "ExpectedPilAuthResult";
                    localCause = "UnexpectedHandshakeMessage";
                    return;
                }
                PilAuthResultPayload authResult = PilMessageCodec.GetPayload<PilAuthResultPayload>(authEnv);
                LastAuthResultSuccess = authResult.Success;
                if (!authResult.Success)
                {
                    LastFailureStage = authResult.ErrorCode ?? "AuthResultFailed";
                    localCause = "AuthResultRefused";
                    return;
                }

                // Derive directional keys ONLY after verified ServerProof and successful AuthResult.
                byte[] h2a, a2h;
                PilCryptoPrimitives.DeriveDirectionalSessionKeys(
                    _sharedSecret,
                    PilCryptoPrimitives.DecodeNonce32(hello.ClientNonce),
                    PilCryptoPrimitives.DecodeNonce32(challenge.ServerNonce),
                    _adapterId, _adapterInstanceId, conn.BridgeInstanceId, handshakeContextId,
                    out h2a, out a2h);
                Interlocked.Increment(ref _keyDerivationCount);
                conn.Endpoint = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);

                lock (_stateGate)
                {
                    if (ReferenceEquals(_currentConn, conn) && !conn.SuspendedDone)
                    {
                        _state = "Authenticated";
                        Volatile.Write(ref _everEnteredAuthenticated, 1);
                    }
                }

                // 5) Send protected AdapterRegistration E2E through Bridge to Host.
                string regRequestId = Guid.NewGuid().ToString("N");
                var reg = new AdapterRegistrationPayload
                {
                    AdapterId = _adapterId,
                    AdapterInstanceId = _adapterInstanceId,
                    AdapterKind = "solidworks",
                    ContractVersion = PilProtocol.ProtocolVersion,
                    BridgeInstanceId = conn.BridgeInstanceId,
                    Capabilities = new List<string> { "Diagnostic.Ping", "Diagnostic.GetCadStatus" },
                    CadRevision = "simulated-test-only"
                };
                await SendProtectedDtoAsync(conn, PilMessageTypes.AdapterRegistration, regRequestId, reg, lifetimeToken).ConfigureAwait(false);

                byte[] regResBytes = await ReadFrameTimeoutAsync(server, TimeSpan.FromSeconds(10), lifetimeToken).ConfigureAwait(false);
                if (regResBytes == null) { localCause = "EOF"; return; }
                IpcEnvelope regResEnv = VerifyProtectedInner(conn, regResBytes);
                if (regResEnv == null || !string.Equals(regResEnv.MessageType, PilMessageTypes.AdapterRegistrationResult, StringComparison.Ordinal))
                {
                    localCause = "RegistrationRejectedOrInvalidFrame";
                    return;
                }
                AdapterRegistrationResultPayload regRes = PilMessageCodec.GetPayload<AdapterRegistrationResultPayload>(regResEnv);
                if (!regRes.Accepted || string.IsNullOrWhiteSpace(regRes.HostSessionId)
                    || !string.Equals(regRes.AdapterInstanceId, _adapterInstanceId, StringComparison.Ordinal))
                {
                    LastFailureStage = regRes.ErrorCode ?? "RegistrationNotAccepted";
                    localCause = "RegistrationDenied";
                    return;
                }

                // E.2 / D.2 step 6 & 8: Source state sync BEFORE entering Ready; bind new HostSessionId.
                Interlocked.Increment(ref _sourceStateSyncCount);
                bool sourceSyncOk = VerifySourceStateSync();
                if (!sourceSyncOk)
                {
                    LastFailureStage = "SourceStateSyncFailed";
                    localCause = "SourceStateSyncFailed";
                    return;
                }

                lock (_stateGate)
                {
                    if (!ReferenceEquals(_currentConn, conn) || conn.SuspendedDone) return;
                    conn.HostSessionId = regRes.HostSessionId;
                    _currentHostSessionId = regRes.HostSessionId;
                    LastHostSessionIdReceived = regRes.HostSessionId;
                    _state = "Ready";
                    Volatile.Write(ref _canAcceptOperations, 1);
                    Volatile.Write(ref _everEnteredReady, 1);
                }

                // 6) Protected working loop on the pipe read thread (PilCancelOperation and link loss handled here immediately).
                localCause = await RunWorkingReadLoopAsync(conn, server, lifetimeToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
            {
                localCause = "LifetimeCancelled";
            }
            catch (TimeoutException)
            {
                localCause = "Timeout";
            }
            catch (IOException)
            {
                localCause = "EOF";
            }
            catch (ObjectDisposedException)
            {
                localCause = "EOF";
            }
            catch (Exception ex)
            {
                localCause = "Error:" + ex.GetType().Name;
            }
            finally
            {
                TransitionToSuspended(conn, localCause);
            }
        }

        private async Task<string> RunWorkingReadLoopAsync(ConnectionContext conn, NamedPipeServerStream server, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !conn.SuspendedDone)
            {
                byte[] bytes;
                try
                {
                    bytes = await IpcFraming.ReadFrameAsync(server, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return "LifetimeCancelled"; }
                catch (Exception) { return "EOF"; }

                if (bytes == null) return "EOF";

                if (LooksProtected(bytes))
                {
                    IpcEnvelope inner = VerifyProtectedInner(conn, bytes);
                    if (inner == null)
                        return "ProtectedFrameRejected"; // MAC failure / replay / wrong direction -> terminate session safely, never dispatch

                    switch (inner.MessageType)
                    {
                        case PilMessageTypes.PilGetCadStatus:
                        {
                            PilGetCadStatusRequestPayload req = PilMessageCodec.GetPayload<PilGetCadStatusRequestPayload>(inner);
                            Interlocked.Increment(ref _commandsReceivedCount);
                            LastReceivedCommandPayloadJson = inner.Payload;
                            LastReceivedCommandRequestId = inner.RequestId;
                            LastReceivedCommandOperationId = req.OperationId;
                            HandleGetCadStatusOnReadThread(conn, inner.RequestId, req);
                            break;
                        }
                        case PilMessageTypes.PilCancelOperation:
                        {
                            PilCancelOperationPayload cancel = PilMessageCodec.GetPayload<PilCancelOperationPayload>(inner);
                            HandleCancelOperationOnReadThread(cancel);
                            break;
                        }
                        case PilMessageTypes.PilPing:
                        {
                            PilPingRequestPayload ping = PilMessageCodec.GetPayload<PilPingRequestPayload>(inner);
                            Interlocked.Increment(ref _pilPingReceivedCount);
                            await SendProtectedDtoAsync(conn, PilMessageTypes.PilPingResponse, inner.RequestId,
                                new PilPingResponsePayload
                                {
                                    Echo = ping.Message,
                                    ResponderRole = "AddIn",
                                    RespondedUtc = DateTime.UtcNow.ToString("o"),
                                    SenderTimestampUtc = ping.SenderTimestampUtc
                                }, ct).ConfigureAwait(false);
                            break;
                        }
                        case PilMessageTypes.PilLinkEvent:
                        {
                            PilLinkEventPayload ev = PilMessageCodec.GetPayload<PilLinkEventPayload>(inner);
                            RecordLinkEventFields(ev);
                            return "PilLinkEventProtected:" + ev.WhichLink;
                        }
                        default:
                            Interlocked.Increment(ref _unprotectedOrInvalidFrameRejectedCount);
                            return "UnexpectedInnerMessageType";
                    }
                }
                else
                {
                    // Only open transport PilLinkEvent from Bridge is allowed outside PilProtectedFrame after handshake.
                    IpcEnvelope openEnv;
                    try { openEnv = PilMessageCodec.DecodeEnvelope(bytes); PilMessageCodec.ValidateEnvelope(openEnv); }
                    catch { Interlocked.Increment(ref _unprotectedOrInvalidFrameRejectedCount); return "InvalidOpenEnvelopePostHandshake"; }

                    if (string.Equals(openEnv.MessageType, PilMessageTypes.PilLinkEvent, StringComparison.Ordinal))
                    {
                        PilLinkEventPayload ev = PilMessageCodec.GetPayload<PilLinkEventPayload>(openEnv);
                        Interlocked.Increment(ref _linkEventReceivedCount);
                        RecordLinkEventFields(ev);
                        // Mandatory AddIn reaction on Pipe read thread BEFORE any other work (D.2 line 598 / E.2):
                        return "PilLinkEvent:" + ev.WhichLink; // finally -> TransitionToSuspended immediately
                    }

                    Interlocked.Increment(ref _unprotectedOrInvalidFrameRejectedCount);
                    return "UnprotectedNonLinkEventRejected";
                }
            }
            return "CancelledOrSuspended";
        }

        private void HandleGetCadStatusOnReadThread(ConnectionContext conn, string requestId, PilGetCadStatusRequestPayload req)
        {
            bool admissionOk = CanAcceptNewOperationForConnection(conn.Generation, conn.HostSessionId);
            if (!admissionOk)
            {
                Interlocked.Increment(ref _commandsRejectedWhileNotReady);
                // Refuse without executing; only attempt refusal response if connection not already torn down.
                if (!conn.SuspendedDone && conn.Endpoint != null)
                {
                    try
                    {
                        SendProtectedDtoSync(conn, PilMessageTypes.PilGetCadStatusResponse, requestId,
                            new PilGetCadStatusResponsePayload
                            {
                                OperationId = req.OperationId,
                                Status = PilOperationStatuses.Failed,
                                ModelStateUnknown = false,
                                CompletedUtc = DateTime.UtcNow.ToString("o"),
                                ErrorCode = PilErrorCodes.AdapterNotReady,
                                ErrorMessage = "Adapter session is not Ready (Suspended/Idle)."
                            });
                    }
                    catch { }
                }
                return;
            }

            lock (_stateGate)
            {
                if (_activeOperation != null)
                {
                    // Single-flight rule: reject second concurrent command with OperationBusy without dropping correlation.
                    SendProtectedDtoSync(conn, PilMessageTypes.PilGetCadStatusResponse, requestId,
                        new PilGetCadStatusResponsePayload
                        {
                            OperationId = req.OperationId,
                            Status = PilOperationStatuses.Failed,
                            ModelStateUnknown = false,
                            CompletedUtc = DateTime.UtcNow.ToString("o"),
                            ErrorCode = PilErrorCodes.OperationBusy,
                            ErrorMessage = "OperationBusy (single-flight AddIn)"
                        });
                    return;
                }

                if (!_startedOperationIds.Add(req.OperationId))
                {
                    Interlocked.Increment(ref _duplicateExecutionCount);
                    return; // never re-execute an already seen OperationId
                }

                var active = new ActiveSimOperation
                {
                    OperationId = req.OperationId,
                    RequestId = requestId,
                    Generation = conn.Generation,
                    Status = SolidPilot.Core.Integration.PilOperationStatuses.Active,
                    Cts = new CancellationTokenSource(),
                    DelayMs = Volatile.Read(ref _operationDelayMs)
                };
                _activeOperation = active;
                if (_nonCancellableWorkMode) { try { _uninterruptibleReleaseGate.Reset(); } catch { } }
                Interlocked.Increment(ref _commandsStartedCount);
                _ = Task.Run(() => RunSimulatedOperationWorker(conn, active, req.IncludeActiveDocument));
            }
        }

        private void HandleCancelOperationOnReadThread(PilCancelOperationPayload cancel)
        {
            Interlocked.Increment(ref _cancelOperationReceivedCount);
            ActiveSimOperation active;
            lock (_stateGate)
            {
                active = _activeOperation;
                if (active != null && string.Equals(active.OperationId, cancel.OperationId, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _cancelHandledOnReadThreadCount);
                    if (SolidPilot.Core.Integration.PilSessionOperationRules.CanTransition(
                        active.Status, SolidPilot.Core.Integration.PilOperationStatuses.CancelRequested))
                    {
                        active.Status = SolidPilot.Core.Integration.PilOperationStatuses.CancelRequested;
                    }
                    active.CancelRequestedSeen = true;
                }
            }

            if (active != null && string.Equals(active.OperationId, cancel.OperationId, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _cancelSeenWhileCommandActiveCount);
                try { active.Cts.Cancel(); } catch { }
            }
        }

        private bool activeCancelTransition(ActiveSimOperation active, string target)
        {
            if (!SolidPilot.Core.Integration.PilSessionOperationRules.CanTransition(active.Status, target)) return false;
            active.Status = target;
            return true;
        }

        private async Task RunSimulatedOperationWorker(ConnectionContext conn, ActiveSimOperation active, bool includeActiveDocument)
        {
            try
            {
                if (_nonCancellableWorkMode)
                {
                    // Simulates an uninterruptible synchronous step that ignores CancellationToken until released.
                    _uninterruptibleReleaseGate.Wait(TimeSpan.FromSeconds(8));
                    // After uninterruptible step returns: check whether link/session was lost or cancel requested.
                    if (active.CancelRequestedSeen || active.Cts.IsCancellationRequested || conn.SuspendedDone || active.Generation != Interlocked.Read(ref _generation))
                    {
                        // Rule D.2 line 599 / F-MIN-02: NO further actions, NO compensation, NO completion write, NO retry until state sync.
                        Interlocked.Increment(ref _nonCancellablePostStepActionsSuppressedCount);
                        lock (_stateGate)
                        {
                            if (ReferenceEquals(_activeOperation, active)) _activeOperation = null;
                        }
                        return;
                    }
                }
                else
                {
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1, active.DelayMs));
                    while (DateTime.UtcNow < deadline)
                    {
                        if (active.Cts.IsCancellationRequested) break;
                        int slice = (int)Math.Min(25, Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds));
                        await Task.Delay(slice).ConfigureAwait(false);
                    }

                    if (active.Cts.IsCancellationRequested)
                    {
                        bool mayRespondOnSession = false;
                        lock (_stateGate)
                        {
                            if (!activeCancelTransition(active, SolidPilot.Core.Integration.PilOperationStatuses.Cancelled)) { }
                            if (ReferenceEquals(_activeOperation, active)) _activeOperation = null;
                            mayRespondOnSession = !conn.SuspendedDone && ReferenceEquals(_currentConn, conn)
                                && conn.Endpoint != null && _state == "Ready"
                                && string.Equals(conn.HostSessionId, _currentHostSessionId, StringComparison.Ordinal);
                        }

                        if (mayRespondOnSession)
                        {
                            // Normal cooperative cancel requested via PilCancelOperation while link alive -> reply Cancelled.
                            bool sent = false;
                            try
                            {
                                await SendProtectedDtoAsync(conn, PilMessageTypes.PilGetCadStatusResponse, active.RequestId,
                                    new PilGetCadStatusResponsePayload
                                    {
                                        OperationId = active.OperationId,
                                        Status = PilOperationStatuses.Cancelled,
                                        ModelStateUnknown = false,
                                        CompletedUtc = DateTime.UtcNow.ToString("o")
                                    }, CancellationToken.None).ConfigureAwait(false);
                                sent = true;
                            }
                            catch { }

                            if (sent) Interlocked.Increment(ref _cancelledResponseSentCount);
                        }
                        else
                        {
                            // Cancelled due to link loss -> no further write on old session, local cancellation only.
                            Interlocked.Increment(ref _cancelledLocallyAfterLinkLossCount);
                        }
                        return;
                    }
                }

                // Natural completion without cancellation.
                bool canComplete;
                lock (_stateGate)
                {
                    canComplete = !conn.SuspendedDone && ReferenceEquals(_currentConn, conn) && conn.Endpoint != null
                        && _state == "Ready" && active.Generation == Interlocked.Read(ref _generation)
                        && string.Equals(conn.HostSessionId, _currentHostSessionId, StringComparison.Ordinal);
                    if (ReferenceEquals(_activeOperation, active)) _activeOperation = null;
                }

                if (canComplete)
                {
                    try
                    {
                        await SendProtectedDtoAsync(conn, PilMessageTypes.PilGetCadStatusResponse, active.RequestId,
                            new PilGetCadStatusResponsePayload
                            {
                                OperationId = active.OperationId,
                                Status = PilOperationStatuses.Completed,
                                ModelStateUnknown = false,
                                CompletedUtc = DateTime.UtcNow.ToString("o"),
                                SwRevision = "simulated-test-only",
                                ActiveDocumentTitle = includeActiveDocument ? "SimulatedTestDoc.SLDPRT" : null,
                                ActiveDocumentKind = includeActiveDocument ? "Part" : null
                            }, CancellationToken.None).ConfigureAwait(false);
                        Interlocked.Increment(ref _completedCadStatusResponseSentCount);
                    }
                    catch { }
                }
            }
            catch
            {
                lock (_stateGate) { if (ReferenceEquals(_activeOperation, active)) _activeOperation = null; }
            }
        }

        private void TransitionToSuspended(ConnectionContext conn, string cause)
        {
            ActiveSimOperation toCancel = null;
            lock (_stateGate)
            {
                if (conn.SuspendedDone) return;
                conn.SuspendedDone = true;
                // Strict order on read/cleanup path: stop intake FIRST, clear HostSessionId, drop endpoint & bump generation.
                Volatile.Write(ref _canAcceptOperations, 0);
                _currentHostSessionId = null;
                conn.HostSessionId = null;
                conn.Endpoint = null;
                Interlocked.Increment(ref _generation);

                if (ReferenceEquals(_currentConn, conn))
                {
                    if (_state != "Stopping") _state = "Suspended";
                }

                LastDisconnectCause = cause.StartsWith("PilLinkEvent", StringComparison.Ordinal) ? "PilLinkEvent" : (cause == "ServerProofRejected" ? "ServerProofRejected" : "EOF");

                if (_activeOperation != null && _activeOperation.Generation == conn.Generation)
                {
                    toCancel = _activeOperation;
                    _activeOperation = null;
                }
            }

            if (toCancel != null)
            {
                // F-MIN-02: safe cancellation attempt always made, and interrupted outcome considered unknown.
                Interlocked.Increment(ref _safeCancelAttemptCount);
                Interlocked.Increment(ref _interruptedByLossOperationCount);
                Volatile.Write(ref _outcomeUnknownForInterrupted, 1);
                try { toCancel.Cts.Cancel(); } catch { }
            }

            try { conn.ServerStream.Dispose(); } catch { }
        }

        private void RecordLinkEventFields(PilLinkEventPayload ev)
        {
            LastLinkEventKind = ev.EventKind;
            LastLinkEventWhichLink = ev.WhichLink;
            LastLinkEventReason = ev.Reason;
        }

        private bool VerifySourceStateSync()
        {
            // Foundation simulator Source state sync: read-only check of simulated CAD state marker (no COM/SW).
            return string.Equals(SimulatedCadRevision, "simulated-test-only", StringComparison.Ordinal);
        }

        public string SimulatedCadRevision { get; set; } = "simulated-test-only";
        public string ForcedServerProofOverrideForNegativeTest { get; set; }
        public PilEndToEndEndpoint CurrentEndpointForTest { get { lock (_stateGate) return _currentConn != null ? _currentConn.Endpoint : null; } }

        private IpcEnvelope VerifyProtectedInner(ConnectionContext conn, byte[] rawBytes)
        {
            try
            {
                PilProtectedFrame pf = PilProtectedFrameCodec.Decode(rawBytes);
                PilInboundVerificationResult vr = conn.Endpoint != null ? conn.Endpoint.VerifyInboundFrame(pf) : new PilInboundVerificationResult { Accepted = false, ErrorCode = "NoEndpoint" };
                if (!vr.Accepted)
                {
                    Interlocked.Increment(ref _protectedVerificationFailureCount);
                    LastVerifyErrorCode = vr.ErrorCode;
                    return null;
                }
                return new IpcEnvelope
                {
                    ProtocolVersion = PilProtocol.ProtocolVersion,
                    MessageId = vr.MessageId,
                    MessageType = vr.MessageType,
                    RequestId = vr.RequestId,
                    Payload = vr.Payload
                };
            }
            catch
            {
                Interlocked.Increment(ref _unprotectedOrInvalidFrameRejectedCount);
                return null;
            }
        }

        private async Task SendProtectedDtoAsync<T>(ConnectionContext conn, string messageType, string requestId, T dto, CancellationToken ct)
        {
            string json = PilEndToEndEndpoint.SerializeInnerDto(dto);
            PilEndToEndEndpoint ep = conn.Endpoint;
            if (ep == null) throw new InvalidOperationException("Endpoint not established.");
            PilProtectedFrame frame = ep.CreateProtectedFrame(messageType, requestId, PilEndToEndEndpoint.ExtractOperationId(json), json);
            byte[] raw = PilProtectedFrameCodec.Encode(frame);

            await conn.WriteGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using (var wcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wcts.CancelAfter(TimeSpan.FromSeconds(5));
                    await IpcFraming.WriteFrameAsync(conn.ServerStream, raw, wcts.Token).ConfigureAwait(false);
                }
            }
            finally { conn.WriteGate.Release(); }
        }

        private void SendProtectedDtoSync<T>(ConnectionContext conn, string messageType, string requestId, T dto)
        {
            SendProtectedDtoAsync(conn, messageType, requestId, dto, CancellationToken.None).GetAwaiter().GetResult();
        }

        private async Task WriteOpenEnvelopeAsync(ConnectionContext conn, IpcEnvelope env, CancellationToken ct)
        {
            byte[] raw = PilMessageCodec.Encode(env);
            await conn.WriteGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using (var wcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wcts.CancelAfter(TimeSpan.FromSeconds(5));
                    await IpcFraming.WriteFrameAsync(conn.ServerStream, raw, wcts.Token).ConfigureAwait(false);
                }
            }
            finally { conn.WriteGate.Release(); }
        }

        private static async Task<byte[]> ReadFrameTimeoutAsync(Stream stream, TimeSpan timeout, CancellationToken ct)
        {
            using (var rcts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                rcts.CancelAfter(timeout);
                return await IpcFraming.ReadFrameAsync(stream, rcts.Token).ConfigureAwait(false);
            }
        }

        internal static bool LooksProtected(byte[] bytes)
        {
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(bytes))
                {
                    return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("Mac", out _)
                        && doc.RootElement.TryGetProperty("Sequence", out _);
                }
            }
            catch { return false; }
        }

        private bool StateIsSuspendedForNewAttempt() { return string.Equals(_state, "Suspended", StringComparison.Ordinal); }

        private static int TryGetPipeClientPid(NamedPipeServerStream server)
        {
            try
            {
                uint pid;
                if (GetNamedPipeClientProcessId(server.SafePipeHandle, out pid) && pid <= int.MaxValue) return (int)pid;
            }
            catch { }
            return 0;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle Pipe, out uint ClientProcessId);

        public void Dispose()
        {
            try { _lifetimeCts.Cancel(); } catch { }
            lock (_stateGate)
            {
                _state = "Stopping";
                Volatile.Write(ref _canAcceptOperations, 0);
                _currentHostSessionId = null;
                try { if (_listeningServer != null) _listeningServer.Dispose(); } catch { }
                if (_currentConn != null)
                {
                    try { _currentConn.ServerStream.Dispose(); } catch { }
                    _currentConn.SuspendedDone = true;
                }
            }

            try
            {
                if (_serveTask != null) Task.WhenAny(_serveTask, Task.Delay(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult();
            }
            catch { }

            lock (_stateGate)
            {
                if (_activeOperation != null)
                {
                    try { _activeOperation.Cts.Cancel(); } catch { }
                    _activeOperation = null;
                }
            }
            try { _lifetimeCts.Dispose(); } catch { }
        }
    }
}
