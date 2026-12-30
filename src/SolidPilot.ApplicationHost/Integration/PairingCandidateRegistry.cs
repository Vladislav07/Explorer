using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil;
using SolidPilot.Contracts.Pil.E2E;
using SolidPilot.Contracts.Pil.Provisioning;

namespace SolidPilot.ApplicationHost.Integration
{
    public sealed class PairingCandidateServerOptions
    {
        /// <summary>Expected client process image file name on candidate pipe (production default: SLDWORKS.exe).</summary>
        public string ExpectedClientProcessName { get; set; } = "SLDWORKS.exe";

        /// <summary>Optional exact expected client PID override for negative tests.</summary>
        public int? ExpectedClientProcessId { get; set; }

        public TimeSpan PromptTokenTtl { get; set; } = TimeSpan.FromSeconds(60);
        public TimeSpan InitialHelloTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan HeartbeatTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan HandoffWaitTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromSeconds(30);
        public int MaxConcurrentCandidates { get; set; } = 16;
    }

    public enum PairingPromptDecisionKind
    {
        StartApproved = 1,
        CancelledByUser = 2,
        Rejected = 3
    }

    /// <summary>Safe result of evaluating a UI decision on a PromptToken. Never carries secrets or grant values.</summary>
    public sealed class PairingPromptDecision
    {
        public PairingPromptDecisionKind Kind { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string AdapterId { get; set; }
        public string AdapterInstanceId { get; set; }
        public int? ClientProcessId { get; set; }

        /// <summary>Opaque one-time handle to run an approved session (only set for StartApproved).</summary>
        public string SessionTicketId { get; set; }
    }

    internal sealed class LiveCandidateConnection
    {
        public string Key;
        public string AdapterId;
        public string AdapterInstanceId;
        public int ClientProcessId;
        public string ImageName;
        public DateTimeOffset DiscoveredAtUtc;
        public long ConnectionGeneration;
        public NamedPipeServerStream ServerStream;
        public int IsAlive = 1;
        public int PairingState; // 0 = WaitingConsent, 1 = PairingInProgress
        public int HandoffRequested;
        public long LastHeartbeatUtcTicks;
        public long HandoffRequestedUtcTicks;
        public readonly TaskCompletionSource<bool> ReadLoopExited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Host-side registry of LIVE unpaired AddIn candidates on one fixed local Windows Named Pipe (P-4.1 Variant A, §3.1).
    /// - CurrentUserOnly ACL; verifies real OS client PID via GetNamedPipeClientProcessId and process image before any response byte.
    /// - Holds each candidate's pipe connection open; registry contains ONLY live open connections.
    /// - Disconnect / EOF / heartbeat timeout immediately removes candidate, closes its PromptTokens and pending consent.
    /// - PromptToken (random 256-bit value, only SHA-256 hash stored) is TTL-bound, bound to AdapterId, AdapterInstanceId,
    ///   ClientProcessId (from OS) and ConnectionGeneration, and consumed atomically once.
    /// - Never reads PilBridgeServer.LastSession and never treats PID Bridge as PID SOLIDWORKS.
    /// </summary>
    public sealed class PairingCandidateRegistry : IDisposable
    {
        private const int StateWaitingConsent = 0;
        private const int StatePairingInProgress = 1;

        private sealed class PromptTokenRecord
        {
            public string CandidateKey;
            public string AdapterId;
            public string AdapterInstanceId;
            public int ClientProcessId;
            public long ConnectionGeneration;
            public DateTimeOffset ExpiresAtUtc;
        }

        private readonly PilProvisioningCoordinator _coordinator;
        private readonly UIConfirmedPairingConsent _userConsent;
        private readonly PairingCandidateServerOptions _options;
        private readonly Func<DateTimeOffset> _clock;

        private readonly object _gate = new object();
        private readonly Dictionary<string, LiveCandidateConnection> _candidates = new Dictionary<string, LiveCandidateConnection>(StringComparer.Ordinal);
        private readonly Dictionary<string, PromptTokenRecord> _promptTokens = new Dictionary<string, PromptTokenRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, LiveCandidateConnection> _approvedSessions = new Dictionary<string, LiveCandidateConnection>(StringComparer.Ordinal);

        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();
        private long _nextGeneration;

        public PairingCandidateRegistry(
            PilProvisioningCoordinator coordinator,
            UIConfirmedPairingConsent userConsent,
            PairingCandidateServerOptions options = null,
            Func<DateTimeOffset> clock = null)
        {
            _coordinator = coordinator;
            _userConsent = userConsent;
            _options = options ?? new PairingCandidateServerOptions();
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        public int ActiveCandidateCount
        {
            get { lock (_gate) return _candidates.Values.Count(c => Volatile.Read(ref c.IsAlive) != 0); }
        }

        public List<PairingCandidateInfo> GetCandidatesSnapshot()
        {
            var result = new List<PairingCandidateInfo>();
            lock (_gate)
            {
                SweepExpiredTokensUnsafe();
                foreach (LiveCandidateConnection c in _candidates.Values
                    .Where(x => Volatile.Read(ref x.IsAlive) != 0 && Volatile.Read(ref x.PairingState) == StateWaitingConsent)
                    .OrderBy(x => x.ConnectionGeneration))
                {
                    string token = PilCryptoPrimitives.GenerateBase64UrlRandom32();
                    DateTimeOffset expires = _clock().Add(_options.PromptTokenTtl > TimeSpan.Zero ? _options.PromptTokenTtl : TimeSpan.FromSeconds(60));
                    _promptTokens[HashToken(token)] = new PromptTokenRecord
                    {
                        CandidateKey = c.Key,
                        AdapterId = c.AdapterId,
                        AdapterInstanceId = c.AdapterInstanceId,
                        ClientProcessId = c.ClientProcessId,
                        ConnectionGeneration = c.ConnectionGeneration,
                        ExpiresAtUtc = expires
                    };

                    result.Add(new PairingCandidateInfo
                    {
                        AdapterId = c.AdapterId,
                        AdapterInstanceId = c.AdapterInstanceId,
                        ClientProcessId = c.ClientProcessId,
                        ImageName = c.ImageName,
                        DiscoveredUtc = c.DiscoveredAtUtc.ToString("O"),
                        ConnectionGeneration = c.ConnectionGeneration,
                        PromptToken = token,
                        PromptExpiresUtc = expires.ToString("O")
                    });
                }
            }
            return result;
        }

        public bool IsPromptTokenOutstanding(string promptToken)
        {
            if (string.IsNullOrWhiteSpace(promptToken)) return false;
            lock (_gate)
            {
                PromptTokenRecord rec;
                return _promptTokens.TryGetValue(HashToken(promptToken), out rec) && _clock() < rec.ExpiresAtUtc;
            }
        }

        public bool IsCandidateGenerationValid(string candidateKey, long connectionGeneration)
        {
            if (string.IsNullOrEmpty(candidateKey)) return false;
            lock (_gate)
            {
                LiveCandidateConnection c;
                if (!_candidates.TryGetValue(candidateKey, out c)) return false;
                if (c.ConnectionGeneration != connectionGeneration) return false;
                if (Volatile.Read(ref c.IsAlive) == 0) return false;
                return IsPipeAliveAndPidMatches(c);
            }
        }

        /// <summary>
        /// Evaluates an explicit UI decision. Token is removed atomically under lock in ALL cases when found
        /// (one-time consumption, even on mismatch or Approved=false).
        /// </summary>
        public PairingPromptDecision EvaluateDecision(string promptToken, bool approved)
        {
            if (!IsPlausibleTokenFormat(promptToken))
            {
                return Rejected("PromptTokenInvalid", "PromptToken is missing or malformed.");
            }

            string hash = HashToken(promptToken);
            DateTimeOffset now = _clock();

            lock (_gate)
            {
                PromptTokenRecord rec;
                if (!_promptTokens.TryGetValue(hash, out rec))
                {
                    return Rejected("PromptTokenInvalid", "PromptToken is unknown, already consumed or expired.");
                }
                // Atomic one-time removal regardless of subsequent checks.
                _promptTokens.Remove(hash);

                LiveCandidateConnection c;
                if (!_candidates.TryGetValue(rec.CandidateKey, out c) || Volatile.Read(ref c.IsAlive) == 0)
                {
                    InvalidateCandidateTokensUnsafe(rec.CandidateKey);
                    return Rejected("CandidateDisconnected", "Candidate connection closed before confirmation (Fail-Closed).");
                }

                if (now >= rec.ExpiresAtUtc)
                {
                    InvalidateCandidateTokensUnsafe(c.Key);
                    return Rejected("PromptTokenExpired", "PromptToken expired before confirmation (Fail-Closed).");
                }

                bool bindingOk =
                    string.Equals(rec.AdapterId, c.AdapterId, StringComparison.Ordinal)
                    && string.Equals(rec.AdapterInstanceId, c.AdapterInstanceId, StringComparison.Ordinal)
                    && rec.ClientProcessId == c.ClientProcessId
                    && rec.ConnectionGeneration == c.ConnectionGeneration
                    && IsPipeAliveAndPidMatches(c);

                if (!bindingOk)
                {
                    InvalidateCandidateTokensUnsafe(c.Key);
                    return Rejected("CandidateConnectionChanged", "Candidate identity (AdapterId/AdapterInstanceId/PID/ConnectionGeneration) changed (Fail-Closed).");
                }

                if (!approved)
                {
                    // User explicitly rejected or cancelled the prompt: token already burned, consent never registered.
                    return new PairingPromptDecision
                    {
                        Kind = PairingPromptDecisionKind.CancelledByUser,
                        ErrorCode = PilIntegrationErrorCodes.PairingConsentDenied,
                        Message = "Пользователь отменил или не подтвердил Pairing выбранного кандидата (Fail-Closed).",
                        AdapterId = c.AdapterId,
                        AdapterInstanceId = c.AdapterInstanceId,
                        ClientProcessId = c.ClientProcessId
                    };
                }

                // Single-flight transition under lock: only ONE approval can pair this connection generation.
                if (Volatile.Read(ref c.PairingState) != StateWaitingConsent)
                {
                    return Rejected("PairingAlreadyInProgress", "Pairing is already running for this candidate connection.");
                }
                Volatile.Write(ref c.PairingState, StatePairingInProgress);

                DateTimeOffset ticketExpiry = rec.ExpiresAtUtc;
                if (_userConsent != null)
                {
                    _userConsent.RegisterConfirmedPrompt(c.Key, c.ConnectionGeneration, c.AdapterId, c.AdapterInstanceId, ticketExpiry);
                }

                string sessionTicketId = Guid.NewGuid().ToString("N");
                _approvedSessions[sessionTicketId] = c;

                return new PairingPromptDecision
                {
                    Kind = PairingPromptDecisionKind.StartApproved,
                    SessionTicketId = sessionTicketId,
                    AdapterId = c.AdapterId,
                    AdapterInstanceId = c.AdapterInstanceId,
                    ClientProcessId = c.ClientProcessId
                };
            }
        }

        /// <summary>
        /// Runs an approved Pairing session on the held candidate pipe connection via the single PilProvisioningCoordinator.
        /// One-time session ticket is removed atomically at entry so an approved session cannot be run twice.
        /// </summary>
        public async Task<PairingOperationResult> RunPairingSessionAsync(string sessionTicketId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(sessionTicketId))
                return SessionFail("InvalidPayload", "Session ticket missing.", null);

            LiveCandidateConnection c;
            lock (_gate)
            {
                if (!_approvedSessions.TryGetValue(sessionTicketId, out c))
                    return SessionFail("PromptTokenInvalid", "Session ticket unknown or already used.", null);
                _approvedSessions.Remove(sessionTicketId); // one-time
            }

            try
            {
                if (Volatile.Read(ref c.IsAlive) == 0)
                    return SessionFail("CandidateDisconnected", "Candidate disconnected before handoff (Fail-Closed).", null);

                // Handoff: idle reader exits cleanly at a frame boundary (never cancels mid-frame). Then this method owns stream reads.
                Interlocked.Exchange(ref c.HandoffRequestedUtcTicks, _clock().UtcTicks);
                Volatile.Write(ref c.HandoffRequested, 1);

                TimeSpan handoffWait = _options.HandoffWaitTimeout > TimeSpan.Zero ? _options.HandoffWaitTimeout : TimeSpan.FromSeconds(10);
                using (var handoffCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    Task finished = await Task.WhenAny(c.ReadLoopExited.Task, Task.Delay(handoffWait, handoffCts.Token)).ConfigureAwait(false);
                    if (!ReferenceEquals(finished, c.ReadLoopExited.Task))
                    {
                        SafeClosePipe(c);
                        return SessionFail(PilErrorCodes.OperationTimeout, "Candidate stream handoff timed out (Fail-Closed).", c);
                    }
                }

                bool cleanHandoff = false;
                try { cleanHandoff = await c.ReadLoopExited.Task.ConfigureAwait(false); }
                catch { cleanHandoff = false; }

                if (!cleanHandoff || Volatile.Read(ref c.IsAlive) == 0 || !IsPipeAliveAndPidMatches(c))
                {
                    SafeClosePipe(c);
                    return SessionFail("CandidateDisconnected", "Candidate connection lost or changed during handoff (Fail-Closed).", c);
                }

                // Re-check OS PID and image on the held pipe right before sending CandidateApproved.
                string imageCheckCode;
                var provVerifyOpts = new PilProvisioningServerOptions
                {
                    ExpectedClientProcessName = _options.ExpectedClientProcessName,
                    ExpectedClientProcessId = c.ClientProcessId
                };
                if (!PilProvisioningCoordinator.VerifyClientProcess(c.ServerStream, provVerifyOpts, out imageCheckCode))
                {
                    SafeClosePipe(c);
                    return SessionFail(imageCheckCode ?? PilErrorCodes.PermissionDenied, "Candidate client process failed re-verification before approval (Fail-Closed).", c);
                }

                using (var approveWriteCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    approveWriteCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await PairingCandidateCodec.WriteAsync(c.ServerStream, new PairingCandidateEnvelope
                    {
                        Version = PairingCandidateCodec.ProtocolVersion,
                        Kind = PairingCandidateMessageKinds.CandidateApproved,
                        AdapterId = c.AdapterId,
                        AdapterInstanceId = c.AdapterInstanceId
                    }, approveWriteCts.Token).ConfigureAwait(false);
                }

                var coordinatorOptions = new PilProvisioningServerOptions
                {
                    ExpectedClientProcessName = _options.ExpectedClientProcessName,
                    ExpectedClientProcessId = c.ClientProcessId,
                    ExchangeTimeout = _options.ExchangeTimeout
                };

                Func<CancellationToken, Task<bool>> recheck = ct =>
                {
                    bool ok = Volatile.Read(ref c.IsAlive) != 0 && IsPipeAliveAndPidMatches(c) && IsGenerationStillCurrent(c);
                    return Task.FromResult(ok);
                };

                return await _coordinator.BeginPairingOnConnectedStreamAsync(
                    c.AdapterId, c.AdapterInstanceId, c.ServerStream, c.ClientProcessId,
                    coordinatorOptions, recheck, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return SessionFail(PilErrorCodes.OperationTimeout, "Pairing session cancelled or timed out (Fail-Closed).", c);
            }
            catch (Exception ex)
            {
                return SessionFail("PairingTransportClosed", "Candidate Pairing session failed closed (" + ex.GetType().Name + ").", c);
            }
            finally
            {
                if (_userConsent != null) _userConsent.RevokePending(c.Key, c.ConnectionGeneration);
                RemoveCandidateAndTokens(c);
                SafeClosePipe(c);
            }
        }

        private bool IsGenerationStillCurrent(LiveCandidateConnection c)
        {
            lock (_gate)
            {
                LiveCandidateConnection cur;
                return _candidates.TryGetValue(c.Key, out cur) && ReferenceEquals(cur, c);
            }
        }

        // ---------------- pipe server & per-connection lifecycle ----------------

        public async Task RunServerAsync(string candidatePipeName, CancellationToken cancellationToken)
        {
            PairingCandidatePipeNames.ValidatePipeName(candidatePipeName);
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token))
            {
                CancellationToken token = linkedCts.Token;
                while (!token.IsCancellationRequested)
                {
                    NamedPipeServerStream server = null;
                    try
                    {
                        int maxInstances = _options.MaxConcurrentCandidates > 0 ? Math.Min(_options.MaxConcurrentCandidates, 64) : 16;
                        server = new NamedPipeServerStream(
                            candidatePipeName,
                            PipeDirection.InOut,
                            maxInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                        using (token.Register(delegate { try { server.Dispose(); } catch { } }))
                        {
                            await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                        }

                        NamedPipeServerStream connected = server;
                        server = null; // ownership moved to connection handler task
                        _ = Task.Run(() => HandleCandidateConnectionAsync(connected, token));
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        try { await Task.Delay(200, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                    }
                    finally
                    {
                        if (server != null) { try { server.Dispose(); } catch { } }
                    }
                }
            }
        }

        private async Task HandleCandidateConnectionAsync(NamedPipeServerStream server, CancellationToken serverToken)
        {
            var entry = new LiveCandidateConnection
            {
                Key = Guid.NewGuid().ToString("N"),
                ServerStream = server,
                IsAlive = 1,
                PairingState = StateWaitingConsent
            };
            bool registered = false;
            bool streamOwnershipTransferred = false;

            try
            {
                // 1) Verify OS client PID and image BEFORE reading or writing a single application byte.
                var verifyOpts = new PilProvisioningServerOptions
                {
                    ExpectedClientProcessName = _options.ExpectedClientProcessName,
                    ExpectedClientProcessId = _options.ExpectedClientProcessId
                };
                string failureCode;
                if (!PilProvisioningCoordinator.VerifyClientProcess(server, verifyOpts, out failureCode))
                {
                    TryLog("candidate_client_rejected", failureCode);
                    return; // zero bytes written to untrusted process; server disposed by finally
                }

                int clientPid = PilProvisioningCoordinator.TryGetClientPid(server);
                if (clientPid <= 0) return;
                string imagePath = PilProvisioningCoordinator.TryGetProcessImagePath(clientPid);
                string imageName = SafeFileName(imagePath);

                // 2) Initial CandidateHello (must carry canonical AdapterId and AdapterInstanceId).
                PairingCandidateEnvelope hello;
                using (var helloCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _disposeCts.Token))
                {
                    helloCts.CancelAfter(_options.InitialHelloTimeout > TimeSpan.Zero ? _options.InitialHelloTimeout : TimeSpan.FromSeconds(10));
                    try
                    {
                        hello = await PairingCandidateCodec.ReadAsync(server, helloCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        return; // malformed/unexpected initial frame -> immediate close without response
                    }
                }
                if (hello == null || !string.Equals(hello.Kind, PairingCandidateMessageKinds.CandidateHello, StringComparison.Ordinal))
                    return;

                entry.AdapterId = hello.AdapterId;
                entry.AdapterInstanceId = hello.AdapterInstanceId;
                entry.ClientProcessId = clientPid; // OS PID — NEVER taken from client JSON
                entry.ImageName = string.IsNullOrWhiteSpace(imageName) ? "unknown" : imageName;
                entry.DiscoveredAtUtc = _clock();
                entry.ConnectionGeneration = Interlocked.Increment(ref _nextGeneration);
                entry.LastHeartbeatUtcTicks = _clock().UtcTicks;

                int maxC = _options.MaxConcurrentCandidates > 0 ? _options.MaxConcurrentCandidates : 16;
                lock (_gate)
                {
                    if (_candidates.Count >= maxC) return;
                    _candidates[entry.Key] = entry;
                    registered = true;
                }

                TryLog("candidate_connected", "Alive");

                // 3) Idle liveness loop on this held pipe. On handoff, stream ownership moves to RunPairingSessionAsync
                //    and this handler MUST NOT dispose or close server.
                CancellationTokenSource watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _disposeCts.Token);
                Task watchdog = Task.Run(() => RunWatchdogAsync(entry, watchdogCts.Token), watchdogCts.Token);
                bool cleanHandoff = false;
                try
                {
                    while (true)
                    {
                        PairingCandidateEnvelope frame;
                        try
                        {
                            frame = await PairingCandidateCodec.ReadAsync(server, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            break; // EOF/IO error/broken pipe or closed by watchdog
                        }

                        if (frame == null) break;
                        if (!string.Equals(frame.Kind, PairingCandidateMessageKinds.CandidateHeartbeat, StringComparison.Ordinal)) break;

                        Interlocked.Exchange(ref entry.LastHeartbeatUtcTicks, _clock().UtcTicks);
                        if (Volatile.Read(ref entry.HandoffRequested) != 0)
                        {
                            cleanHandoff = true;
                            break;
                        }
                    }
                }
                finally
                {
                    try { watchdogCts.Cancel(); } catch { }
                    try { await Task.WhenAny(watchdog, Task.Delay(2000)).ConfigureAwait(false); } catch { }
                    watchdogCts.Dispose();

                    if (cleanHandoff)
                    {
                        streamOwnershipTransferred = true; // pipe stays OPEN, owned by caller of RunPairingSessionAsync
                        entry.ReadLoopExited.TrySetResult(true);
                    }
                    else
                    {
                        Volatile.Write(ref entry.IsAlive, 0);
                        entry.ReadLoopExited.TrySetResult(false);
                        RemoveCandidateAndTokens(entry);
                    }
                }
            }
            catch
            {
                Volatile.Write(ref entry.IsAlive, 0);
                if (registered && !streamOwnershipTransferred) RemoveCandidateAndTokens(entry);
            }
            finally
            {
                if (!registered)
                {
                    Volatile.Write(ref entry.IsAlive, 0);
                    entry.ReadLoopExited.TrySetResult(false);
                }
                if (!streamOwnershipTransferred)
                {
                    try { server.Dispose(); } catch { }
                }
            }
        }

        private async Task RunWatchdogAsync(LiveCandidateConnection entry, CancellationToken token)
        {
            TimeSpan hbTimeout = _options.HeartbeatTimeout > TimeSpan.Zero ? _options.HeartbeatTimeout : TimeSpan.FromSeconds(10);
            TimeSpan handoffTimeout = _options.HandoffWaitTimeout > TimeSpan.Zero ? _options.HandoffWaitTimeout : TimeSpan.FromSeconds(10);
            int sleepMs = (int)Math.Max(40.0, Math.Min(1000.0, hbTimeout.TotalMilliseconds / 3.0));

            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(sleepMs, token).ConfigureAwait(false);
                    if (Volatile.Read(ref entry.IsAlive) == 0) return;

                    DateTimeOffset now = _clock();
                    long lastHbTicks = Interlocked.Read(ref entry.LastHeartbeatUtcTicks);
                    if (now.UtcTicks - lastHbTicks > hbTimeout.Ticks)
                    {
                        TryLog("candidate_heartbeat_timeout", "Removed");
                        SafeClosePipe(entry); // unblocks idle ReadAsync -> removal in handler finally
                        return;
                    }

                    if (Volatile.Read(ref entry.HandoffRequested) != 0)
                    {
                        long requestedTicks = Interlocked.Read(ref entry.HandoffRequestedUtcTicks);
                        if (requestedTicks > 0 && now.UtcTicks - requestedTicks > handoffTimeout.Ticks)
                        {
                            SafeClosePipe(entry);
                            return;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private bool IsPipeAliveAndPidMatches(LiveCandidateConnection c)
        {
            try
            {
                if (c.ServerStream == null || !c.ServerStream.IsConnected) return false;
                int pid = PilProvisioningCoordinator.TryGetClientPid(c.ServerStream);
                if (pid <= 0 || pid != c.ClientProcessId) return false;
                string img = SafeFileName(PilProvisioningCoordinator.TryGetProcessImagePath(pid));
                string expected = string.IsNullOrWhiteSpace(_options.ExpectedClientProcessName)
                    ? "SLDWORKS.exe" : Path.GetFileName(_options.ExpectedClientProcessName);
                return !string.IsNullOrWhiteSpace(img) && string.Equals(img, expected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void RemoveCandidateAndTokens(LiveCandidateConnection c)
        {
            lock (_gate)
            {
                LiveCandidateConnection cur;
                if (_candidates.TryGetValue(c.Key, out cur) && ReferenceEquals(cur, c))
                    _candidates.Remove(c.Key);
                InvalidateCandidateTokensUnsafe(c.Key);
            }
            if (_userConsent != null) _userConsent.RevokePending(c.Key, c.ConnectionGeneration);
        }

        private void InvalidateCandidateTokensUnsafe(string candidateKey)
        {
            var keys = new List<string>();
            foreach (KeyValuePair<string, PromptTokenRecord> kv in _promptTokens)
                if (string.Equals(kv.Value.CandidateKey, candidateKey, StringComparison.Ordinal)) keys.Add(kv.Key);
            foreach (string k in keys) _promptTokens.Remove(k);
        }

        private void SweepExpiredTokensUnsafe()
        {
            DateTimeOffset now = _clock();
            var expired = new List<string>();
            foreach (KeyValuePair<string, PromptTokenRecord> kv in _promptTokens)
                if (now >= kv.Value.ExpiresAtUtc) expired.Add(kv.Key);
            foreach (string k in expired) _promptTokens.Remove(k);
        }

        private static PairingPromptDecision Rejected(string code, string message)
        {
            return new PairingPromptDecision { Kind = PairingPromptDecisionKind.Rejected, ErrorCode = code, Message = message };
        }

        private static PairingOperationResult SessionFail(string code, string message, LiveCandidateConnection c)
        {
            return new PairingOperationResult
            {
                Success = false,
                Status = "Failed",
                ErrorCode = code,
                Message = message,
                PairingId = null
            };
        }

        private static bool IsPlausibleTokenFormat(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length != 43) return false;
            try
            {
                byte[] raw = PilCryptoPrimitives.DecodeBase64UrlCanonical(token);
                return raw != null && raw.Length == 32;
            }
            catch
            {
                return false;
            }
        }

        private static string HashToken(string token)
        {
            byte[] b = Encoding.ASCII.GetBytes(token);
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(b));
        }

        private static string SafeFileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFileName(path); } catch { return null; }
        }

        private static void SafeClosePipe(LiveCandidateConnection c)
        {
            try { if (c.ServerStream != null) c.ServerStream.Dispose(); } catch { }
        }

        private static void TryLog(string eventName, string code)
        {
            try { DiagnosticLogger.Write(eventName, "Pairing", null, code); } catch { }
        }

        public void Dispose()
        {
            try { _disposeCts.Cancel(); } catch { }
            LiveCandidateConnection[] all;
            lock (_gate)
            {
                all = _candidates.Values.ToArray();
                _candidates.Clear();
                _promptTokens.Clear();
                _approvedSessions.Clear();
            }
            foreach (LiveCandidateConnection c in all)
            {
                Volatile.Write(ref c.IsAlive, 0);
                c.ReadLoopExited.TrySetResult(false);
                SafeClosePipe(c);
            }
            try { _disposeCts.Dispose(); } catch { }
        }
    }
}
