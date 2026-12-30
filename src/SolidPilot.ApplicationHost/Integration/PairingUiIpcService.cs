using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Contracts.Pil.Provisioning;

namespace SolidPilot.ApplicationHost.Integration
{
    /// <summary>
    /// UI IPC bridge for Pairing over the EXISTING UI IpcServer/IpcClientSession pipeline (P-4.1 §3.2).
    /// - Handles 4 new backward-compatible UI message types via IpcMessageCodec (no parallel IPC framing/envelope).
    /// - Uses existing CancelRequest for cancelling an in-flight Pairing started with that RequestId.
    /// - Runs long provisioning on background tasks so Ping, Cancel and chat control messages are never blocked.
    /// - Sends only safe PairingCandidateInfo / PairingStatus DTOs — never secrets or PairingGrant values.
    /// - Fail-Closed when registry/service unavailable or cancellation/timeout/disconnect occurs.
    /// </summary>
    public sealed class PairingUiIpcService
    {
        private readonly PairingCandidateRegistry _registry;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activePairings =
            new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);

        public PairingUiIpcService(PairingCandidateRegistry registry)
        {
            _registry = registry;
        }

        public static bool IsPairingUiType(string messageType)
        {
            return messageType == IpcMessageTypes.PairingCandidatesRequest
                || messageType == IpcMessageTypes.PairingDecisionRequest
                || messageType == IpcMessageTypes.PairingCandidatesResponse
                || messageType == IpcMessageTypes.PairingStatus;
        }

        public static PairingStatusPayload UnavailableStatus(string message)
        {
            return new PairingStatusPayload
            {
                Outcome = PairingUiOutcomes.Failed,
                Success = false,
                ErrorCode = "PairingUnavailable",
                Message = message ?? "Pairing service is unavailable on Host (Fail-Closed).",
                TimestampUtc = DateTime.UtcNow.ToString("O")
            };
        }

        /// <summary>
        /// Returns true when envelope was handled by Pairing UI service. For non-pairing CancelRequest returns false
        /// so existing operation cancellation runs unchanged.
        /// </summary>
        public async Task<bool> TryHandleAsync(
            IpcEnvelope envelope,
            Func<IpcEnvelope, Task> sendAsync,
            List<Task> runningTasks,
            CancellationToken sessionToken,
            CancellationToken hostShutdownToken)
        {
            if (envelope == null || sendAsync == null) return false;

            if (envelope.MessageType == IpcMessageTypes.PairingCandidatesRequest)
            {
                if (_registry == null)
                {
                    await sendAsync(IpcMessageCodec.Create(IpcMessageTypes.PairingStatus, envelope.RequestId, UnavailableStatus(null))).ConfigureAwait(false);
                    return true;
                }
                // Validate payload shape via typed getter (rejects mismatched payload JSON).
                IpcMessageCodec.GetPayload<EmptyPayload>(envelope);
                List<PairingCandidateInfo> list = _registry.GetCandidatesSnapshot();
                await sendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.PairingCandidatesResponse,
                    envelope.RequestId,
                    new PairingCandidatesResponsePayload
                    {
                        Candidates = list,
                        ServerTimeUtc = DateTime.UtcNow.ToString("O")
                    })).ConfigureAwait(false);
                return true;
            }

            if (envelope.MessageType == IpcMessageTypes.PairingDecisionRequest)
            {
                var p = IpcMessageCodec.GetPayload<PairingDecisionRequestPayload>(envelope);
                if (_registry == null)
                {
                    await sendAsync(IpcMessageCodec.Create(IpcMessageTypes.PairingStatus, envelope.RequestId, UnavailableStatus(null))).ConfigureAwait(false);
                    return true;
                }

                PairingPromptDecision decision = _registry.EvaluateDecision(p.PromptToken, p.Approved);
                if (decision.Kind == PairingPromptDecisionKind.Rejected)
                {
                    await sendAsync(IpcMessageCodec.Create(
                        IpcMessageTypes.PairingStatus,
                        envelope.RequestId,
                        BuildStatus(PairingUiOutcomes.Failed, false, decision.ErrorCode, decision.Message, decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId))).ConfigureAwait(false);
                    return true;
                }

                if (decision.Kind == PairingPromptDecisionKind.CancelledByUser)
                {
                    await sendAsync(IpcMessageCodec.Create(
                        IpcMessageTypes.PairingStatus,
                        envelope.RequestId,
                        BuildStatus(PairingUiOutcomes.Cancelled, false, decision.ErrorCode, decision.Message, decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId))).ConfigureAwait(false);
                    return true;
                }

                // Approved by explicit user: create linked token for background task and notify Started immediately.
                var opCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, hostShutdownToken);
                if (!_activePairings.TryAdd(envelope.RequestId, opCts))
                {
                    opCts.Dispose();
                    await sendAsync(IpcMessageCodec.Create(
                        IpcMessageTypes.PairingStatus,
                        envelope.RequestId,
                        BuildStatus(PairingUiOutcomes.Failed, false, "DuplicateRequestId", "Pairing with this RequestId already active.", decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId))).ConfigureAwait(false);
                    return true;
                }

                try
                {
                    await sendAsync(IpcMessageCodec.Create(
                        IpcMessageTypes.PairingStatus,
                        envelope.RequestId,
                        BuildStatus(PairingUiOutcomes.Started, true, null, "Pairing принято после явного подтверждения; выполняется проверка идентичности и provisioning.", decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId))).ConfigureAwait(false);

                    string sessionTicketId = decision.SessionTicketId;
                    string requestId = envelope.RequestId;
                    Task task = Task.Run(() => RunPairingBackgroundAsync(requestId, sessionTicketId, decision, opCts, sendAsync, hostShutdownToken));
                    if (runningTasks != null) runningTasks.Add(task);
                    return true;
                }
                catch
                {
                    CancellationTokenSource removed;
                    _activePairings.TryRemove(envelope.RequestId, out removed);
                    opCts.Cancel();
                    opCts.Dispose();
                    throw;
                }
            }

            if (envelope.MessageType == IpcMessageTypes.CancelRequest)
            {
                var cancel = IpcMessageCodec.GetPayload<CancelRequestPayload>(envelope);
                string target = string.IsNullOrWhiteSpace(cancel.TargetRequestId) ? envelope.RequestId : cancel.TargetRequestId;
                CancellationTokenSource cts;
                if (_activePairings.TryGetValue(target, out cts))
                {
                    try { cts.Cancel(); } catch { }
                    return true; // final PairingStatus(Cancelled) is sent by background task once cleanup completes
                }
                return false; // not a Pairing operation -> let existing session CancelRequest handling run
            }

            // PairingCandidatesResponse / PairingStatus are Host->UI directions; reject if sent by a UI client.
            if (IsPairingUiType(envelope.MessageType))
            {
                await sendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.PairingStatus,
                    envelope.RequestId,
                    BuildStatus(PairingUiOutcomes.Failed, false, "InvalidDirection", "Message direction not allowed for UI client.", null, null, null))).ConfigureAwait(false);
                return true;
            }

            return false;
        }

        private async Task RunPairingBackgroundAsync(
            string requestId,
            string sessionTicketId,
            PairingPromptDecision decision,
            CancellationTokenSource opCts,
            Func<IpcEnvelope, Task> sendAsync,
            CancellationToken hostShutdownToken)
        {
            PairingStatusPayload status;
            try
            {
                var result = await _registry.RunPairingSessionAsync(sessionTicketId, opCts.Token).ConfigureAwait(false);
                if (result != null && result.Success)
                {
                    status = BuildStatus(PairingUiOutcomes.Succeeded, true, null,
                        "Pairing успешно завершён (обе локальные записи секрета сохранены и проверены; Active в реестре адаптеров). Для Ready требуется D.1.6 handshake.",
                        decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId);
                }
                else if (opCts.IsCancellationRequested)
                {
                    status = BuildStatus(PairingUiOutcomes.Cancelled, false, "OperationCanceled",
                        "Pairing отменён пользователем или закрытием сессии (Fail-Closed).",
                        decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId);
                }
                else
                {
                    string code = result != null ? result.ErrorCode : "PairingFailed";
                    if (code == "OperationTimeout" && opCts.IsCancellationRequested) code = "OperationCanceled";
                    bool cancelled = opCts.IsCancellationRequested && !hostShutdownToken.IsCancellationRequested;
                    status = BuildStatus(cancelled ? PairingUiOutcomes.Cancelled : PairingUiOutcomes.Failed, false, code,
                        result != null ? result.Message : "Pairing failed closed.",
                        decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId);
                }
            }
            catch (OperationCanceledException)
            {
                status = BuildStatus(PairingUiOutcomes.Cancelled, false, "OperationCanceled", "Pairing cancelled (Fail-Closed).", decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId);
            }
            catch (Exception ex)
            {
                status = BuildStatus(PairingUiOutcomes.Failed, false, "PairingException", "Pairing failed closed (" + ex.GetType().Name + ").", decision.AdapterId, decision.AdapterInstanceId, decision.ClientProcessId);
            }
            finally
            {
                CancellationTokenSource removed;
                _activePairings.TryRemove(requestId, out removed);
                opCts.Dispose();
            }

            try
            {
                await sendAsync(IpcMessageCodec.Create(IpcMessageTypes.PairingStatus, requestId, status)).ConfigureAwait(false);
            }
            catch
            {
                // Client disconnected before completion could be delivered — Host state remains Fail-Closed.
            }
        }

        private static PairingStatusPayload BuildStatus(string outcome, bool success, string code, string message, string adapterId, string adapterInstanceId, int? pid)
        {
            return new PairingStatusPayload
            {
                Outcome = outcome,
                Success = success,
                ErrorCode = code,
                Message = message,
                AdapterId = adapterId,
                AdapterInstanceId = adapterInstanceId,
                ClientProcessId = pid,
                TimestampUtc = DateTime.UtcNow.ToString("O")
            };
        }
    }
}
