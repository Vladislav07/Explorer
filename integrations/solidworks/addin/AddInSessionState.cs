using System;
using System.Threading;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Production AddIn session state machine (E.2: Uninitialized / Idle / Ready / Suspended / Stopping),
    /// E2E client-side handshake proofs/keys holder (shared secret model, OQ-V1-03 via Contracts E2E),
    /// strict F-MIN-01 ServerProof gate (refusal before ClientProof and before HKDF key derivation),
    /// HostSessionId binding, single-flight active operation tracking and Suspended/restart rules.
    /// Depends ONLY on Contracts (netstandard2.0) and BCL — never on ApplicationHost or Core.
    /// </summary>
    public sealed class AddInSessionState
    {
        public const string StateUninitialized = "Uninitialized";
        public const string StateIdle = "Idle";
        public const string StateReady = "Ready";
        public const string StateSuspended = "Suspended";
        public const string StateStopping = "Stopping";

        private const string OpActive = "Active";
        private const string OpCancelRequested = "CancelRequested";

        public sealed class ActiveOperationHandle
        {
            public string OperationId { get; internal set; }
            public string RequestId { get; internal set; }
            public string StartedUtc { get; internal set; }
            public string Status { get; internal set; }
            internal long Generation { get; set; }
            internal string HostSessionId { get; set; }
            internal CancellationTokenSource Cts { get; set; }
        }

        private readonly object _sync = new object();
        private readonly object _sendGate = new object();
        private byte[] _sharedSecret;
        private Func<string, byte[]> _secretResolver;

        private string _state = StateUninitialized;
        private bool _isAuthenticated;
        private bool _serverProofOk;
        private bool _registrationDone;
        private string _clientNonce;
        private string _handshakeContextId;
        private string _bridgeInstanceId;
        private string _currentHostSessionId;
        private PilEndToEndEndpoint _endpoint;
        private ActiveOperationHandle _activeOp;
        private long _generation;

        // Counters (guarded by _sync)
        private int _helloSentCount;
        private int _serverProofVerifiedCount;
        private int _serverProofRejectedCount;
        private int _clientProofComputedCount;
        private int _authResponseSentCount;
        private int _keyDerivationsCount;
        private int _sourceStateSyncPerformedCount;
        private int _sourceStateSyncPassedCount;
        private int _protectedAcceptedCount;
        private int _protectedRejectedCount;
        private int _rejectedNotReadyCount;
        private int _singleFlightBusyCount;
        private int _cancelReceivedCount;
        private int _cancelHandledOnReadThreadCount;
        private int _safeCancelAttemptCount;
        private int _outcomeUnknownCount;
        private int _postLossActionSuppressedCount;
        private int _cancelledSentCount;
        private int _completedSentCount;
        private int _transportLinkNoticeCount;
        private int _protectedLinkEventCount;
        private int _rejectedOpenPostHandshakeCount;
        private bool _everAuthenticated;
        private bool _everReady;

        public string AdapterId { get; }
        public string AdapterInstanceId { get; }

        public string State { get { lock (_sync) return _state; } }
        public bool IsAuthenticated { get { lock (_sync) return _isAuthenticated; } }
        public bool CanAcceptOperations { get { lock (_sync) return _state == StateReady && _currentHostSessionId != null; } }
        public string CurrentHostSessionId { get { lock (_sync) return _currentHostSessionId; } }
        public bool HasSessionKeys { get { lock (_sync) return _endpoint != null; } }
        public string BridgeInstanceId { get { lock (_sync) return _bridgeInstanceId; } }
        public string HandshakeContextId { get { lock (_sync) return _handshakeContextId; } }
        public long SessionGeneration { get { lock (_sync) return _generation; } }
        public bool HasActiveSecret { get { lock (_sync) return _sharedSecret != null && _sharedSecret.Length == 32; } }
        public void SetSecretResolver(Func<string, byte[]> resolver) { lock (_sync) { _secretResolver = resolver; } }

        public string LastHandshakeErrorCode { get; private set; }
        public string LastProtectedRejectCode { get; private set; }
        public string LastLossReason { get; private set; }
        public string LastTransportNoticeWhichLink { get; private set; }
        public string LastTransportNoticeEventKind { get; private set; }
        public bool EverEnteredAuthenticated { get { lock (_sync) return _everAuthenticated; } }
        public bool EverEnteredReady { get { lock (_sync) return _everReady; } }

        public int HelloSentCount { get { lock (_sync) return _helloSentCount; } }
        public int ServerProofVerifiedCount { get { lock (_sync) return _serverProofVerifiedCount; } }
        public int ServerProofRejectedCount { get { lock (_sync) return _serverProofRejectedCount; } }
        public int ClientProofComputedCount { get { lock (_sync) return _clientProofComputedCount; } }
        public int AuthResponseSentCount { get { lock (_sync) return _authResponseSentCount; } }
        public int KeyDerivationsCount { get { lock (_sync) return _keyDerivationsCount; } }
        public int SourceStateSyncPerformedCount { get { lock (_sync) return _sourceStateSyncPerformedCount; } }
        public int SourceStateSyncPassedCount { get { lock (_sync) return _sourceStateSyncPassedCount; } }
        public int ProtectedFrameAcceptedCount { get { lock (_sync) return _protectedAcceptedCount; } }
        public int ProtectedFrameRejectedCount { get { lock (_sync) return _protectedRejectedCount; } }
        public int RejectedNotReadyCommandCount { get { lock (_sync) return _rejectedNotReadyCount; } }
        public int SingleFlightBusyRejectCount { get { lock (_sync) return _singleFlightBusyCount; } }
        public int CancelReceivedCount { get { lock (_sync) return _cancelReceivedCount; } }
        public int CancelHandledOnReadThreadCount { get { lock (_sync) return _cancelHandledOnReadThreadCount; } }
        public int SafeCancelAttemptCount { get { lock (_sync) return _safeCancelAttemptCount; } }
        public int OutcomeUnknownCount { get { lock (_sync) return _outcomeUnknownCount; } }
        public int PostLossActionSuppressedCount { get { lock (_sync) return _postLossActionSuppressedCount; } }
        public int OperationsCancelledSentCount { get { lock (_sync) return _cancelledSentCount; } }
        public int OperationsCompletedSentCount { get { lock (_sync) return _completedSentCount; } }
        public int TransportLinkNoticeReceivedCount { get { lock (_sync) return _transportLinkNoticeCount; } }
        public int ProtectedLinkEventReceivedCount { get { lock (_sync) return _protectedLinkEventCount; } }
        public int RejectedOpenPostHandshakeCount { get { lock (_sync) return _rejectedOpenPostHandshakeCount; } }

        public AddInSessionState(string adapterId, byte[] sharedSecret)
        {
            AdapterId = string.IsNullOrWhiteSpace(adapterId) ? Guid.NewGuid().ToString("D") : adapterId;
            AdapterInstanceId = Guid.NewGuid().ToString("D");
            _sharedSecret = sharedSecret != null ? (byte[])sharedSecret.Clone() : null;
        }

        public void InitializeToIdle()
        {
            lock (_sync)
            {
                if (_state == StateStopping) throw new InvalidOperationException("Session is Stopping.");
                if (_state == StateUninitialized) _state = StateIdle;
            }
        }

        public long BeginPhysicalConnection(string bridgeInstanceId)
        {
            lock (_sync)
            {
                if (_state == StateStopping) return _generation;
                _bridgeInstanceId = bridgeInstanceId;
                _clientNonce = null;
                _handshakeContextId = null;
                _endpoint = null;
                _isAuthenticated = false;
                _serverProofOk = false;
                _registrationDone = false;
                _currentHostSessionId = null;
                _generation++;
                if (_state == StateUninitialized || _state == StateIdle) _state = StateIdle;
                // If previously Suspended, stays Suspended until full new session + sync succeeds (E.2 / D.2 step 8).
                return _generation;
            }
        }

        public PilHelloPayload BuildClientHello()
        {
            lock (_sync)
            {
                _clientNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                _handshakeContextId = Guid.NewGuid().ToString("N");
                return new PilHelloPayload
                {
                    AdapterKind = "solidworks",
                    AdapterInstanceId = AdapterInstanceId,
                    ClientNonce = _clientNonce,
                    AdapterId = AdapterId,
                    BridgeInstanceId = _bridgeInstanceId,
                    ClientVersion = "SolidPilot.Pil.AddIn.G6-1.0"
                };
            }
        }

        public void NoteHelloSentOnWire() { lock (_sync) _helloSentCount++; }

        /// <summary>
        /// F-MIN-01 production gate: verifies ServerProof (strict canonical Base64URL 32B + FixedTimeEquals)
        /// BEFORE ClientProof computation and BEFORE any HKDF key derivation. On failure transitions to Suspended
        /// without creating an endpoint and clears all session bindings.
        /// </summary>
        public bool VerifyServerProofOrReject(PilChallengePayload challenge, out string failureCode)
        {
            EnsureSecretLoaded();
            string cnB64, bridgeId, ctxId;
            byte[] secretSnapshot;
            lock (_sync)
            {
                cnB64 = _clientNonce;
                bridgeId = _bridgeInstanceId;
                ctxId = _handshakeContextId;
                secretSnapshot = _sharedSecret;
            }

            bool ok = false;
            try
            {
                if (secretSnapshot != null && secretSnapshot.Length == 32 && !string.IsNullOrWhiteSpace(cnB64)
                    && challenge != null && string.Equals(challenge.AdapterInstanceId, AdapterInstanceId, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(challenge.ServerNonce) && !string.IsNullOrWhiteSpace(challenge.ServerProof)
                    && !string.IsNullOrWhiteSpace(ctxId))
                {
                    PilCryptoPrimitives.DecodeNonce32(cnB64); // validates 32-byte canonical nonce
                    PilCryptoPrimitives.DecodeNonce32(challenge.ServerNonce);

                    string expectedB64 = PilCryptoPrimitives.ComputeServerProofBase64Url(
                        secretSnapshot, AdapterId, AdapterInstanceId, bridgeId, cnB64, challenge.ServerNonce, ctxId);
                    byte[] expectedBytes = PilCryptoPrimitives.DecodeBase64UrlCanonical(expectedB64);
                    byte[] actualBytes = PilCryptoPrimitives.DecodeBase64UrlCanonical(challenge.ServerProof);
                    ok = expectedBytes != null && actualBytes != null
                        && expectedBytes.Length == 32 && actualBytes.Length == 32
                        && PilCryptoPrimitives.FixedTimeEquals(expectedBytes, actualBytes);
                }
            }
            catch
            {
                ok = false;
            }

            lock (_sync)
            {
                if (ok)
                {
                    _serverProofVerifiedCount++;
                    _serverProofOk = true;
                    failureCode = null;
                    return true;
                }

                _serverProofRejectedCount++;
                _serverProofOk = false;
                LastHandshakeErrorCode = PilErrorCodes.AuthFailed;
                failureCode = PilErrorCodes.AuthFailed;
                EnterSuspendedUnsafe("ServerProofRejected");
                return false;
            }
        }

        public string ComputeVerifiedClientProof(string serverNonceB64)
        {
            lock (_sync)
            {
                if (!_serverProofOk || string.IsNullOrWhiteSpace(_clientNonce) || _state == StateStopping)
                    throw new InvalidOperationException("ClientProof cannot be computed before ServerProof verification.");
                string proof = PilCryptoPrimitives.ComputeClientProofBase64Url(
                    _sharedSecret, AdapterId, AdapterInstanceId, _bridgeInstanceId, _clientNonce, serverNonceB64, _handshakeContextId);
                _clientProofComputedCount++;
                return proof;
            }
        }

        public void NoteAuthResponseSentOnWire() { lock (_sync) _authResponseSentCount++; }

        public bool CompleteHandshakeAuthResult(PilAuthResultPayload result, string serverNonceB64)
        {
            lock (_sync)
            {
                if (_state == StateStopping) return false;
                if (!_serverProofOk || _endpoint != null || result == null || !result.Success)
                {
                    LastHandshakeErrorCode = result != null && !string.IsNullOrWhiteSpace(result.ErrorCode) ? result.ErrorCode : PilErrorCodes.AuthFailed;
                    EnterSuspendedUnsafe("AuthResultNotAccepted");
                    return false;
                }

                try
                {
                    byte[] cn = PilCryptoPrimitives.DecodeNonce32(_clientNonce);
                    byte[] sn = PilCryptoPrimitives.DecodeNonce32(serverNonceB64);
                    byte[] h2a, a2h;
                    PilCryptoPrimitives.DeriveDirectionalSessionKeys(
                        _sharedSecret, cn, sn, AdapterId, AdapterInstanceId, _bridgeInstanceId, _handshakeContextId, out h2a, out a2h);
                    _endpoint = PilEndToEndEndpoint.CreateForAddIn(h2a, a2h);
                    _keyDerivationsCount++;
                    _isAuthenticated = true;
                    _everAuthenticated = true;
                    LastHandshakeErrorCode = null;
                    return true;
                }
                catch
                {
                    LastHandshakeErrorCode = PilErrorCodes.AuthFailed;
                    EnterSuspendedUnsafe("KeyDerivationFailed");
                    return false;
                }
            }
        }

        public bool CanAttemptSourceStateSync(string hostSessionId, string adapterInstanceIdFromResult)
        {
            lock (_sync)
            {
                return _endpoint != null && _isAuthenticated && !_registrationDone && _state != StateStopping
                    && !string.IsNullOrWhiteSpace(hostSessionId)
                    && string.Equals(adapterInstanceIdFromResult, AdapterInstanceId, StringComparison.Ordinal);
            }
        }

        public void NoteSourceStateSyncOutcome(bool passed)
        {
            lock (_sync)
            {
                _sourceStateSyncPerformedCount++;
                if (passed) _sourceStateSyncPassedCount++;
            }
        }

        public bool CompleteRegistrationToReady(string hostSessionId, long expectedConnectionGeneration)
        {
            lock (_sync)
            {
                if (_state == StateStopping || _registrationDone || _endpoint == null || !_isAuthenticated)
                    return false;
                if (expectedConnectionGeneration != _generation || string.IsNullOrWhiteSpace(hostSessionId))
                    return false;

                _currentHostSessionId = hostSessionId;
                _state = StateReady;
                _registrationDone = true;
                _everReady = true;
                return true;
            }
        }

        public byte[] CreateProtectedDtoBytes<T>(string messageType, string requestId, T dto) where T : class
        {
            string json = PilEndToEndEndpoint.SerializeInnerDto(dto);
            lock (_sendGate)
            {
                PilEndToEndEndpoint ep;
                lock (_sync) { ep = _endpoint; }
                if (ep == null) throw new InvalidOperationException("No active session keys for protected frame.");
                string opId = PilEndToEndEndpoint.ExtractOperationId(json);
                PilProtectedFrame frame = ep.CreateProtectedFrame(messageType, requestId, opId, json);
                return PilProtectedFrameCodec.Encode(frame);
            }
        }

        public IpcEnvelope VerifyInboundProtected(byte[] rawBytes, out string errorCode)
        {
            lock (_sync)
            {
                if (_endpoint == null)
                {
                    errorCode = PilErrorCodes.PreAuthRequired;
                    return null;
                }

                PilProtectedFrame pf;
                try { pf = PilProtectedFrameCodec.Decode(rawBytes); }
                catch
                {
                    _protectedRejectedCount++;
                    LastProtectedRejectCode = PilErrorCodes.InvalidPayload;
                    errorCode = PilErrorCodes.InvalidPayload;
                    return null;
                }

                PilInboundVerificationResult vr = _endpoint.VerifyInboundFrame(pf);
                if (!vr.Accepted)
                {
                    _protectedRejectedCount++;
                    LastProtectedRejectCode = vr.ErrorCode;
                    errorCode = vr.ErrorCode;
                    return null;
                }

                _protectedAcceptedCount++;
                errorCode = null;
                return new IpcEnvelope
                {
                    ProtocolVersion = PilProtocol.ProtocolVersion,
                    MessageId = vr.MessageId,
                    MessageType = vr.MessageType,
                    RequestId = vr.RequestId,
                    Payload = vr.Payload
                };
            }
        }

        public bool TryStartOperation(string operationId, string requestId, out ActiveOperationHandle handle, out string rejectCode)
        {
            lock (_sync)
            {
                handle = null;
                rejectCode = null;
                if (_state != StateReady || _currentHostSessionId == null || _endpoint == null)
                {
                    _rejectedNotReadyCount++;
                    rejectCode = PilErrorCodes.AdapterNotReady;
                    return false;
                }
                if (_activeOp != null)
                {
                    _singleFlightBusyCount++;
                    rejectCode = PilErrorCodes.OperationBusy;
                    return false;
                }

                var h = new ActiveOperationHandle
                {
                    OperationId = operationId,
                    RequestId = requestId,
                    StartedUtc = DateTime.UtcNow.ToString("O"),
                    Status = OpActive,
                    Generation = _generation,
                    HostSessionId = _currentHostSessionId,
                    Cts = new CancellationTokenSource()
                };
                _activeOp = h;
                handle = h;
                return true;
            }
        }

        /// <summary>
        /// Called directly on pipe read thread for PilCancelOperation (outside any work queue).
        /// </summary>
        public bool HandleCancelOperationOnReadThread(string operationId, string reason)
        {
            lock (_sync)
            {
                _cancelReceivedCount++;
                if (_activeOp == null || !string.Equals(_activeOp.OperationId, operationId, StringComparison.Ordinal))
                    return false;

                _cancelHandledOnReadThreadCount++;
                if (_activeOp.Status == OpActive) _activeOp.Status = OpCancelRequested;
                try { _activeOp.Cts.Cancel(); } catch { }
                return true;
            }
        }

        public bool IsHandleSessionCurrent(ActiveOperationHandle h, long connGeneration, bool connUsable)
        {
            lock (_sync)
            {
                return connUsable && h != null && _state == StateReady && _endpoint != null
                    && h.Generation == _generation && connGeneration == _generation
                    && string.Equals(h.HostSessionId, _currentHostSessionId, StringComparison.Ordinal);
            }
        }

        public bool TrySetOperationTerminalStatus(ActiveOperationHandle h, string targetStatus)
        {
            if (!PilOperationStatuses.IsTerminal(targetStatus)) return false;
            lock (_sync)
            {
                if (h == null || PilOperationStatuses.IsTerminal(h.Status)) return false;
                h.Status = targetStatus;
                return true;
            }
        }

        public void ClearActiveOperation(ActiveOperationHandle h)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeOp, h)) _activeOp = null;
            }
        }

        public void NoteCancelledResponseSent() { lock (_sync) _cancelledSentCount++; }
        public void NoteCompletedResponseSent() { lock (_sync) _completedSentCount++; }

        public void NotePostLossActionSuppressed()
        {
            lock (_sync)
            {
                _postLossActionSuppressedCount++;
                _outcomeUnknownCount++;
            }
        }

        public void NoteTransportLinkNotice(string whichLink, string eventKind)
        {
            lock (_sync)
            {
                _transportLinkNoticeCount++;
                LastTransportNoticeWhichLink = whichLink;
                LastTransportNoticeEventKind = eventKind;
            }
        }

        public void NoteProtectedLinkEvent() { lock (_sync) _protectedLinkEventCount++; }
        public void NoteRejectedOpenPostHandshake() { lock (_sync) _rejectedOpenPostHandshakeCount++; }

        /// <summary>
        /// Resolves secret from the configured secret store when session holds none yet (e.g. after process restart).
        /// Store IO runs outside _sync lock. Failure leaves _sharedSecret null (Fail-Closed).
        /// </summary>
        private void EnsureSecretLoaded()
        {
            Func<string, byte[]> resolver;
            lock (_sync)
            {
                if (_sharedSecret != null && _sharedSecret.Length == 32) return;
                resolver = _secretResolver;
            }
            if (resolver == null) return;
            byte[] loaded = null;
            try { loaded = resolver(AdapterId); } catch { loaded = null; }
            lock (_sync)
            {
                if (_sharedSecret == null && loaded != null && loaded.Length == 32)
                    _sharedSecret = (byte[])loaded.Clone();
            }
        }

        /// <summary>
        /// Installs the newly provisioned 32-byte secret AFTER local store verification and server Complete(Paired).
        /// Invalidates any previous keys/session/sequence state and NEVER marks session Ready — Ready requires a fresh D.1.6 handshake.
        /// </summary>
        public void SetProvisionedSecret(byte[] secret32)
        {
            if (secret32 == null || secret32.Length != 32) throw new ArgumentException("Secret must be 32 bytes.", nameof(secret32));
            lock (_sync)
            {
                if (_state == StateStopping) throw new InvalidOperationException("Session is Stopping.");
                if (_sharedSecret != null) Array.Clear(_sharedSecret, 0, _sharedSecret.Length);
                _sharedSecret = (byte[])secret32.Clone();
                _endpoint = null;
                _isAuthenticated = false;
                _serverProofOk = false;
                _registrationDone = false;
                _currentHostSessionId = null;
                _clientNonce = null;
                _handshakeContextId = null;
                _generation++;
                if (_state == StateSuspended) _state = StateIdle;
            }
        }

        /// <summary>
        /// Best-effort local secret removal (e.g. local revoke cleanup). Never restores Ready — moves Ready to Suspended.
        /// </summary>
        public void ClearSharedSecretLocal()
        {
            lock (_sync)
            {
                if (_sharedSecret != null) Array.Clear(_sharedSecret, 0, _sharedSecret.Length);
                _sharedSecret = null;
                _endpoint = null;
                _isAuthenticated = false;
                _serverProofOk = false;
                _registrationDone = false;
                _currentHostSessionId = null;
                _generation++;
                if (_state == StateReady) _state = StateSuspended;
            }
        }

        public void EnterSuspended(string reason)
        {
            lock (_sync) { EnterSuspendedUnsafe(reason); }
        }

        private void EnterSuspendedUnsafe(string reason)
        {
            if (_state == StateStopping) return;
            if (_state == StateSuspended) return; // idempotent until a full new session reaches Ready

            ActiveOperationHandle active = _activeOp;
            _activeOp = null;
            _state = StateSuspended;
            _isAuthenticated = false;       // old session is never reusable as an authenticated session
            _currentHostSessionId = null;   // mandatory HostSessionId reset
            _endpoint = null;               // drop session keys reference
            _serverProofOk = false;
            _generation++;                  // invalidate in-flight worker generation
            LastLossReason = reason;

            if (active != null)
            {
                _safeCancelAttemptCount++;
                _outcomeUnknownCount++;
            }

            if (active != null)
            {
                try { active.Cts.Cancel(); } catch { }
            }
        }

        public void BeginStopping()
        {
            ActiveOperationHandle active = null;
            lock (_sync)
            {
                if (_state == StateStopping) return;
                _state = StateStopping;
                _isAuthenticated = false;
                _currentHostSessionId = null;
                _endpoint = null;
                _serverProofOk = false;
                active = _activeOp;
                _activeOp = null;
            }
            if (active != null) { try { active.Cts.Cancel(); } catch { } }
        }
    }
}
