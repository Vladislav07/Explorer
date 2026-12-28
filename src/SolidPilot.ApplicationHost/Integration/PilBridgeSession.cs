using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Core.Integration;
using CoreOpStatus = SolidPilot.Core.Integration.PilOperationStatuses;
using PilOperationStatuses = SolidPilot.Contracts.Pil.PilOperationStatuses;

namespace SolidPilot.ApplicationHost.Integration
{
    public sealed class PilBridgeSessionOptions
    {
        public TimeSpan PreAuthTimeout { get; set; } = TimeSpan.FromSeconds(PilProtocol.PreAuthTimeoutSeconds);
        public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(PilProtocol.DefaultCommandTimeoutSeconds);
        public bool TestOnlyMode { get; set; }
        public List<PilPermissionRule> PermissionRules { get; set; } = new List<PilPermissionRule>();
    }

    /// <summary>
    /// Strict monotonic 64-bit sequence counter guard for the session strict-sequence model.
    /// Inbound peer sequence and local outbound sequence are tracked separately for each direction.
    /// A repeated or smaller inbound sequence is rejected atomically (never applied).
    /// </summary>
    public sealed class PilSessionSequenceGuard
    {
        private readonly object _gate = new object();
        private long _lastInboundSequence; // starts at 0; first valid sequence is 1
        private long _nextOutboundSequence; // incremented to produce next outbound sequence starting at 1

        public string Direction { get; }

        public PilSessionSequenceGuard(string direction)
        {
            Direction = direction ?? throw new ArgumentNullException(nameof(direction));
        }

        public long LastInboundSequence
        {
            get { lock (_gate) return _lastInboundSequence; }
        }

        public bool TryAcceptInbound(long sequence)
        {
            lock (_gate)
            {
                if (sequence <= 0 || sequence <= _lastInboundSequence)
                    return false;

                _lastInboundSequence = sequence;
                return true;
            }
        }

        public long NextOutbound()
        {
            lock (_gate)
            {
                if (_nextOutboundSequence == long.MaxValue)
                    throw new PilIntegrationException(PilIntegrationErrorCodes.StaleSequence, "Sequence counter exhausted.");
                _nextOutboundSequence++;
                return _nextOutboundSequence;
            }
        }
    }

    /// <summary>
    /// Result of a Host-initiated diagnostic command handled by PilBridgeSession.
    /// </summary>
    public sealed class PilSessionCommandResult
    {
        public string Status { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string OperationId { get; set; }
        public string RequestId { get; set; }
        public string StateAfter { get; set; }
    }

    /// <summary>
    /// Session of one Bridge pipe client connection on the Host side (leg T1).
    /// Uses only PIL contracts/PilMessageCodec and Core policy/classifier/rules.
    /// Host is the sole decision-maker on permissions and trust. Bridge never authorizes commands,
    /// never registers trust, and never causes PilAdapters writes (this class never calls repository Save/SetStatus).
    /// Active operations live in memory only (no PilOperations / no PilOperationCoordinator / no SQLite audit).
    /// On IPC loss: session transitions to terminal Disconnected, active in-memory operations become Interrupted
    /// via PilSessionOperationRules (never auto-retried, never overwritten by late replies), operation CTS cancelled.
    /// </summary>
    public sealed class PilBridgeSession
    {
        private sealed class PendingOperation
        {
            public PilActiveOperationState State;
            public CancellationTokenSource Cancellation;
            public TaskCompletionSource<PilSessionCommandResult> Completion;
            public string RequestId;
        }

        private readonly Stream _stream;
        private readonly string _pipeName;
        private readonly PilHandshakeService _handshakeService;
        private readonly IAdapterRegistryRepository _adapterRegistry;
        private readonly IPairingConsentProvider _consentProvider;
        private readonly PilPermissionPolicy _policy = new PilPermissionPolicy();
        private readonly PilBridgeSessionOptions _options;
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, PendingOperation> _pendingOperations =
            new ConcurrentDictionary<string, PendingOperation>(StringComparer.Ordinal);

        private string _state = PilConnectionStates.PreAuth;
        private int _terminated;
        private int _commandDispatchCount;
        private int _interruptedOperationCount;
        private PilHelloPayload _hello;
        private string _serverNonce;
        private CancellationToken _hostShutdownToken;

        public string SessionState { get { return Volatile.Read(ref _state); } private set { Volatile.Write(ref _state, value); } }
        public string HostSessionId { get; }
        public string LastErrorCode { get; private set; }
        public string LastDisconnectReason { get; private set; }
        public string LastLinkEventKind { get; private set; }
        public string AdapterId => _hello != null ? _hello.AdapterId : null;
        public string AdapterInstanceId => _hello != null ? _hello.AdapterInstanceId : null;
        public string BridgeInstanceId => _hello != null ? _hello.BridgeInstanceId : null;
        public int ClientProcessId { get; internal set; }
        public int CommandDispatchCount => Volatile.Read(ref _commandDispatchCount);
        public int InterruptedOperationCount => Volatile.Read(ref _interruptedOperationCount);
        public bool IsTerminated => Volatile.Read(ref _terminated) == 1;

        public event Action<PilBridgeSession> SessionTerminated;

        public PilBridgeSession(
            Stream stream,
            string pipeName,
            PilHandshakeService handshakeService,
            IAdapterRegistryRepository adapterRegistry,
            IPairingConsentProvider consentProvider = null,
            PilBridgeSessionOptions options = null)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
            _pipeName = pipeName;
            _handshakeService = handshakeService ?? throw new ArgumentNullException(nameof(handshakeService));
            _adapterRegistry = adapterRegistry;
            _consentProvider = consentProvider;
            _options = options ?? new PilBridgeSessionOptions();

            if (_options.TestOnlyMode && !_pipeName.StartsWith("SolidPilot.Test.", StringComparison.Ordinal))
                throw new ArgumentException("TestOnlyMode session is allowed only on SolidPilot.Test.* pipes.", nameof(pipeName));

            HostSessionId = Guid.NewGuid().ToString("D"); // canonical lowercase GUID
            SessionState = PilConnectionStates.PreAuth;
        }

        public async Task RunAsync(CancellationToken hostShutdownToken)
        {
            _hostShutdownToken = hostShutdownToken;
            CancellationTokenSource preAuthCts = CancellationTokenSource.CreateLinkedTokenSource(hostShutdownToken);
            preAuthCts.CancelAfter(_options.PreAuthTimeout);
            int handshakeStep = 0; // 0 = expect PilHello, 1 = expect PilAuthResponse

            try
            {
                while (!hostShutdownToken.IsCancellationRequested)
                {
                    CancellationToken readToken = SessionState == PilConnectionStates.PreAuth ? preAuthCts.Token : hostShutdownToken;
                    byte[] frameBytes;
                    try
                    {
                        frameBytes = await IpcFraming.ReadFrameAsync(_stream, readToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (hostShutdownToken.IsCancellationRequested)
                    {
                        LastDisconnectReason = "HostShutdown";
                        break;
                    }
                    catch (OperationCanceledException) when (!hostShutdownToken.IsCancellationRequested)
                    {
                        LastErrorCode = PilErrorCodes.PreAuthRequired;
                        LastDisconnectReason = "PreAuthTimeout";
                        await TrySendErrorAsync(PilErrorCodes.PreAuthRequired, "PreAuth timeout expired.").ConfigureAwait(false);
                        break;
                    }
                    catch (IpcProtocolException pex)
                    {
                        LastErrorCode = pex.ErrorCode;
                        LastDisconnectReason = "FramingError";
                        await TrySendErrorAsync(pex.ErrorCode, "Invalid frame.").ConfigureAwait(false);
                        break;
                    }
                    catch (IOException)
                    {
                        LastDisconnectReason = "PipeClosed";
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        LastDisconnectReason = "PipeClosed";
                        break;
                    }

                    if (frameBytes == null)
                    {
                        LastDisconnectReason = "EOF";
                        break;
                    }

                    IpcEnvelope env;
                    try
                    {
                        env = PilMessageCodec.DecodeEnvelope(frameBytes);
                        PilMessageCodec.ValidateEnvelope(env);
                    }
                    catch (IpcProtocolException pex)
                    {
                        LastErrorCode = pex.ErrorCode;
                        LastDisconnectReason = "InvalidMessage";
                        await TrySendErrorAsync(pex.ErrorCode, "Message rejected by protocol validation.").ConfigureAwait(false);
                        break;
                    }

                    // Direction table enforced for every incoming message on T1 (Bridge -> Host).
                    if (!PilMessageTypes.IsDirectionAllowed(env.MessageType, PilMessageTypes.DirectionBridgeToHost))
                    {
                        string code = SessionState == PilConnectionStates.PreAuth ? PilErrorCodes.PreAuthRequired : PilErrorCodes.PermissionDenied;
                        LastErrorCode = code;
                        LastDisconnectReason = "DirectionRejected";
                        await TrySendErrorAsync(code, "Message direction is not allowed for this peer.").ConfigureAwait(false);
                        break;
                    }

                    if (SessionState == PilConnectionStates.PreAuth)
                    {
                        bool keepGoing = await HandlePreAuthMessageAsync(env, handshakeStep).ConfigureAwait(false);
                        if (env.MessageType == PilMessageTypes.PilHello && SessionState == PilConnectionStates.PreAuth && handshakeStep == 0)
                        {
                            handshakeStep = 1;
                            preAuthCts.CancelAfter(_options.PreAuthTimeout);
                            keepGoing = true;
                        }

                        if (!keepGoing) break;
                    }
                    else if (SessionState == PilConnectionStates.Authenticated || SessionState == PilConnectionStates.Registering || SessionState == PilConnectionStates.Ready)
                    {
                        bool keepGoing = await HandleAuthenticatedMessageAsync(env).ConfigureAwait(false);
                        if (!keepGoing) break;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (hostShutdownToken.IsCancellationRequested)
            {
                LastDisconnectReason = "HostShutdown";
            }
            catch (IOException)
            {
                LastDisconnectReason = "PipeClosed";
            }
            catch (ObjectDisposedException)
            {
                LastDisconnectReason = "PipeClosed";
            }
            catch (Exception ex)
            {
                // Isolate any unexpected session failure — never crash PilBridgeServer loop or Host process.
                LastErrorCode = ex is IpcProtocolException ipe ? ipe.ErrorCode : PilErrorCodes.InvalidPayload;
                LastDisconnectReason = "SessionException";
            }
            finally
            {
                TerminateSession(LastDisconnectReason ?? "SessionEnded");
                preAuthCts.Dispose();
                try { _stream.Dispose(); } catch { }
            }
        }

        private async Task<bool> HandlePreAuthMessageAsync(IpcEnvelope env, int handshakeStep)
        {
            // Only PilHello and PilAuthResponse are allowed from client in PreAuth, in strict order (no replay of Hello).
            if (!PilMessageTypes.IsPreAuthAllowed(env.MessageType))
            {
                LastErrorCode = PilErrorCodes.PreAuthRequired;
                LastDisconnectReason = "NonPreAuthMessageInPreAuth";
                await TrySendErrorAsync(PilErrorCodes.PreAuthRequired, "Message is not allowed before authentication.").ConfigureAwait(false);
                SessionState = PilConnectionStates.Disconnected;
                return false;
            }

            if (handshakeStep == 0)
            {
                if (!string.Equals(env.MessageType, PilMessageTypes.PilHello, StringComparison.Ordinal))
                {
                    LastErrorCode = PilErrorCodes.InvalidStateTransition;
                    LastDisconnectReason = "UnexpectedPreAuthOrder";
                    await TrySendErrorAsync(PilErrorCodes.InvalidStateTransition, "Expected PilHello.").ConfigureAwait(false);
                    SessionState = PilConnectionStates.Disconnected;
                    return false;
                }

                PilHelloPayload hello;
                try
                {
                    hello = _handshakeService.ValidateHelloEnvelope(env);
                }
                catch (IpcProtocolException pex)
                {
                    LastErrorCode = pex.ErrorCode;
                    LastDisconnectReason = "InvalidHello";
                    await TrySendErrorAsync(pex.ErrorCode, "PilHello validation failed.").ConfigureAwait(false);
                    SessionState = PilConnectionStates.Disconnected;
                    return false;
                }

                _hello = hello;
                string serverNonce;
                PilChallengePayload challenge = _handshakeService.BuildChallenge(hello, out serverNonce);
                _serverNonce = serverNonce;
                await SendEnvelopeAsync(PilMessageCodec.Create(PilMessageTypes.PilChallenge, env.RequestId, challenge), CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            else
            {
                // handshakeStep == 1: only PilAuthResponse accepted next; repeated PilHello or anything else is rejected.
                if (!string.Equals(env.MessageType, PilMessageTypes.PilAuthResponse, StringComparison.Ordinal))
                {
                    LastErrorCode = PilErrorCodes.InvalidStateTransition;
                    LastDisconnectReason = "HandshakeReplayOrOrder";
                    await TrySendErrorAsync(PilErrorCodes.InvalidStateTransition, "Expected PilAuthResponse in current handshake state.").ConfigureAwait(false);
                    SessionState = PilConnectionStates.Disconnected;
                    return false;
                }

                PilAuthResultPayload result;
                try
                {
                    result = await _handshakeService.VerifyAuthResponseAsync(_hello, _serverNonce, env, CancellationToken.None).ConfigureAwait(false);
                }
                catch (IpcProtocolException)
                {
                    result = new PilAuthResultPayload
                    {
                        Success = false,
                        AdapterInstanceId = _hello.AdapterInstanceId,
                        State = PilConnectionStates.Disconnected,
                        ErrorCode = PilErrorCodes.AuthFailed,
                        Message = "Authentication failed."
                    };
                }

                if (result.Success)
                {
                    // Trust status checked BEFORE issuing Authenticated (Revoked or unconfirmed trust is rejected).
                    string trustCode = await CheckAdapterTrustAllowedAsync().ConfigureAwait(false);
                    if (trustCode != null)
                    {
                        result.Success = false;
                        result.State = PilConnectionStates.Disconnected;
                        result.ErrorCode = trustCode;
                        result.Message = "Adapter trust is not confirmed.";
                    }
                }

                await SendEnvelopeAsync(PilMessageCodec.Create(PilMessageTypes.PilAuthResult, env.RequestId, result), CancellationToken.None).ConfigureAwait(false);

                if (!result.Success)
                {
                    LastErrorCode = result.ErrorCode;
                    LastDisconnectReason = "AuthFailed";
                    SessionState = PilConnectionStates.Disconnected;
                    return false;
                }

                SessionState = PilConnectionStates.Authenticated;
                return true;
            }
        }

        private async Task<bool> HandleAuthenticatedMessageAsync(IpcEnvelope env)
        {
            // These types are allowed by direction table Bridge->Host, but validate concrete payloads via PIL codec.
            switch (env.MessageType)
            {
                case PilMessageTypes.AdapterRegistration:
                    return await HandleRegistrationAsync(env).ConfigureAwait(false);

                case PilMessageTypes.PilGetCadStatusResponse:
                {
                    PilGetCadStatusResponsePayload payload;
                    try { payload = PilMessageCodec.GetPayload<PilGetCadStatusResponsePayload>(env); }
                    catch (IpcProtocolException pex)
                    {
                        LastErrorCode = pex.ErrorCode;
                        return false;
                    }

                    CompletePendingIfMatch(env.RequestId, p => string.Equals(p.State.OperationId, payload.OperationId, StringComparison.Ordinal), payload.Status, payload.ErrorMessage, payload.ModelStateUnknown);
                    return true;
                }

                case PilMessageTypes.PilPingResponse:
                {
                    PilPingResponsePayload payload;
                    try { payload = PilMessageCodec.GetPayload<PilPingResponsePayload>(env); }
                    catch (IpcProtocolException pex)
                    {
                        LastErrorCode = pex.ErrorCode;
                        return false;
                    }

                    CompletePendingIfMatch(env.RequestId, p => true, PilOperationStatuses.Completed, null, false);
                    return true;
                }

                case PilMessageTypes.AdapterConnectionState:
                {
                    PilMessageCodec.GetPayload<AdapterConnectionStatePayload>(env); // validated; never alters trust/permissions
                    return true;
                }

                case PilMessageTypes.PilLinkEvent:
                {
                    PilLinkEventPayload link = PilMessageCodec.GetPayload<PilLinkEventPayload>(env);
                    LastLinkEventKind = link.EventKind;
                    return true;
                }

                case PilMessageTypes.PilError:
                {
                    PilErrorPayload err = PilMessageCodec.GetPayload<PilErrorPayload>(env);
                    LastErrorCode = err.ErrorCode;
                    return true;
                }

                default:
                    // Replays of handshake messages after authentication or commands in wrong state -> close session.
                    LastErrorCode = PilErrorCodes.InvalidStateTransition;
                    LastDisconnectReason = "UnexpectedMessageInState";
                    await TrySendErrorAsync(PilErrorCodes.InvalidStateTransition, "Message not valid in current session state.").ConfigureAwait(false);
                    SessionState = PilConnectionStates.Disconnected;
                    return false;
            }
        }

        private async Task<bool> HandleRegistrationAsync(IpcEnvelope env)
        {
            // Registration is accepted only once from Authenticated state (re-registration in Ready is rejected).
            if (SessionState != PilConnectionStates.Authenticated)
            {
                LastErrorCode = PilErrorCodes.InvalidStateTransition;
                LastDisconnectReason = "RegistrationNotInAuthenticated";
                await TrySendErrorAsync(PilErrorCodes.InvalidStateTransition, "AdapterRegistration is allowed only after authentication.").ConfigureAwait(false);
                SessionState = PilConnectionStates.Disconnected;
                return false;
            }

            AdapterRegistrationPayload reg;
            try { reg = PilMessageCodec.GetPayload<AdapterRegistrationPayload>(env); }
            catch (IpcProtocolException pex)
            {
                await TrySendRegistrationResultAsync(false, _hello.AdapterId, PilErrorCodes.InvalidPayload, "Invalid registration payload.").ConfigureAwait(false);
                LastErrorCode = pex.ErrorCode;
                SessionState = PilConnectionStates.Disconnected;
                return false;
            }

            string failCode = null;
            if (!string.Equals(reg.AdapterId, _hello.AdapterId, StringComparison.Ordinal)
                || !string.Equals(reg.AdapterInstanceId, _hello.AdapterInstanceId, StringComparison.Ordinal)
                || !string.Equals(reg.BridgeInstanceId, _hello.BridgeInstanceId, StringComparison.Ordinal))
            {
                failCode = PilErrorCodes.AdapterInstanceMismatch;
            }
            else if (!string.Equals(reg.AdapterKind, "solidworks", StringComparison.Ordinal))
            {
                failCode = PilErrorCodes.InvalidPayload;
            }
            else if (reg.ContractVersion != PilProtocol.ProtocolVersion)
            {
                failCode = PilErrorCodes.UnsupportedProtocolVersion;
            }
            else if (!CapabilitiesAllowed(reg.Capabilities))
            {
                failCode = PilErrorCodes.PermissionDenied;
            }

            SessionState = PilConnectionStates.Registering;

            if (failCode == null)
            {
                failCode = await CheckAdapterTrustAllowedAsync().ConfigureAwait(false);
            }

            // Consent gate: TestOnly on SolidPilot.Test.* pipe requires explicit TestOnly provider consent;
            // non-test mode requires explicit UserApproved consent which does NOT exist by default (never auto-Ready).
            if (failCode == null)
            {
                bool consented;
                if (_options.TestOnlyMode)
                {
                    consented = _consentProvider != null && _consentProvider.HasExplicitConsent(reg.AdapterId, PilPairingConsentModes.TestOnly);
                }
                else
                {
                    consented = _consentProvider != null && _consentProvider.HasExplicitConsent(reg.AdapterId, PilPairingConsentModes.UserApproved);
                }

                if (!consented)
                {
                    failCode = PilErrorCodes.PairingRequired;
                }
            }

            if (failCode != null)
            {
                LastErrorCode = failCode;
                await TrySendRegistrationResultAsync(false, reg.AdapterId, failCode, "Adapter registration denied.").ConfigureAwait(false);
                SessionState = PilConnectionStates.Disconnected;
                LastDisconnectReason = "RegistrationDenied";
                return false;
            }

            SessionState = PilConnectionStates.Ready;
            await SendEnvelopeAsync(PilMessageCodec.Create(PilMessageTypes.AdapterRegistrationResult, env.RequestId,
                new AdapterRegistrationResultPayload
                {
                    Accepted = true,
                    AdapterId = reg.AdapterId,
                    AdapterInstanceId = reg.AdapterInstanceId,
                    State = PilConnectionStates.Ready,
                    HostSessionId = HostSessionId
                }), CancellationToken.None).ConfigureAwait(false);
            return true;
        }

        private static bool CapabilitiesAllowed(List<string> capabilities)
        {
            if (capabilities == null) return true; // optional field: absence stays null and is allowed
            foreach (string c in capabilities)
            {
                if (!string.Equals(c, "Diagnostic.Ping", StringComparison.Ordinal)
                    && !string.Equals(c, "Diagnostic.GetCadStatus", StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Fail-Closed trust check against IAdapterRegistryRepository (never cached trust from earlier in session).
        /// Returns null when Adapter exists and Status == Active, else a safe error code.
        /// On any storage/SQLite exception or missing repository returns StorageUnavailable (never falls back to memory).
        /// </summary>
        private async Task<string> CheckAdapterTrustAllowedAsync()
        {
            if (_adapterRegistry == null)
            {
                LastErrorCode = PilErrorCodes.StorageUnavailable;
                return PilErrorCodes.StorageUnavailable;
            }

            try
            {
                PilAdapterRecord record = await _adapterRegistry.GetAdapterAsync(_hello.AdapterId, CancellationToken.None).ConfigureAwait(false);
                if (record == null)
                {
                    LastErrorCode = PilIntegrationErrorCodes.AdapterNotRegistered;
                    return PilErrorCodes.PairingRequired; // wire code: not registered
                }

                if (string.Equals(record.Status, PilAdapterStatuses.Revoked, StringComparison.Ordinal))
                {
                    LastErrorCode = PilIntegrationErrorCodes.AdapterRevoked;
                    return PilErrorCodes.PermissionDenied;
                }

                if (!string.Equals(record.Status, PilAdapterStatuses.Active, StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(record.AdapterId))
                {
                    LastErrorCode = PilIntegrationErrorCodes.AdapterTrustUnconfirmed;
                    return PilErrorCodes.PermissionDenied;
                }

                return null;
            }
            catch (Exception)
            {
                // SQLite unavailable / read error / non-DB file -> Fail-Closed, NEVER a temporary in-memory permission cache.
                LastErrorCode = PilErrorCodes.StorageUnavailable;
                return PilErrorCodes.StorageUnavailable;
            }
        }

        /// <summary>
        /// Host-initiated Diagnositic.GetCadStatus command. Before Ready or without policy Allow or on repository failure,
        /// returns rejection WITHOUT writing anything to the Bridge pipe.
        /// Operation lifetime is bound to operation CTS + Host process shutdownCts — NEVER to UI pipe session CTS (AC-01).
        /// </summary>
        public Task<PilSessionCommandResult> GetCadStatusAsync(bool includeActiveDocument, CancellationToken callerToken)
        {
            return ExecuteDiagnosticAsync(PilMessageTypes.PilGetCadStatus, includeActiveDocument, callerToken);
        }

        public Task<PilSessionCommandResult> PingBridgeAsync(string message, CancellationToken callerToken)
        {
            return ExecutePingAsync(message, callerToken);
        }

        private async Task<PilSessionCommandResult> ExecuteDiagnosticAsync(string messageType, bool includeActiveDocument, CancellationToken callerToken)
        {
            string stateNow = SessionState;
            if (!string.Equals(stateNow, PilConnectionStates.Ready, StringComparison.Ordinal))
            {
                return new PilSessionCommandResult { Status = "Rejected", ErrorCode = PilErrorCodes.AdapterNotReady, Message = "Session is not Ready." };
            }

            if (!string.Equals(messageType, PilMessageTypes.PilGetCadStatus, StringComparison.Ordinal))
                throw new ArgumentException("Unsupported diagnostic message type.", nameof(messageType));

            // Re-read trust from repository (Fail-Closed on SQLite error) and evaluate Core policy with Host's rules.
            PilAdapterRecord freshRecord = null;
            try
            {
                if (_adapterRegistry != null)
                    freshRecord = await _adapterRegistry.GetAdapterAsync(_hello.AdapterId, callerToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return new PilSessionCommandResult { Status = "Failed", ErrorCode = PilErrorCodes.StorageUnavailable, Message = "Adapter registry storage unavailable." };
            }

            PilPermissionDecision decision = _policy.Evaluate(
                "Diagnostic.GetCadStatus", freshRecord, PilSessionStates.Ready, PilPermissionScopes.ActiveDocument, _options.PermissionRules);
            if (!decision.Allowed)
            {
                return new PilSessionCommandResult { Status = "Denied", ErrorCode = decision.ReasonCode, Message = "Permission policy denied command." };
            }

            string operationId = Guid.NewGuid().ToString("D");
            string requestId = Guid.NewGuid().ToString("N");
            var env = PilMessageCodec.Create(messageType, requestId,
                new PilGetCadStatusRequestPayload { OperationId = operationId, IncludeActiveDocument = includeActiveDocument });

            var pending = CreatePending(requestId, operationId, "Diagnostic.GetCadStatus", callerToken);
            try
            {
                await SendEnvelopeAsync(env, callerToken).ConfigureAwait(false);
                Interlocked.Increment(ref _commandDispatchCount);
            }
            catch (Exception)
            {
                _pendingOperations.TryRemove(requestId, out _);
                CompleteOperationTransition(pending, PilOperationStatuses.Interrupted, PilErrorCodes.OperationInterrupted, "Failed to write command to pipe.");
                return pending.Completion.Task.Result;
            }

            return await pending.Completion.Task.ConfigureAwait(false);
        }

        private async Task<PilSessionCommandResult> ExecutePingAsync(string message, CancellationToken callerToken)
        {
            if (!string.Equals(SessionState, PilConnectionStates.Ready, StringComparison.Ordinal))
            {
                return new PilSessionCommandResult { Status = "Rejected", ErrorCode = PilErrorCodes.AdapterNotReady, Message = "Session is not Ready." };
            }

            PilAdapterRecord freshRecord = null;
            try
            {
                if (_adapterRegistry != null)
                    freshRecord = await _adapterRegistry.GetAdapterAsync(_hello.AdapterId, callerToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return new PilSessionCommandResult { Status = "Failed", ErrorCode = PilErrorCodes.StorageUnavailable };
            }

            PilPermissionDecision decision = _policy.Evaluate(
                "Diagnostic.Ping", freshRecord, PilSessionStates.Ready, PilPermissionScopes.Session, _options.PermissionRules);
            if (!decision.Allowed)
                return new PilSessionCommandResult { Status = "Denied", ErrorCode = decision.ReasonCode };

            string requestId = Guid.NewGuid().ToString("N");
            var env = PilMessageCodec.Create(PilMessageTypes.PilPing, requestId, new PilPingRequestPayload { Message = message });
            var pending = CreatePending(requestId, null, "Diagnostic.Ping", callerToken);
            try
            {
                await SendEnvelopeAsync(env, callerToken).ConfigureAwait(false);
                Interlocked.Increment(ref _commandDispatchCount);
            }
            catch (Exception)
            {
                _pendingOperations.TryRemove(requestId, out _);
                CompleteOperationTransition(pending, PilOperationStatuses.Interrupted, PilErrorCodes.OperationInterrupted, "Failed to write ping to pipe.");
                return pending.Completion.Task.Result;
            }

            return await pending.Completion.Task.ConfigureAwait(false);
        }

        private PendingOperation CreatePending(string requestId, string operationId, string commandKind, CancellationToken callerToken)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_hostShutdownToken);
            cts.CancelAfter(_options.OperationTimeout);
            var state = new PilActiveOperationState
            {
                OperationId = operationId,
                RequestId = requestId,
                CommandKind = commandKind,
                Classification = PilCommandClassifications.ReadOnly,
                Status = CoreOpStatus.Active,
                CancellationToken = cts.Token
            };
            var pending = new PendingOperation
            {
                State = state,
                Cancellation = cts,
                RequestId = requestId,
                Completion = new TaskCompletionSource<PilSessionCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            _pendingOperations[requestId] = pending;

            // Caller-initiated cancellation only cancels this operation's token and transitions once to Cancelled.
            CancellationTokenRegistration reg = default(CancellationTokenRegistration);
            reg = callerToken.Register(() =>
            {
                if (_pendingOperations.TryRemove(requestId, out PendingOperation current))
                {
                    CompleteOperationTransition(current, PilOperationStatuses.Cancelled, "OperationCancelled", "Caller cancelled operation.");
                }
            });
            // Dispose registration when task completes via continuation (RunContinuationsAsynchronously prevents inline deadlock).
            pending.Completion.Task.ContinueWith(_ => { try { reg.Dispose(); cts.Dispose(); } catch { } }, TaskScheduler.Default);

            // Operation timeout (independent timer token) marks non-terminal operation Interrupted without retry.
            cts.Token.Register(() =>
            {
                if (callerToken.IsCancellationRequested || _hostShutdownToken.IsCancellationRequested) return;
                if (_pendingOperations.TryRemove(requestId, out PendingOperation current))
                {
                    CompleteOperationTransition(current, PilOperationStatuses.Failed, PilErrorCodes.OperationTimeout, "Operation timed out locally.");
                }
            });

            return pending;
        }

        private static void CompleteOperationTransition(PendingOperation pending, string targetStatus, string errorCode, string message)
        {
            bool applied = PilSessionOperationRules.TryTransition(pending.State, targetStatus);
            string actualStatus = pending.State.Status;
            pending.Completion.TrySetResult(new PilSessionCommandResult
            {
                Status = applied ? targetStatus : actualStatus,
                ErrorCode = applied ? errorCode : PilErrorCodes.OperationInterrupted,
                Message = message,
                OperationId = pending.State.OperationId,
                RequestId = pending.RequestId,
                StateAfter = actualStatus
            });
        }

        private void CompletePendingIfMatch(string requestId, Func<PendingOperation, bool> predicate, string statusFromPeer, string errorMessage, bool modelStateUnknown)
        {
            if (!_pendingOperations.TryGetValue(requestId, out PendingOperation pending)) return; // unknown or already finished -> ignore stale reply
            if (!predicate(pending)) return; // mismatched OperationId -> ignore

            string target = statusFromPeer;
            if (!string.Equals(target, PilOperationStatuses.Completed, StringComparison.Ordinal)
                && !string.Equals(target, PilOperationStatuses.Cancelled, StringComparison.Ordinal)
                && !string.Equals(target, PilOperationStatuses.Failed, StringComparison.Ordinal)
                && !string.Equals(target, PilOperationStatuses.Interrupted, StringComparison.Ordinal))
            {
                target = PilOperationStatuses.Failed;
            }

            // Conditional transition via Core rules: if already terminal (e.g. Interrupted on loss), TryTransition returns false
            // and state is preserved. Remove from pending so any further duplicate reply is ignored.
            if (!_pendingOperations.TryRemove(requestId, out _))
                return;

            bool applied = PilSessionOperationRules.TryTransition(pending.State, target);
            string actual = pending.State.Status;
            pending.Completion.TrySetResult(new PilSessionCommandResult
            {
                Status = actual,
                ErrorCode = applied ? (string.Equals(actual, PilOperationStatuses.Completed, StringComparison.Ordinal) ? null : PilErrorCodes.OperationException) : PilErrorCodes.OperationInterrupted,
                Message = errorMessage,
                OperationId = pending.State.OperationId,
                RequestId = pending.RequestId,
                StateAfter = actual
            });
        }

        private void TerminateSession(string reason)
        {
            if (Interlocked.CompareExchange(ref _terminated, 1, 0) != 0)
                return; // idempotent cleanup: safe if called twice

            LastDisconnectReason = reason;
            SessionState = PilConnectionStates.Disconnected; // E.3 terminal state for this session attempt

            foreach (KeyValuePair<string, PendingOperation> kv in _pendingOperations)
            {
                if (_pendingOperations.TryRemove(kv.Key, out PendingOperation pending))
                {
                    bool transitioned = PilSessionOperationRules.TryTransition(pending.State, CoreOpStatus.Interrupted);
                    try { pending.Cancellation.Cancel(); } catch { }
                    if (transitioned) Interlocked.Increment(ref _interruptedOperationCount);
                    pending.Completion.TrySetResult(new PilSessionCommandResult
                    {
                        Status = pending.State.Status,
                        ErrorCode = PilErrorCodes.OperationInterrupted,
                        Message = "Session link lost; outcome remains unknown until sync.",
                        OperationId = pending.State.OperationId,
                        RequestId = pending.RequestId,
                        StateAfter = pending.State.Status
                    });
                }
            }

            Action<PilBridgeSession> handler = SessionTerminated;
            if (handler != null)
            {
                try { handler(this); } catch { }
            }
        }

        private async Task SendEnvelopeAsync(IpcEnvelope envelope, CancellationToken callerToken)
        {
            byte[] bytes = PilMessageCodec.Encode(envelope);
            await _writeGate.WaitAsync(callerToken).ConfigureAwait(false);
            try
            {
                using (var writeCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _hostShutdownToken))
                {
                    writeCts.CancelAfter(_options.WriteTimeout);
                    await IpcFraming.WriteFrameAsync(_stream, bytes, writeCts.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private async Task TrySendErrorAsync(string errorCode, string safeMessage)
        {
            try
            {
                var env = PilMessageCodec.Create(PilMessageTypes.PilError, Guid.NewGuid().ToString("N"),
                    new PilErrorPayload { ErrorCode = errorCode ?? PilErrorCodes.InvalidPayload, Message = string.IsNullOrEmpty(safeMessage) ? "Protocol error." : safeMessage });
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
                {
                    byte[] bytes = PilMessageCodec.Encode(env);
                    await _writeGate.WaitAsync(cts.Token).ConfigureAwait(false);
                    try { await IpcFraming.WriteFrameAsync(_stream, bytes, cts.Token).ConfigureAwait(false); }
                    finally { _writeGate.Release(); }
                }
            }
            catch
            {
                // Best-effort only: peer is closing or pipe is broken.
            }
        }

        private async Task TrySendRegistrationResultAsync(bool accepted, string adapterId, string errorCode, string message)
        {
            string safeAdapterId = adapterId;
            if (string.IsNullOrWhiteSpace(safeAdapterId)) safeAdapterId = Guid.Empty.ToString("D"); // canonical lowercase GUID for wire schema
            try
            {
                var payload = new AdapterRegistrationResultPayload
                {
                    Accepted = accepted,
                    AdapterId = safeAdapterId,
                    AdapterInstanceId = _hello != null ? _hello.AdapterInstanceId : Guid.Empty.ToString("D"),
                    State = accepted ? PilConnectionStates.Ready : PilConnectionStates.Disconnected,
                    ErrorCode = accepted ? null : errorCode,
                    Message = accepted ? null : message
                };
                await SendEnvelopeAsync(PilMessageCodec.Create(PilMessageTypes.AdapterRegistrationResult, Guid.NewGuid().ToString("N"), payload), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort: close immediately afterwards.
            }
        }

    }
}
