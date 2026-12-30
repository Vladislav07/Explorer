using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;
using SolidPilot.Core.Integration;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// Explicit user consent gate for initiating Pairing. Invoked ONLY when the user initiates Pairing via Host
    /// with the concrete target AddIn instance (AdapterId AND AdapterInstanceId). Null provider or false => Fail-Closed.
    /// </summary>
    public interface IUserPairingConsent
    {
        Task<bool> ConfirmPairingAsync(string adapterId, string adapterInstanceId, CancellationToken cancellationToken);
    }

    public sealed class PilProvisioningServerOptions
    {
        /// <summary>Expected client process image file name on the provisioning pipe (production: SLDWORKS.exe).</summary>
        public string ExpectedClientProcessName { get; set; } = "SLDWORKS.exe";

        /// <summary>Optional expected exact client PID (must match GetNamedPipeClientProcessId if specified).</summary>
        public int? ExpectedClientProcessId { get; set; }

        /// <summary>Overall bound for accepting and completing one provisioning exchange (default 30 s, capped 120 s).</summary>
        public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromSeconds(30);
    }

    /// <summary>Safe outcome of Pairing — never contains secret bytes or grant token.</summary>
    public sealed class PairingOperationResult
    {
        public bool Success { get; set; }
        public string Status { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string PairingId { get; set; }
    }

    /// <summary>Safe outcome of Revoke — Secret deletion failure never clears Revoked.</summary>
    public sealed class RevokeOperationResult
    {
        public bool Success { get; set; }
        public bool RevokedPersisted { get; set; }
        public bool HostSecretDeleted { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// IPairingConsentProvider for PilBridgeSession non-Test (UserApproved) mode.
    /// Grants UserApproved ONLY for an AdapterId with persisted Status == Active in PilAdapters and not blocked in memory.
    /// Never grants TestOnly and never returns true on DB error (Fail-Closed).
    /// </summary>
    public sealed class PilPairingSessionConsentProvider : IPairingConsentProvider
    {
        private readonly IAdapterRegistryRepository _registry;
        private readonly Func<string, bool> _isInMemoryRevoked;

        public PilPairingSessionConsentProvider(IAdapterRegistryRepository registry, Func<string, bool> isInMemoryRevoked = null)
        {
            _registry = registry;
            _isInMemoryRevoked = isInMemoryRevoked;
        }

        public bool HasExplicitConsent(string adapterId, string consentMode)
        {
            if (!string.Equals(consentMode, PilPairingConsentModes.UserApproved, StringComparison.Ordinal)) return false;
            if (string.IsNullOrWhiteSpace(adapterId)) return false;
            try
            {
                if (_isInMemoryRevoked != null && _isInMemoryRevoked(adapterId)) return false;
                if (_registry == null) return false;
                PilAdapterRecord rec = _registry.GetAdapterAsync(adapterId, CancellationToken.None).GetAwaiter().GetResult();
                return rec != null && string.Equals(rec.Status, PilAdapterStatuses.Active, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Host-side Pairing/provisioning coordinator (P-1 baseline + OQ-V1-04, P-4).
    /// - Initiated only via explicit user action on Host (BeginPairingAsync) with an explicit IUserPairingConsent provider.
    /// - Provisioning uses its own local Named Pipe with CurrentUserOnly ACL — NEVER Bridge, T1, T2 or PilAuthResponse.
    /// - PairingGrant (256 bits, TTL 300 s, bound to AdapterId and AdapterInstanceId) lives in this channel only, hash-stored,
    ///   atomic one-time redemption; wire PairingGrant on T1/T2 remains rejected (D.1.6 unchanged).
    /// - Host and AddIn store separate copies of one 32-byte AdapterSecret in separate CM records via stores.
    /// - Any incomplete save / timeout / DB failure is Fail-Closed (row never left Active, partial CM writes cleaned best-effort).
    /// - Revoke persists Revoked in PilAdapters (and memory block) BEFORE best-effort secret deletion and never restores Active.
    /// </summary>
    public sealed class PilProvisioningCoordinator : IDisposable
    {
        private const string PairingSaveTimeoutCapMessage = "Provisioning exchange timed out or was cancelled.";

        private readonly IAdapterRegistryRepository _registry;
        private readonly ISecretStore32 _hostSecretStore;
        private readonly IUserPairingConsent _userConsent;
        private readonly Func<DateTimeOffset> _clock;
        private readonly GrantVault _grants;
        private readonly ConcurrentDictionary<string, byte> _inMemoryRevoked = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();

        public PilProvisioningCoordinator(
            IAdapterRegistryRepository registry,
            ISecretStore32 hostSecretStore,
            IUserPairingConsent userConsent,
            Func<DateTimeOffset> clock = null)
        {
            _registry = registry;
            _hostSecretStore = hostSecretStore;
            _userConsent = userConsent;
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _grants = new GrantVault(_clock);
        }

        public bool IsInMemoryRevoked(string adapterId)
        {
            return !string.IsNullOrEmpty(adapterId) && _inMemoryRevoked.ContainsKey(adapterId);
        }

        public IPairingConsentProvider CreateSessionConsentProvider()
        {
            return new PilPairingSessionConsentProvider(_registry, IsInMemoryRevoked);
        }

        public async Task<PairingOperationResult> BeginPairingAsync(
            string adapterId,
            string adapterInstanceId,
            string provisioningPipeName,
            PilProvisioningServerOptions options = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            options = options ?? new PilProvisioningServerOptions();
            PairingOperationResult precheckFail = await ValidateAndConfirmConsentAsync(adapterId, adapterInstanceId, provisioningPipeName, cancellationToken).ConfigureAwait(false);
            if (precheckFail != null) return precheckFail;

            TimeSpan timeout = ResolveTimeout(options);
            try
            {
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token))
                {
                    linkedCts.CancelAfter(timeout);
                    string existingCreated = await DisableExistingTrustForRePairingAsync(adapterId, linkedCts.Token).ConfigureAwait(false);

                    using (var server = new NamedPipeServerStream(
                        provisioningPipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                    using (linkedCts.Token.Register(delegate { try { server.Dispose(); } catch { } }))
                    {
                        await server.WaitForConnectionAsync(linkedCts.Token).ConfigureAwait(false);
                        return await RunConnectedExchangeCoreAsync(
                            server, adapterId, adapterInstanceId, options, null, null, false, existingCreated, cancellationToken, linkedCts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await CleanupAfterFailureAsync(adapterId, false).ConfigureAwait(false);
                TryLog("pairing_timeout", "OperationTimeout");
                return Fail(PilErrorCodes.OperationTimeout, PairingSaveTimeoutCapMessage, null);
            }
            catch (Exception ex)
            {
                await CleanupAfterFailureAsync(adapterId, false).ConfigureAwait(false);
                TryLog("pairing_failed", ex.GetType().Name);
                return Fail("StorageUnavailable", "Provisioning failed closed (" + ex.GetType().Name + ").", null);
            }
        }

        /// <summary>
        /// P-4.1 entry point for an ALREADY connected, OS-PID-verified and HELD OPEN local candidate Named Pipe stream.
        /// Runs the EXACT same centralized provisioning/grant/store logic as BeginPairingAsync (no parallel implementation):
        /// - requires non-null IUserPairingConsent and positive confirmation;
        /// - requires expectedClientPidFromOs (OS PID observed at discovery) to match current OS client PID of this pipe;
        /// - re-verifies OS PID/image and invokes preSecretIdentityRecheckAsync immediately before writing AdapterSecret;
        /// - skips at most a few trailing CandidateHeartbeat frames left in flight before CandidateApproved;
        /// - does NOT dispose connectedServerStream (caller owns lifetime) so Abort frames reach a live peer.
        /// </summary>
        public async Task<PairingOperationResult> BeginPairingOnConnectedStreamAsync(
            string adapterId,
            string adapterInstanceId,
            NamedPipeServerStream connectedServerStream,
            int expectedClientPidFromOs,
            PilProvisioningServerOptions options = null,
            Func<CancellationToken, Task<bool>> preSecretIdentityRecheckAsync = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            options = options ?? new PilProvisioningServerOptions();
            if (connectedServerStream == null || expectedClientPidFromOs <= 0)
                return Fail("InvalidPayload", "Connected server stream or verified client PID missing (Fail-Closed).", null);

            PairingOperationResult precheckFail = await ValidateAndConfirmConsentAsync(adapterId, adapterInstanceId, null, cancellationToken).ConfigureAwait(false);
            if (precheckFail != null) return precheckFail;

            try
            {
                if (!connectedServerStream.IsConnected)
                    return Fail("PairingTransportClosed", "Candidate stream is already disconnected (Fail-Closed).", null);
            }
            catch
            {
                return Fail("PairingTransportClosed", "Candidate stream state could not be verified (Fail-Closed).", null);
            }

            try
            {
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token))
                {
                    string existingCreated = await DisableExistingTrustForRePairingAsync(adapterId, linkedCts.Token).ConfigureAwait(false);
                    PairingOperationResult r = await RunConnectedExchangeCoreAsync(
                        connectedServerStream, adapterId, adapterInstanceId, options, expectedClientPidFromOs,
                        preSecretIdentityRecheckAsync, true, existingCreated, cancellationToken, linkedCts.Token).ConfigureAwait(false);
                    return r;
                }
            }
            catch (OperationCanceledException)
            {
                await CleanupAfterFailureAsync(adapterId, false).ConfigureAwait(false);
                TryLog("pairing_timeout", "OperationTimeout");
                return Fail(PilErrorCodes.OperationTimeout, PairingSaveTimeoutCapMessage, null);
            }
            catch (Exception ex)
            {
                await CleanupAfterFailureAsync(adapterId, false).ConfigureAwait(false);
                TryLog("pairing_failed", ex.GetType().Name);
                return Fail("StorageUnavailable", "Provisioning failed closed (" + ex.GetType().Name + ").", null);
            }
        }

        private static TimeSpan ResolveTimeout(PilProvisioningServerOptions options)
        {
            return options.ExchangeTimeout > TimeSpan.Zero && options.ExchangeTimeout < TimeSpan.FromSeconds(120)
                ? options.ExchangeTimeout
                : TimeSpan.FromSeconds(30);
        }

        private async Task<PairingOperationResult> ValidateAndConfirmConsentAsync(
            string adapterId, string adapterInstanceId, string provisioningPipeNameOrNull, CancellationToken cancellationToken)
        {
            try
            {
                PilProvisioningPipeNames.RequireCanonicalGuid(adapterId, "adapterId");
                PilProvisioningPipeNames.RequireCanonicalGuid(adapterInstanceId, "adapterInstanceId");
                if (provisioningPipeNameOrNull != null)
                    PilProvisioningPipeNames.ValidatePipeNameForProvisioning(provisioningPipeNameOrNull);
            }
            catch (Exception)
            {
                return Fail("InvalidPayload", "Invalid adapter identifiers or provisioning pipe name.", null);
            }

            if (_registry == null || _hostSecretStore == null)
                return Fail("StorageUnavailable", "Persistent registry or Host secret store is unavailable (Fail-Closed).", null);

            if (_userConsent == null)
                return Fail(PilIntegrationErrorCodes.PairingConsentDenied, "Explicit user consent provider is not configured (Fail-Closed).", null);

            bool approved;
            try
            {
                approved = await _userConsent.ConfirmPairingAsync(adapterId, adapterInstanceId, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                approved = false;
            }
            if (!approved)
            {
                TryLog("pairing_consent_denied", "ConsentDenied");
                return Fail(PilIntegrationErrorCodes.PairingConsentDenied, "Explicit user confirmation was not given for this AddIn instance.", null);
            }
            return null;
        }

        private async Task<string> DisableExistingTrustForRePairingAsync(string adapterId, CancellationToken ct)
        {
            PilAdapterRecord existing = await _registry.GetAdapterAsync(adapterId, ct).ConfigureAwait(false);
            string existingCreated = existing != null ? existing.CreatedUtc : null;
            if (existing != null && !string.Equals(existing.Status, PilAdapterStatuses.Revoked, StringComparison.Ordinal))
            {
                await _registry.SetAdapterStatusAsync(adapterId, PilAdapterStatuses.Revoked, ct).ConfigureAwait(false);
            }
            return existingCreated;
        }

        /// <summary>
        /// Centralized P-4 provisioning exchange on an already connected local server pipe stream.
        /// Caller retains pipe lifetime; Abort frames are written while stream is still open.
        /// </summary>
        private async Task<PairingOperationResult> RunConnectedExchangeCoreAsync(
            NamedPipeServerStream server,
            string adapterId,
            string adapterInstanceId,
            PilProvisioningServerOptions options,
            int? expectedClientPidFromOs,
            Func<CancellationToken, Task<bool>> preSecretIdentityRecheckAsync,
            bool skipLeadingHeartbeats,
            string existingCreated,
            CancellationToken cancellationToken,
            CancellationToken? exchangeTokenOverride = null)
        {
            string sessionId = null;
            string grantToken = null;
            bool hostSecretWritten = false;
            byte[] secret = null;
            TimeSpan timeout = ResolveTimeout(options);

            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, exchangeTokenOverride ?? cancellationToken))
            {
                linkedCts.CancelAfter(timeout);
                try
                {
                    string clientCheckCode;
                    if (!VerifyClientProcess(server, options, out clientCheckCode))
                    {
                        // Untrusted client process gets immediate pipe close with ZERO bytes written (no Abort payload, grant or secret).
                        TryLog("pairing_client_process_rejected", clientCheckCode);
                        return Fail(clientCheckCode, "Provisioning client process verification failed (Fail-Closed).", sessionId);
                    }

                    int initialPid = TryGetClientPid(server);
                    if (expectedClientPidFromOs.HasValue && initialPid != expectedClientPidFromOs.Value)
                    {
                        TryLog("pairing_client_pid_binding_failed", "PidMismatch");
                        return Fail(PilErrorCodes.PermissionDenied, "Connected client PID differs from OS-verified candidate PID (Fail-Closed).", sessionId);
                    }

                    // 1) ClientHello — verify exact AdapterId and AdapterInstanceId before issuing grant.
                    PilProvisioningEnvelope hello;
                    if (skipLeadingHeartbeats)
                    {
                        hello = await ReadClientHelloSkippingHeartbeatsAsync(server, linkedCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        hello = await PilProvisioningCodec.ReadAsync(server, linkedCts.Token).ConfigureAwait(false);
                    }
                    if (hello == null) throw new ProvisionAbortException("PairingTransportClosed");
                    if (!string.Equals(hello.MessageKind, PilProvisioningMessageKinds.ClientHello, StringComparison.Ordinal))
                        throw new ProvisionAbortException("InvalidPayload");
                    if (!string.Equals(hello.AdapterId, adapterId, StringComparison.Ordinal)
                        || !string.Equals(hello.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal))
                        throw new ProvisionAbortException("AdapterInstanceMismatch");

                    sessionId = hello.SessionId;
                    // Issue fresh one-time PairingGrant bound to (AdapterId, AdapterInstanceId, SessionId) ONLY now.
                    grantToken = _grants.CreateGrant(adapterId, adapterInstanceId, sessionId);

                    string serverNonce = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                    await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                    {
                        Version = PilProvisioningCodec.ProtocolVersion,
                        MessageKind = PilProvisioningMessageKinds.ServerChallenge,
                        SessionId = sessionId,
                        AdapterId = adapterId,
                        AdapterInstanceId = adapterInstanceId,
                        GrantToken = grantToken,
                        ServerNonce = serverNonce
                    }, linkedCts.Token).ConfigureAwait(false);

                    // 2) ClientGrant — one-time atomic redemption in THIS local provisioning session only.
                    PilProvisioningEnvelope grantMsg = await PilProvisioningCodec.ReadAsync(server, linkedCts.Token).ConfigureAwait(false);
                    if (grantMsg == null) throw new ProvisionAbortException("PairingTransportClosed");
                    if (!string.Equals(grantMsg.MessageKind, PilProvisioningMessageKinds.ClientGrant, StringComparison.Ordinal))
                        throw new ProvisionAbortException("InvalidPayload");
                    RequireIds(grantMsg, sessionId, adapterId, adapterInstanceId);
                    if (!string.Equals(grantMsg.ServerNonce, serverNonce, StringComparison.Ordinal))
                        throw new ProvisionAbortException(PilErrorCodes.PairingGrantInvalid);

                    try
                    {
                        _grants.Redeem(grantMsg.GrantToken, adapterId, adapterInstanceId, sessionId);
                    }
                    catch (PilIntegrationException pex) when (pex.Code == PilErrorCodes.PairingGrantInvalid || pex.Code == PilErrorCodes.PairingGrantExpired)
                    {
                        throw new ProvisionAbortException(pex.Code);
                    }

                    // 2b) P-4.1 mandatory identity re-verification IMMEDIATELY BEFORE secret persistence & delivery:
                    // OS client PID of this live pipe + expected PID from OS at discovery + caller's live candidate check.
                    int preSecretPid = TryGetClientPid(server);
                    if (preSecretPid <= 0 || preSecretPid != initialPid
                        || (expectedClientPidFromOs.HasValue && preSecretPid != expectedClientPidFromOs.Value))
                    {
                        throw new ProvisionAbortException("CandidateIdentityChanged");
                    }
                    if (preSecretIdentityRecheckAsync != null)
                    {
                        bool stillSameCandidate;
                        try { stillSameCandidate = await preSecretIdentityRecheckAsync(linkedCts.Token).ConfigureAwait(false); }
                        catch { stillSameCandidate = false; }
                        if (!stillSameCandidate) throw new ProvisionAbortException("CandidateIdentityChanged");
                    }

                    // 3) Host generates 32-byte AdapterSecret (CSPRNG) and persists/verifies its own CM record FIRST.
                    secret = PilTestSecretFixture.GenerateRandomSecret32();
                    bool hostSaved;
                    try { hostSaved = await SecretStoreSync.SaveAndVerifyAsync(_hostSecretStore, adapterId, secret, linkedCts.Token).ConfigureAwait(false); }
                    catch { hostSaved = false; }
                    if (!hostSaved) throw new ProvisionAbortException("StorageUnavailable");
                    hostSecretWritten = true;

                    await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                    {
                        Version = PilProvisioningCodec.ProtocolVersion,
                        MessageKind = PilProvisioningMessageKinds.DeliverSecret,
                        SessionId = sessionId,
                        AdapterId = adapterId,
                        AdapterInstanceId = adapterInstanceId,
                        SecretB64Url = PilCryptoPrimitives.EncodeBase64Url(secret)
                    }, linkedCts.Token).ConfigureAwait(false);

                    // 4) AddIn acknowledges verified local save.
                    PilProvisioningEnvelope ack = await PilProvisioningCodec.ReadAsync(server, linkedCts.Token).ConfigureAwait(false);
                    if (ack == null) throw new ProvisionAbortException("StorageUnavailable");
                    if (!string.Equals(ack.MessageKind, PilProvisioningMessageKinds.ClientSecretAck, StringComparison.Ordinal))
                        throw new ProvisionAbortException("InvalidPayload");
                    RequireIds(ack, sessionId, adapterId, adapterInstanceId);
                    if (!ack.Saved || string.IsNullOrWhiteSpace(ack.SecretSha256B64Url)
                        || !string.Equals(ack.SecretSha256B64Url, PilProvisioningCodec.ComputeSha256B64Url(secret), StringComparison.Ordinal))
                        throw new ProvisionAbortException("StorageUnavailable");

                    // 5) Only after BOTH copies verified: persist Active in PilAdapters and verify read-back.
                    await _registry.SaveAdapterAsync(new PilAdapterRecord
                    {
                        AdapterId = adapterId,
                        AdapterKind = "solidworks",
                        Status = PilAdapterStatuses.Active,
                        CreatedUtc = existingCreated,
                        UpdatedUtc = null
                    }, linkedCts.Token).ConfigureAwait(false);

                    PilAdapterRecord check = await _registry.GetAdapterAsync(adapterId, linkedCts.Token).ConfigureAwait(false);
                    if (check == null || !string.Equals(check.Status, PilAdapterStatuses.Active, StringComparison.Ordinal))
                        throw new ProvisionAbortException("StorageUnavailable");

                    await PilProvisioningCodec.WriteAsync(server, new PilProvisioningEnvelope
                    {
                        Version = PilProvisioningCodec.ProtocolVersion,
                        MessageKind = PilProvisioningMessageKinds.Complete,
                        SessionId = sessionId,
                        AdapterId = adapterId,
                        AdapterInstanceId = adapterInstanceId,
                        Status = PilProvisioningMessageKinds.StatusPaired
                    }, linkedCts.Token).ConfigureAwait(false);
                    await Task.Delay(50).ConfigureAwait(false); // drain grace before closing pipe so client reads Complete first

                    _inMemoryRevoked.TryRemove(adapterId, out _);
                    TryLog("pairing_completed", "Paired");

                    return new PairingOperationResult
                    {
                        Success = true,
                        Status = PilProvisioningMessageKinds.StatusPaired,
                        ErrorCode = null,
                        Message = "Pairing provisioning completed locally. AddIn reaches Ready only after D.1.6 E2E handshake.",
                        PairingId = sessionId
                    };
                }
                catch (ProvisionAbortException abort)
                {
                    await TryWriteAbortOnStreamAsync(server, sessionId ?? Guid.NewGuid().ToString("D"), adapterId, adapterInstanceId, abort.Code).ConfigureAwait(false);
                    await Task.Delay(30).ConfigureAwait(false);
                    await CleanupAfterFailureAsync(adapterId, hostSecretWritten).ConfigureAwait(false);
                    TryLog("pairing_failed", abort.Code);
                    return Fail(abort.Code, "Pairing failed closed (" + abort.Code + ").", sessionId);
                }
                catch (OperationCanceledException)
                {
                    await TryWriteAbortOnStreamAsync(server, sessionId ?? Guid.NewGuid().ToString("D"), adapterId, adapterInstanceId, "OperationTimeout").ConfigureAwait(false);
                    await Task.Delay(30).ConfigureAwait(false);
                    await CleanupAfterFailureAsync(adapterId, hostSecretWritten).ConfigureAwait(false);
                    TryLog("pairing_timeout", "OperationTimeout");
                    return Fail(PilErrorCodes.OperationTimeout, PairingSaveTimeoutCapMessage, sessionId);
                }
                catch (Exception ex)
                {
                    await TryWriteAbortOnStreamAsync(server, sessionId ?? Guid.NewGuid().ToString("D"), adapterId, adapterInstanceId, "StorageUnavailable").ConfigureAwait(false);
                    await Task.Delay(30).ConfigureAwait(false);
                    await CleanupAfterFailureAsync(adapterId, hostSecretWritten).ConfigureAwait(false);
                    TryLog("pairing_failed", ex.GetType().Name);
                    return Fail("StorageUnavailable", "Provisioning failed closed (" + ex.GetType().Name + ").", sessionId);
                }
            finally
            {
                // Revoke any UNREDEEMED grant of this session immediately so it can never be replayed into another pipe session.
                if (sessionId != null) _grants.InvalidateSession(sessionId);
                if (secret != null) Array.Clear(secret, 0, secret.Length);
                grantToken = null;
            }
        }
        }

        private static async Task<PilProvisioningEnvelope> ReadClientHelloSkippingHeartbeatsAsync(Stream stream, CancellationToken token)
        {
            int skipped = 0;
            while (true)
            {
                byte[] raw = await IpcFraming.ReadFrameAsync(stream, token).ConfigureAwait(false);
                if (raw == null) return null;
                try
                {
                    PilProvisioningEnvelope prov = PilProvisioningCodec.Decode(raw);
                    if (string.Equals(prov.MessageKind, PilProvisioningMessageKinds.ClientHello, StringComparison.Ordinal)) return prov;
                    return prov;
                }
                catch (InvalidDataException)
                {
                    // Not a provisioning frame — allow only trailing CandidateHeartbeat frames during handoff.
                }
                try
                {
                    PairingCandidateEnvelope cand = PairingCandidateCodec.Decode(raw);
                    if (string.Equals(cand.Kind, PairingCandidateMessageKinds.CandidateHeartbeat, StringComparison.Ordinal)
                        && ++skipped <= 8)
                        continue;
                }
                catch (InvalidDataException)
                {
                }
                throw new ProvisionAbortException("InvalidPayload");
            }
        }

        /// <summary>
        /// Revokes trust: memory block + persisted Revoked are set BEFORE best-effort Host CM secret deletion.
        /// Failure to delete a CM secret never clears Revoked; integration stays unavailable (Fail-Closed).
        /// </summary>
        public async Task<RevokeOperationResult> RevokePairingAsync(string adapterId, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(adapterId))
                return new RevokeOperationResult { Success = false, RevokedPersisted = false, HostSecretDeleted = false, ErrorCode = "InvalidPayload", Message = "AdapterId is empty." };

            _inMemoryRevoked[adapterId] = 1;

            bool persisted = false;
            if (_registry != null)
            {
                try
                {
                    bool updated = await _registry.SetAdapterStatusAsync(adapterId, PilAdapterStatuses.Revoked, cancellationToken).ConfigureAwait(false);
                    if (!updated)
                    {
                        await _registry.SaveAdapterAsync(new PilAdapterRecord
                        {
                            AdapterId = adapterId,
                            AdapterKind = "solidworks",
                            Status = PilAdapterStatuses.Revoked
                        }, cancellationToken).ConfigureAwait(false);
                    }
                    PilAdapterRecord row = await _registry.GetAdapterAsync(adapterId, cancellationToken).ConfigureAwait(false);
                    persisted = row != null && string.Equals(row.Status, PilAdapterStatuses.Revoked, StringComparison.Ordinal);
                }
                catch
                {
                    persisted = false;
                }
            }

            bool hostDeleted = false;
            if (_hostSecretStore != null)
            {
                try { hostDeleted = await _hostSecretStore.DeleteSecretAsync(adapterId, cancellationToken).ConfigureAwait(false); }
                catch { hostDeleted = false; }
            }

            TryLog("pairing_revoked", persisted ? (hostDeleted ? "Revoked" : "RevokedSecretDeleteFailed") : "RevokePersistFailed");

            return new RevokeOperationResult
            {
                Success = persisted,
                RevokedPersisted = persisted,
                HostSecretDeleted = hostDeleted,
                ErrorCode = persisted ? null : "StorageUnavailable",
                Message = persisted
                    ? (hostDeleted ? "Revoked persisted and Host secret removed." : "Revoked persisted; one CM secret copy could not be deleted — trust stays blocked.")
                    : "Failed to persist Revoked; in-memory trust block remains active."
            };
        }

        public void Dispose()
        {
            try { _disposeCts.Cancel(); } catch { }
            _disposeCts.Dispose();
        }

        // ---------------- internals ----------------

        private sealed class ProvisionAbortException : Exception
        {
            public readonly string Code;
            public ProvisionAbortException(string code) { Code = string.IsNullOrWhiteSpace(code) ? "PairingRequired" : code; }
        }

        private static void RequireIds(PilProvisioningEnvelope env, string sessionId, string adapterId, string adapterInstanceId)
        {
            if (env == null || !string.Equals(env.SessionId, sessionId, StringComparison.Ordinal)
                || !string.Equals(env.AdapterId, adapterId, StringComparison.Ordinal)
                || !string.Equals(env.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal))
            {
                throw new ProvisionAbortException("AdapterInstanceMismatch");
            }
        }

        private static async Task<PilProvisioningEnvelope> ReadBoundedAsync(Stream stream, CancellationToken token)
        {
            return await PilProvisioningCodec.ReadAsync(stream, token).ConfigureAwait(false);
        }

        private static async Task TryWriteAbortOnStreamAsync(Stream stream, string sessionId, string adapterId, string adapterInstanceId, string code)
        {
            if (stream == null) return;
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                {
                    await PilProvisioningCodec.WriteAsync(stream, new PilProvisioningEnvelope
                    {
                        Version = PilProvisioningCodec.ProtocolVersion,
                        MessageKind = PilProvisioningMessageKinds.Abort,
                        SessionId = sessionId,
                        AdapterId = adapterId,
                        AdapterInstanceId = adapterInstanceId,
                        Status = code
                    }, cts.Token).ConfigureAwait(false);
                }
            }
            catch { }
        }

        private async Task CleanupAfterFailureAsync(string adapterId, bool hostSecretWritten)
        {
            if (hostSecretWritten && _hostSecretStore != null)
            {
                try { await _hostSecretStore.DeleteSecretAsync(adapterId, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
            // Any failure leaves DB non-Active: only ever push an EXISTING row to Revoked (never insert rows on failure).
            if (_registry != null)
            {
                try { await _registry.SetAdapterStatusAsync(adapterId, PilAdapterStatuses.Revoked, CancellationToken.None).ConfigureAwait(false); }
                catch { }
            }
        }

        internal static bool VerifyClientProcess(NamedPipeServerStream server, PilProvisioningServerOptions options, out string failureCode)
        {
            failureCode = PilErrorCodes.PermissionDenied;
            int pid = TryGetClientPid(server);
            if (pid <= 0) return false;

            if (options.ExpectedClientProcessId.HasValue && pid != options.ExpectedClientProcessId.Value) return false;

            string imagePath = TryGetProcessImagePath(pid);
            if (string.IsNullOrWhiteSpace(imagePath)) return false;

            string actualFile;
            try { actualFile = Path.GetFileName(imagePath); }
            catch { return false; }

            string expectedName = string.IsNullOrWhiteSpace(options.ExpectedClientProcessName) ? "SLDWORKS.exe" : options.ExpectedClientProcessName;
            string expectedFile = Path.GetFileName(expectedName);
            if (!string.Equals(actualFile, expectedFile, StringComparison.OrdinalIgnoreCase))
            {
                // Special safe code for image name mismatch (checked separately by tests via ErrorCode == PermissionDenied)
                failureCode = PilErrorCodes.PermissionDenied;
                return false;
            }

            return true;
        }

        internal static int TryGetClientPid(NamedPipeServerStream server)
        {
            try
            {
                uint pid;
                if (GetNamedPipeClientProcessId(server.SafePipeHandle, out pid) && pid <= int.MaxValue) return (int)pid;
            }
            catch { }
            return 0;
        }

        internal static string TryGetProcessImagePath(int pid)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                const uint ProcessQueryLimitedInformation = 0x1000;
                handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (handle == IntPtr.Zero) return null;
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(handle, 0, sb, ref size)) return sb.ToString(0, size);
            }
            catch { }
            finally
            {
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
            return null;
        }

        private static void TryLog(string eventName, string code)
        {
            try { DiagnosticLogger.Write(eventName, "Pairing", null, code); } catch { }
        }

        private static PairingOperationResult Fail(string code, string message, string pairingId)
        {
            return new PairingOperationResult { Success = false, Status = "Failed", ErrorCode = code, Message = message, PairingId = pairingId };
        }

        // ---------------- in-memory one-time PairingGrant vault (SHA-256 keys only, TTL 300 s, AdapterId binding) ----------------

        private sealed class GrantVault
        {
            private sealed class Entry
            {
                public string AdapterId;
                public string AdapterInstanceId;
                public string SessionId;
                public DateTimeOffset ExpiresAtUtc;
            }

            private readonly object _gate = new object();
            private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            private readonly Func<DateTimeOffset> _clock;

            public GrantVault(Func<DateTimeOffset> clock) { _clock = clock; }

            public string CreateGrant(string adapterId, string adapterInstanceId, string sessionId)
            {
                string token = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                string key = HashKey(token);
                lock (_gate)
                {
                    var expired = new List<string>();
                    foreach (var kv in _entries)
                        if (_clock() >= kv.Value.ExpiresAtUtc) expired.Add(kv.Key);
                    foreach (string k in expired) _entries.Remove(k);

                    _entries[key] = new Entry
                    {
                        AdapterId = adapterId,
                        AdapterInstanceId = adapterInstanceId,
                        SessionId = sessionId,
                        ExpiresAtUtc = _clock().AddSeconds(PilPairingService.PairingGrantTtlSeconds)
                    };
                }
                return token;
            }

            public void Redeem(string token, string adapterId, string adapterInstanceId, string sessionId)
            {
                if (string.IsNullOrWhiteSpace(token))
                    throw new PilIntegrationException(PilErrorCodes.PairingGrantInvalid, "Grant token empty.");
                byte[] raw;
                try { raw = PilCryptoPrimitives.DecodeBase64UrlCanonical(token); }
                catch { throw new PilIntegrationException(PilErrorCodes.PairingGrantInvalid, "Malformed grant."); }
                if (raw == null || raw.Length != 32)
                    throw new PilIntegrationException(PilErrorCodes.PairingGrantInvalid, "Malformed grant length.");

                string key = HashKey(token);
                lock (_gate)
                {
                    Entry e;
                    if (!_entries.TryGetValue(key, out e))
                        throw new PilIntegrationException(PilErrorCodes.PairingGrantInvalid, "Unknown or used grant.");

                    if (_clock() >= e.ExpiresAtUtc)
                    {
                        _entries.Remove(key);
                        throw new PilIntegrationException(PilErrorCodes.PairingGrantExpired, "Grant expired.");
                    }

                    if (!string.Equals(e.AdapterId, adapterId, StringComparison.Ordinal)
                        || !string.Equals(e.AdapterInstanceId, adapterInstanceId, StringComparison.Ordinal)
                        || !string.Equals(e.SessionId, sessionId, StringComparison.Ordinal))
                    {
                        throw new PilIntegrationException(PilErrorCodes.PairingGrantInvalid, "Grant binding mismatch.");
                    }

                    _entries.Remove(key); // atomic one-time redemption under lock
                }
            }

            public void InvalidateSession(string sessionId)
            {
                if (string.IsNullOrEmpty(sessionId)) return;
                lock (_gate)
                {
                    var toRemove = new List<string>();
                    foreach (var kv in _entries)
                        if (string.Equals(kv.Value.SessionId, sessionId, StringComparison.Ordinal)) toRemove.Add(kv.Key);
                    foreach (string k in toRemove) _entries.Remove(k);
                }
            }

            private static string HashKey(string token)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(token);
                using (var sha = SHA256.Create())
                {
                    return Convert.ToBase64String(sha.ComputeHash(bytes));
                }
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle Pipe, out uint ClientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
