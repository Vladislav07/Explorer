using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Pil.Provisioning;
using SolidPilot.Contracts.Security;

namespace SolidPilot.Pil.SolidWorksAddIn
{
    /// <summary>
    /// Bounded candidate-mode settings (P-4.1, §3.3; P-4.1.1 Fix C): finite MaxConnectAttempts AND finite MaxWindowDuration —
    /// never infinite retry loops. Candidate pipe is validated to the fixed production or test candidate prefix.
    /// </summary>
    public sealed class AddInCandidateOptions
    {
        public string CandidatePipeName { get; set; } = PairingCandidatePipeNames.ProductionPipeName;
        public int MaxConnectAttempts { get; set; } = 60;
        public TimeSpan MaxWindowDuration { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan HeartbeatShutdownTimeout { get; set; } = TimeSpan.FromSeconds(2);
        public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromSeconds(30);
    }

    public sealed class AddInCandidateResult
    {
        public bool Success { get; set; }
        public string StopReason { get; set; }
        public string LastErrorCode { get; set; }
        public int AttemptsMade { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// AddIn-side candidate mode over the fixed local candidate pipe (P-4.1 + P-4.1.1 corrections).
    /// - Runs ONLY when secret state is proven NotFound (Found -> skip; Unavailable/Invalid -> Fail-Closed, never candidate mode).
    /// - Connects in a bounded background loop with heartbeats on a held open stream (never touches STA/UI or Bridge/T1/T2).
    /// - After CandidateApproved: forbids new heartbeats, cancels dedicated heartbeat CTS, awaits full clean completion
    ///   within HeartbeatShutdownTimeout; on timeout closes connection and fails closed WITHOUT starting provisioning.
    /// - On confirmed heartbeat stop, re-checks secret state and runs existing ProvisioningClientCore on the same stream.
    /// - Stops completely after successful provisioning. Never marks Ready itself; never writes secret before approved Pairing.
    /// </summary>
    public sealed class AddInCandidateClient
    {
        private readonly AddInSessionState _session;
        private readonly ISecretStore32 _secretStore;
        private readonly AddInCandidateOptions _options;
        private readonly Action<Stream> _onActiveStreamChanged;
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);

        public bool LastProvisioningStartedAfterConfirmedHeartbeatStop { get; private set; }

        public AddInCandidateClient(
            AddInSessionState session,
            ISecretStore32 secretStore,
            AddInCandidateOptions options = null,
            Action<Stream> onActiveStreamChanged = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
            _options = options ?? new AddInCandidateOptions();
            _onActiveStreamChanged = onActiveStreamChanged;
            PairingCandidatePipeNames.ValidatePipeName(_options.CandidatePipeName);
        }

        public async Task<AddInCandidateResult> RunAsync(CancellationToken cancellationToken)
        {
            LastProvisioningStartedAfterConfirmedHeartbeatStop = false;
            int maxAttempts = _options.MaxConnectAttempts > 0 ? Math.Min(_options.MaxConnectAttempts, 10000) : 1;
            TimeSpan window = _options.MaxWindowDuration > TimeSpan.Zero ? _options.MaxWindowDuration : TimeSpan.FromMinutes(10);
            TimeSpan connectTimeout = _options.ConnectTimeout > TimeSpan.Zero ? _options.ConnectTimeout : TimeSpan.FromSeconds(2);
            TimeSpan retryDelay = _options.RetryDelay >= TimeSpan.Zero ? _options.RetryDelay : TimeSpan.FromSeconds(1);
            TimeSpan heartbeatInterval = _options.HeartbeatInterval > TimeSpan.Zero ? _options.HeartbeatInterval : TimeSpan.FromSeconds(2);
            TimeSpan heartbeatStopTimeout = ResolveHeartbeatStopTimeout(_options);
            TimeSpan exchangeTimeout = _options.ExchangeTimeout > TimeSpan.Zero ? _options.ExchangeTimeout : TimeSpan.FromSeconds(30);
            DateTimeOffset deadlineUtc = DateTimeOffset.UtcNow.Add(window);

            int attempts = 0;
            string lastError = null;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    if (attempts >= maxAttempts)
                        return Finish(false, "MaxAttemptsReached", lastError, attempts, "Candidate mode stopped after bounded attempt limit without Pairing.");
                    if (DateTimeOffset.UtcNow >= deadlineUtc)
                        return Finish(false, "TimeBudgetExceeded", lastError, attempts, "Candidate mode stopped after bounded time window.");

                    // P-4.1.1 Fix B: four-state secret gate BEFORE any candidate pipe connection is attempted.
                    CredentialItemStatus gateBefore = await ReadSecretGateAsync(cancellationToken).ConfigureAwait(false);
                    if (gateBefore == CredentialItemStatus.Found)
                        return Finish(false, "SecretAlreadyPresent", null, attempts, "Secret already exists (Found); candidate mode is not needed and does not run.");
                    if (gateBefore == CredentialItemStatus.Unavailable)
                        return Finish(false, "SecretStoreUnavailable", "SecretStoreUnavailable", attempts, "Candidate mode forbidden: secret store read is Unavailable (Fail-Closed).");
                    if (gateBefore == CredentialItemStatus.Invalid)
                        return Finish(false, "SecretStoreInvalid", "SecretStoreInvalid", attempts, "Candidate mode forbidden: stored secret is Invalid (Fail-Closed).");

                    // Only NotFound reaches here -> candidate mode is permitted for one bounded connection attempt.
                    attempts++;
                    Stream activeStream = null;
                    try
                    {
                        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            connectCts.CancelAfter(connectTimeout);
                            var client = new NamedPipeClientStream(".", _options.CandidatePipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                            activeStream = client;
                            NotifyActiveStream(activeStream);
                            try
                            {
                                await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                            }
                            catch
                            {
                                try { client.Dispose(); } catch { }
                                activeStream = null;
                                NotifyActiveStream(null);
                                throw;
                            }
                        }

                        await WriteEnvelopeAsync(activeStream, new PairingCandidateEnvelope
                        {
                            Version = PairingCandidateCodec.ProtocolVersion,
                            Kind = PairingCandidateMessageKinds.CandidateHello,
                            AdapterId = _session.AdapterId,
                            AdapterInstanceId = _session.AdapterInstanceId
                        }, cancellationToken).ConfigureAwait(false);

                        using (var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        using (sessionCts.Token.Register(delegate { try { activeStream.Dispose(); } catch { } }))
                        using (var hbCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token))
                        {
                            Stream streamForHeartbeat = activeStream;
                            TimeSpan hbInterval = heartbeatInterval;
                            TimeSpan hbWriteBound = ResolveHeartbeatWriteBound(heartbeatStopTimeout);
                            Task heartbeatTask = Task.Run(() => HeartbeatLoopAsync(streamForHeartbeat, hbInterval, hbCts.Token, hbWriteBound));
                            bool provisioned = false;
                            bool stopLoopImmediatelyFailClosed = false;

                            try
                            {
                                while (!sessionCts.IsCancellationRequested)
                                {
                                    PairingCandidateEnvelope frame = await PairingCandidateCodec.ReadAsync(activeStream, sessionCts.Token).ConfigureAwait(false);
                                    if (frame == null)
                                    {
                                        lastError = "PairingTransportClosed";
                                        break;
                                    }

                                    if (string.Equals(frame.Kind, PairingCandidateMessageKinds.CandidateClosed, StringComparison.Ordinal))
                                    {
                                        lastError = frame.Status ?? "CandidateClosed";
                                        break;
                                    }

                                    if (!string.Equals(frame.Kind, PairingCandidateMessageKinds.CandidateApproved, StringComparison.Ordinal))
                                    {
                                        lastError = "InvalidPayload";
                                        break;
                                    }

                                    // Verify Host approved THIS exact AddIn IDs before stopping heartbeats and entering provisioning.
                                    if (!string.Equals(frame.AdapterId, _session.AdapterId, StringComparison.Ordinal)
                                        || !string.Equals(frame.AdapterInstanceId, _session.AdapterInstanceId, StringComparison.Ordinal))
                                    {
                                        lastError = "AdapterInstanceMismatch";
                                        break;
                                    }

                                    // Heartbeat CTS is cancelled INSIDE StopHeartbeatAndProvisionAsync — never cancels sessionCts or stream.
                                    using (var provCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token))
                                    {
                                        provCts.CancelAfter(exchangeTimeout);
                                        ProvisioningClientResult prov = await StopHeartbeatAndProvisionAsync(
                                            activeStream, hbCts, heartbeatTask, _options, provCts.Token).ConfigureAwait(false);

                                        if (prov != null && prov.Success)
                                        {
                                            provisioned = true;
                                            break;
                                        }

                                        lastError = prov != null ? prov.ErrorCode : "PairingRequired";
                                        if (string.Equals(lastError, "HeartbeatShutdownTimeout", StringComparison.Ordinal)
                                            || string.Equals(lastError, "SecretStoreUnavailable", StringComparison.Ordinal)
                                            || string.Equals(lastError, "SecretStoreInvalid", StringComparison.Ordinal)
                                            || string.Equals(lastError, "SecretAlreadyPresent", StringComparison.Ordinal))
                                        {
                                            stopLoopImmediatelyFailClosed = true;
                                        }
                                        break;
                                    }
                                }
                            }
                            finally
                            {
                                // Ensure heartbeat loop is cancelled and awaited on ALL non-approval exits too (never leaked).
                                if (!hbCts.IsCancellationRequested)
                                {
                                    try { hbCts.Cancel(); } catch { }
                                }
                                if (!heartbeatTask.IsCompleted)
                                    await StopHeartbeatBeforeProvisioningAsync(hbCts, heartbeatTask, heartbeatStopTimeout,
                                        delegate { try { activeStream.Dispose(); } catch { } }).ConfigureAwait(false);
                            }

                            if (provisioned)
                            {
                                return Finish(true, "Provisioned", null, attempts, "Pairing provisioning completed; candidate mode stopped. D.1.6 handshake is still required for Ready.");
                            }
                            if (stopLoopImmediatelyFailClosed)
                            {
                                return Finish(false, lastError, lastError, attempts, "Candidate mode stopped Fail-Closed (" + lastError + ").");
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        return Finish(false, "Cancelled", "OperationCanceled", attempts, "Candidate mode cancelled.");
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is TimeoutException || ex is OperationCanceledException)
                    {
                        lastError = ex is OperationCanceledException ? "ConnectTimeout" : "PairingTransportClosed";
                    }
                    finally
                    {
                        if (activeStream != null) { try { activeStream.Dispose(); } catch { } }
                        NotifyActiveStream(null);
                    }

                    if (cancellationToken.IsCancellationRequested)
                        return Finish(false, "Cancelled", "OperationCanceled", attempts, "Candidate mode cancelled.");

                    if (attempts < maxAttempts && DateTimeOffset.UtcNow < deadlineUtc && retryDelay > TimeSpan.Zero)
                    {
                        try { await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false); }
                        catch (OperationCanceledException)
                        {
                            return Finish(false, "Cancelled", "OperationCanceled", attempts, "Candidate mode cancelled.");
                        }
                    }
                }

                return Finish(false, "Cancelled", "OperationCanceled", attempts, "Candidate mode cancelled.");
            }
            catch (Exception ex)
            {
                return Finish(false, "CandidateError", lastError ?? ex.GetType().Name, attempts, "Candidate mode stopped on error (Fail-Closed).");
            }
        }

        /// <summary>
        /// P-4.1.1 Fix C sequence used by RunAsync (single implementation, directly unit-testable):
        /// 1) forbid new heartbeats + 2) cancel dedicated heartbeatCts + 3) await FULL completion of heartbeatTask
        /// within HeartbeatShutdownTimeout (and require RanToCompletion) -> 6) on timeout/fault close connection and Fail-Closed.
        /// 7) If heartbeat did not complete cleanly, provisioning is NEVER called.
        /// </summary>
        public static async Task<bool> StopHeartbeatBeforeProvisioningAsync(
            CancellationTokenSource heartbeatCts,
            Task heartbeatTask,
            TimeSpan timeout,
            Action closeConnectionOnFailure)
        {
            if (heartbeatCts == null || heartbeatTask == null)
            {
                SafeInvoke(closeConnectionOnFailure);
                return false;
            }

            try { heartbeatCts.Cancel(); } catch (ObjectDisposedException) { }

            TimeSpan limit = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(2);
            bool timedOut = false;
            using (var delayCts = new CancellationTokenSource())
            {
                Task delayTask = Task.Delay(limit, delayCts.Token);
                Task finished = await Task.WhenAny(heartbeatTask, delayTask).ConfigureAwait(false);
                timedOut = !ReferenceEquals(finished, heartbeatTask);
                if (!timedOut) { try { delayCts.Cancel(); } catch { } }
            }

            if (timedOut || heartbeatTask.Status != TaskStatus.RanToCompletion)
            {
                SafeInvoke(closeConnectionOnFailure);
                return false;
            }

            try { await heartbeatTask.ConfigureAwait(false); }
            catch { SafeInvoke(closeConnectionOnFailure); return false; }
            return true;
        }

        /// <summary>
        /// Runs provisioning ONLY after heartbeat task has fully completed cleanly (and secret gate still NotFound).
        /// On heartbeat timeout/exception or non-NotFound secret state returns Failure WITHOUT touching stream for provisioning.
        /// </summary>
        public async Task<ProvisioningClientResult> StopHeartbeatAndProvisionAsync(
            Stream stream,
            CancellationTokenSource heartbeatCts,
            Task heartbeatTask,
            AddInCandidateOptions options,
            CancellationToken exchangeToken)
        {
            LastProvisioningStartedAfterConfirmedHeartbeatStop = false;
            AddInCandidateOptions effective = options ?? _options;

            bool hbStopped = await StopHeartbeatBeforeProvisioningAsync(
                heartbeatCts, heartbeatTask, effective.HeartbeatShutdownTimeout,
                delegate { try { if (stream != null) stream.Dispose(); } catch { } }).ConfigureAwait(false);

            if (!hbStopped)
            {
                return new ProvisioningClientResult
                {
                    Success = false,
                    ErrorCode = "HeartbeatShutdownTimeout",
                    Message = "Heartbeat task did not complete cleanly within its shutdown bound; connection closed and provisioning was NOT started (Fail-Closed)."
                };
            }

            if (stream == null)
                return new ProvisioningClientResult { Success = false, ErrorCode = "PairingTransportClosed", Message = "Stream is null after heartbeat stop." };

            // P-4.1.1 §4: re-check secret state right before Pairing so Unavailable/Invalid never starts Pairing.
            CredentialItemStatus gate = await ReadSecretGateAsync(exchangeToken).ConfigureAwait(false);
            if (gate != CredentialItemStatus.NotFound)
            {
                string code = gate == CredentialItemStatus.Found ? "SecretAlreadyPresent"
                    : gate == CredentialItemStatus.Unavailable ? "SecretStoreUnavailable" : "SecretStoreInvalid";
                return new ProvisioningClientResult
                {
                    Success = false,
                    ErrorCode = code,
                    Message = "Provisioning blocked by secret store gate state (" + code + ") after heartbeat stop (Fail-Closed)."
                };
            }

            LastProvisioningStartedAfterConfirmedHeartbeatStop = true;
            return await AddInProvisioningClient.RunOverConnectedStreamAsync(
                stream,
                _session.AdapterId,
                _session.AdapterInstanceId,
                Guid.NewGuid().ToString("D"),
                _session,
                _secretStore,
                exchangeToken).ConfigureAwait(false);
        }

        private async Task HeartbeatLoopAsync(Stream stream, TimeSpan interval, CancellationToken hbToken, TimeSpan writeBound)
        {
            // Cancellation of hbToken cancels Task.Delay and forbids starting any new heartbeat write immediately.
            // An already-started frame write is given a bounded write window to complete whole-frame (never half-aborted
            // by token cancellation mid-frame); if it does not finish within writeBound or faults, this task FAULTS so
            // StopHeartbeatBeforeProvisioningAsync refuses provisioning on an unconfirmed stream.
            while (!hbToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, hbToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (hbToken.IsCancellationRequested) break;

                bool gateEntered = false;
                try
                {
                    try { await _writeGate.WaitAsync(hbToken).ConfigureAwait(false); gateEntered = true; }
                    catch (OperationCanceledException) { break; }

                    if (hbToken.IsCancellationRequested) break;

                    Task writeTask = WriteHeartbeatFrameAsync(stream);
                    using (var delayCts = new CancellationTokenSource())
                    {
                        Task limitTask = Task.Delay(writeBound, delayCts.Token);
                        Task finished = await Task.WhenAny(writeTask, limitTask).ConfigureAwait(false);
                        if (!ReferenceEquals(finished, writeTask))
                            throw new TimeoutException("Heartbeat frame write did not complete within bounded window before shutdown.");
                        delayCts.Cancel();
                    }
                    await writeTask.ConfigureAwait(false);
                }
                finally
                {
                    if (gateEntered) { try { _writeGate.Release(); } catch { } }
                }
            }
        }

        private static Task WriteHeartbeatFrameAsync(Stream stream)
        {
            return PairingCandidateCodec.WriteAsync(stream, new PairingCandidateEnvelope
            {
                Version = PairingCandidateCodec.ProtocolVersion,
                Kind = PairingCandidateMessageKinds.CandidateHeartbeat
            }, CancellationToken.None);
        }

        private async Task<CredentialItemStatus> ReadSecretGateAsync(CancellationToken ct)
        {
            if (_session.HasActiveSecret) return CredentialItemStatus.Found;
            CredentialItemReadResult r = await AdapterSecretStatusReader.ReadAsync(_secretStore, _session.AdapterId, ct).ConfigureAwait(false);
            return r != null ? r.Status : CredentialItemStatus.Unavailable;
        }

        private static TimeSpan ResolveHeartbeatStopTimeout(AddInCandidateOptions o)
        {
            return o.HeartbeatShutdownTimeout > TimeSpan.Zero ? o.HeartbeatShutdownTimeout : TimeSpan.FromSeconds(2);
        }

        private static TimeSpan ResolveHeartbeatWriteBound(TimeSpan stopTimeout)
        {
            double ms = stopTimeout.TotalMilliseconds * 0.8;
            if (ms < 100) ms = 100;
            if (ms > 2000) ms = 2000;
            return TimeSpan.FromMilliseconds(ms);
        }

        private Task WriteEnvelopeAsync(Stream stream, PairingCandidateEnvelope env, CancellationToken ct)
        {
            return PairingCandidateCodec.WriteAsync(stream, env, ct);
        }

        private void NotifyActiveStream(Stream s)
        {
            try { if (_onActiveStreamChanged != null) _onActiveStreamChanged(s); } catch { }
        }

        private static void SafeInvoke(Action action)
        {
            if (action == null) return;
            try { action(); } catch { }
        }

        private static AddInCandidateResult Finish(bool success, string reason, string err, int attempts, string message)
        {
            return new AddInCandidateResult
            {
                Success = success,
                StopReason = reason,
                LastErrorCode = err,
                AttemptsMade = attempts,
                Message = message
            };
        }
    }
}
