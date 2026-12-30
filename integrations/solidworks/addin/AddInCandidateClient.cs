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
    /// Bounded candidate-mode settings (P-4.1, §3.3): finite MaxConnectAttempts AND finite MaxWindowDuration —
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
    /// AddIn-side candidate mode over the fixed local candidate pipe (P-4.1).
    /// - Runs ONLY when no secret exists (checked via Session AND ISecretStore32 before every attempt).
    /// - Connects in a bounded background loop with heartbeats on a held open stream (never touches STA/UI or Bridge/T1/T2).
    /// - Waits for explicit Host CandidateApproved (which Host sends ONLY after UI user confirmation and identity checks).
    /// - On approval switches to the existing AddInProvisioningClient/ProvisioningClientCore on the SAME open stream.
    /// - Stops completely after successful provisioning (Complete("Paired") -> SetProvisionedSecret). Never marks Ready itself.
    /// - Before approved provisioning, never writes any secret to store.
    /// </summary>
    public sealed class AddInCandidateClient
    {
        private readonly AddInSessionState _session;
        private readonly ISecretStore32 _secretStore;
        private readonly AddInCandidateOptions _options;
        private readonly Action<Stream> _onActiveStreamChanged;

        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);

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
            int maxAttempts = _options.MaxConnectAttempts > 0 ? Math.Min(_options.MaxConnectAttempts, 10000) : 1;
            TimeSpan window = _options.MaxWindowDuration > TimeSpan.Zero ? _options.MaxWindowDuration : TimeSpan.FromMinutes(10);
            TimeSpan connectTimeout = _options.ConnectTimeout > TimeSpan.Zero ? _options.ConnectTimeout : TimeSpan.FromSeconds(2);
            TimeSpan retryDelay = _options.RetryDelay >= TimeSpan.Zero ? _options.RetryDelay : TimeSpan.FromSeconds(1);
            TimeSpan heartbeatInterval = _options.HeartbeatInterval > TimeSpan.Zero ? _options.HeartbeatInterval : TimeSpan.FromSeconds(2);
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

                    if (await HasAnySecretAsync(cancellationToken).ConfigureAwait(false))
                        return Finish(false, "SecretAlreadyPresent", null, attempts, "Secret already exists; candidate mode is not needed and does not run.");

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
                        {
                            var provisioningFlag = new Int32Box(0);
                            Task heartbeatTask = Task.Run(() => HeartbeatLoopAsync(activeStream, heartbeatInterval, () => Volatile.Read(ref provisioningFlag.Value) == 1, sessionCts.Token));
                            bool provisioned = false;

                            while (!sessionCts.IsCancellationRequested)
                            {
                                PairingCandidateEnvelope frame = await PairingCandidateCodec.ReadAsync(activeStream, sessionCts.Token).ConfigureAwait(false);
                                if (frame == null)
                                {
                                    lastError = "PairingTransportClosed";
                                    break; // server closed or disconnected candidate -> new connection would be a new candidate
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

                                // Verify Host approved THIS exact AddIn IDs before entering provisioning on this stream.
                                if (!string.Equals(frame.AdapterId, _session.AdapterId, StringComparison.Ordinal)
                                    || !string.Equals(frame.AdapterInstanceId, _session.AdapterInstanceId, StringComparison.Ordinal))
                                {
                                    lastError = "AdapterInstanceMismatch";
                                    break;
                                }

                                Volatile.Write(ref provisioningFlag.Value, 1);
                                sessionCts.CancelAfter(exchangeTimeout);
                                try { await Task.WhenAny(heartbeatTask, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false); } catch { }

                                ProvisioningClientResult prov = await AddInProvisioningClient.RunOverConnectedStreamAsync(
                                    activeStream,
                                    _session.AdapterId,
                                    _session.AdapterInstanceId,
                                    Guid.NewGuid().ToString("D"),
                                    _session,
                                    _secretStore,
                                    sessionCts.Token).ConfigureAwait(false);

                                if (prov != null && prov.Success)
                                {
                                    provisioned = true;
                                    break;
                                }

                                lastError = prov != null ? prov.ErrorCode : "PairingRequired";
                                break;
                            }

                            try { await Task.WhenAny(heartbeatTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false); } catch { }

                            if (provisioned)
                            {
                                // Drain Complete("Paired") already read by ProvisioningClientCore; now close and stop candidate mode permanently.
                                sessionCts.Token.ThrowIfCancellationRequested();
                                return Finish(true, "Provisioned", null, attempts, "Pairing provisioning completed; candidate mode stopped. D.1.6 handshake is still required for Ready.");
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

        private async Task HeartbeatLoopAsync(Stream stream, TimeSpan interval, Func<bool> stopSending, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !stopSending())
            {
                try
                {
                    await Task.Delay(interval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (ct.IsCancellationRequested || stopSending()) break;

                try
                {
                    await WriteEnvelopeAsync(stream, new PairingCandidateEnvelope
                    {
                        Version = PairingCandidateCodec.ProtocolVersion,
                        Kind = PairingCandidateMessageKinds.CandidateHeartbeat
                    }, ct).ConfigureAwait(false);
                }
                catch
                {
                    break; // main read loop observes EOF/transport close and handles reconnect
                }
            }
        }

        private async Task WriteEnvelopeAsync(Stream stream, PairingCandidateEnvelope env, CancellationToken ct)
        {
            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await PairingCandidateCodec.WriteAsync(stream, env, ct).ConfigureAwait(false);
            }
            finally
            {
                try { _writeGate.Release(); } catch { }
            }
        }

        private async Task<bool> HasAnySecretAsync(CancellationToken ct)
        {
            if (_session.HasActiveSecret) return true;
            try
            {
                byte[] b = await _secretStore.GetSecretAsync(_session.AdapterId, ct).ConfigureAwait(false);
                if (b == null) return false;
                bool ok = b.Length == 32;
                Array.Clear(b, 0, b.Length);
                return ok;
            }
            catch
            {
                return false; // store read error -> cannot establish secret presence; connection still cannot receive secret before Pairing
            }
        }

        private void NotifyActiveStream(Stream s)
        {
            try { if (_onActiveStreamChanged != null) _onActiveStreamChanged(s); } catch { }
        }

        private sealed class Int32Box
        {
            public int Value;
            public Int32Box(int v) { Value = v; }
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
