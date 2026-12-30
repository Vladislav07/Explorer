using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Chat;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Conversations;
using SolidPilot.ApplicationHost.Integration;
using SolidPilot.ApplicationHost.Context;
using SolidPilot.Core.Context;
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Core.Operations;

namespace SolidPilot.ApplicationHost.Ipc
{
    /// <summary>
    /// Per-connection IPC session. Read loop never blocks on a running long operation:
    /// long operations execute on background tasks and communicate via a serialized write gate,
    /// so Ping and CancelRequest continue to be processed during streaming/progress.
    /// </summary>
    public sealed class IpcClientSession
    {
        private const int WriteTimeoutMilliseconds = 15000;

        private readonly Stream _stream;
        private readonly CancellationTokenSource _hostShutdownCts;
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, ActiveOperation> _activeOperations =
            new ConcurrentDictionary<string, ActiveOperation>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _sessionCts = new CancellationTokenSource();
        private readonly ChatCommandProcessor _chatProcessor;
        private readonly ConversationIpcHandler _conversationHandler;
        private readonly PairingUiIpcService _pairingUiService;
        private readonly ConcurrentDictionary<string, byte> _chatRequestIds = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _explicitCancelRequests = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        public bool ShutdownRequested { get; private set; }

        public IpcClientSession(
            Stream stream,
            CancellationTokenSource hostShutdownCts,
            KimiProvider llmProvider = null,
            KimiProviderOptions kimiOptions = null,
            ConversationPersistenceService persistence = null,
            ModelContextLimitResolver modelLimits = null,
            ITokenEstimator remoteTokenEstimator = null,
            PairingUiIpcService pairingUiService = null)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _hostShutdownCts = hostShutdownCts ?? throw new ArgumentNullException(nameof(hostShutdownCts));
            _pairingUiService = pairingUiService;
            _chatProcessor = llmProvider != null && kimiOptions != null
                ? new ChatCommandProcessor(llmProvider, kimiOptions, persistence, modelLimits, remoteTokenEstimator)
                : null;
            _conversationHandler = persistence != null ? new ConversationIpcHandler(persistence) : null;
        }

        public async Task RunAsync(CancellationToken hostShutdownToken)
        {
            var runningTasks = new List<Task>();
            // Link host-level shutdown into session token so an idle ReadFrameAsync unblocks immediately on Ctrl+C/shutdown.
            using (hostShutdownToken.Register(() =>
            {
                try
                {
                    _sessionCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Session already disposed.
                }
            }))
            {
                try
                {
                    while (!_sessionCts.IsCancellationRequested)
                    {
                        byte[] frame;
                        try
                        {
                            frame = await IpcFraming.ReadFrameAsync(_stream, _sessionCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (_sessionCts.IsCancellationRequested)
                        {
                            break;
                        }
                        catch (IpcProtocolException ex)
                        {
                            // Frame length is invalid or oversized: byte-stream framing is desynchronized.
                            // Do not allocate/read further frames; log and close this connection cleanly.
                            Console.WriteLine("[Host] Closing connection due to framing error " + ex.ErrorCode + ": " + ex.Message);
                            break;
                        }
                        catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                        {
                            Console.WriteLine("[Host] Connection read ended: " + ex.Message);
                            break;
                        }

                        if (frame == null)
                        {
                            Console.WriteLine("[Host] Client closed pipe (clean EOF).");
                            break;
                        }

                        IpcEnvelope envelope;
                        try
                        {
                            envelope = IpcMessageCodec.DecodeEnvelope(frame);
                        }
                        catch (IpcProtocolException ex)
                        {
                            await TrySendFailureAsync(Guid.Empty.ToString(), ex.ErrorCode, ex.Message).ConfigureAwait(false);
                            continue;
                        }

                        try
                        {
                            IpcMessageCodec.ValidateEnvelope(envelope);
                        }
                        catch (IpcProtocolException ex)
                        {
                            string correlationId = string.IsNullOrWhiteSpace(envelope.RequestId)
                                ? Guid.Empty.ToString()
                                : envelope.RequestId;
                            Console.WriteLine("[Host] Envelope validation failed: " + ex.ErrorCode);
                            await TrySendFailureAsync(correlationId, ex.ErrorCode, ex.Message).ConfigureAwait(false);
                            continue;
                        }

                        bool stopSession = await DispatchAsync(envelope, hostShutdownToken, runningTasks).ConfigureAwait(false);
                        if (stopSession)
                        {
                            break;
                        }
                    }
                }
                finally
                {
                    try
                    {
                        _sessionCts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // Already cancelled.
                    }

                    foreach (var pair in _activeOperations)
                    {
                        try
                        {
                            pair.Value.Cancellation.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Operation already finished.
                        }
                    }

                    if (runningTasks.Count > 0)
                    {
                        try
                        {
                            await Task.WhenAny(Task.WhenAll(runningTasks), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Individual operation exceptions are handled inside their own tasks.
                        }
                    }
                }
            }
        }

        private async Task<bool> DispatchAsync(
            IpcEnvelope envelope,
            CancellationToken hostShutdownToken,
            List<Task> runningTasks)
        {
            try
            {
                if (PairingUiIpcService.IsPairingUiType(envelope.MessageType))
                {
                    if (_pairingUiService != null &&
                        await _pairingUiService.TryHandleAsync(envelope, SendAsync, runningTasks, _sessionCts.Token, hostShutdownToken).ConfigureAwait(false))
                    {
                        return false;
                    }
                    if (_pairingUiService == null)
                    {
                        await SendAsync(IpcMessageCodec.Create(
                            IpcMessageTypes.PairingStatus,
                            envelope.RequestId,
                            PairingUiIpcService.UnavailableStatus(null))).ConfigureAwait(false);
                        return false;
                    }
                }
                else if (envelope.MessageType == IpcMessageTypes.CancelRequest && _pairingUiService != null)
                {
                    if (await _pairingUiService.TryHandleAsync(envelope, SendAsync, runningTasks, _sessionCts.Token, hostShutdownToken).ConfigureAwait(false))
                    {
                        return false;
                    }
                }

                if (_conversationHandler != null &&
                    await _conversationHandler.TryHandleAsync(envelope, SendAsync).ConfigureAwait(false))
                {
                    return false;
                }

                if (_conversationHandler == null && IsConversationCrudType(envelope.MessageType))
                {
                    await TrySendFailureAsync(
                        envelope.RequestId,
                        "StorageUnavailable",
                        "Локальное хранилище истории SQLite недоступно в Application Host.").ConfigureAwait(false);
                    return false;
                }

                switch (envelope.MessageType)
                {
                    case IpcMessageTypes.PingRequest:
                    {
                        var payload = IpcMessageCodec.GetPayload<PingRequestPayload>(envelope);
                        if (payload.Message == null)
                        {
                            await TrySendFailureAsync(
                                envelope.RequestId,
                                IpcErrorCodes.InvalidPayload,
                                "PingRequest payload must contain non-null Message.").ConfigureAwait(false);
                            return false;
                        }

                        await SendAsync(IpcMessageCodec.Create(
                            IpcMessageTypes.PingResponse,
                            envelope.RequestId,
                            new PingResponsePayload
                            {
                                Echo = payload.Message,
                                ClientTimestampUtc = payload.ClientTimestampUtc,
                                HostTimestampUtc = DateTime.UtcNow.ToString("O")
                            },
                            envelope.ConversationId)).ConfigureAwait(false);
                        return false;
                    }

                    case IpcMessageTypes.StartOperationRequest:
                    {
                        var payload = IpcMessageCodec.GetPayload<StartOperationRequestPayload>(envelope);
                        if (payload.TotalSteps <= 0 || payload.TotalSteps > 1000 ||
                            payload.StepDelayMilliseconds <= 0 || payload.StepDelayMilliseconds > 60000)
                        {
                            await TrySendFailureAsync(
                                envelope.RequestId,
                                IpcErrorCodes.InvalidPayload,
                                "TotalSteps must be 1..1000 and StepDelayMilliseconds must be 1..60000.").ConfigureAwait(false);
                            return false;
                        }

                        var operationCts = CancellationTokenSource.CreateLinkedTokenSource(
                            _sessionCts.Token, hostShutdownToken);
                        var active = new ActiveOperation(operationCts);

                        if (!_activeOperations.TryAdd(envelope.RequestId, active))
                        {
                            operationCts.Dispose();
                            await TrySendFailureAsync(
                                envelope.RequestId,
                                IpcErrorCodes.DuplicateRequestId,
                                "An operation with this RequestId is already active.").ConfigureAwait(false);
                            return false;
                        }

                        try
                        {
                            await SendAsync(IpcMessageCodec.Create(
                                IpcMessageTypes.OperationStarted,
                                envelope.RequestId,
                                new OperationStartedPayload
                                {
                                    TotalSteps = payload.TotalSteps,
                                    StartedAtUtc = DateTime.UtcNow.ToString("O")
                                },
                                envelope.ConversationId)).ConfigureAwait(false);

                            Task opTask = Task.Run(() => RunLongOperationAsync(envelope, payload, active));
                            runningTasks.Add(opTask);
                            return false;
                        }
                        catch
                        {
                            // Do not leak registration/CTS if session fails before the operation task is started.
                            ActiveOperation removed;
                            _activeOperations.TryRemove(envelope.RequestId, out removed);
                            operationCts.Dispose();
                            throw;
                        }
                    }

                    case IpcMessageTypes.CancelRequest:
                    {
                        var payload = IpcMessageCodec.GetPayload<CancelRequestPayload>(envelope);
                        string targetRequestId = string.IsNullOrWhiteSpace(payload.TargetRequestId)
                            ? envelope.RequestId
                            : payload.TargetRequestId;

                        ActiveOperation active;
                        if (_activeOperations.TryGetValue(targetRequestId, out active))
                        {
                            Console.WriteLine("[Host] Cancelling operation " + ShortId(targetRequestId));
                            if (_chatRequestIds.ContainsKey(targetRequestId))
                            {
                                _explicitCancelRequests[targetRequestId] = 0;
                            }

                            try
                            {
                                active.Cancellation.Cancel();
                            }
                            catch (ObjectDisposedException)
                            {
                                // Operation finished between lookup and cancel.
                            }
                        }
                        else
                        {
                            await TrySendFailureAsync(
                                targetRequestId,
                                IpcErrorCodes.OperationNotFound,
                                "No active operation found for RequestId " + targetRequestId + ".").ConfigureAwait(false);
                        }

                        return false;
                    }

                    case IpcMessageTypes.HostShutdownRequest:
                    {
                        await SendAsync(IpcMessageCodec.Create(
                            IpcMessageTypes.HostShutdownResponse,
                            envelope.RequestId,
                            new HostShutdownResponsePayload
                            {
                                Accepted = true,
                                Message = "Host shutdown accepted."
                            },
                            envelope.ConversationId)).ConfigureAwait(false);

                        ShutdownRequested = true;
                        return true;
                    }

                    case IpcMessageTypes.ChatCompletionRequest:
                    {
                        if (_chatProcessor == null)
                        {
                            await TrySendChatFailureUnconfiguredAsync(envelope, sendProcessorUnavailable: true).ConfigureAwait(false);
                            return false;
                        }

                        Task chatTask = _chatProcessor.RunChatAsync(
                            envelope,
                            _sessionCts.Token,
                            SendAsync,
                            TryRegisterOperation,
                            RemoveOperation,
                            TryConsumeUserCancellation);
                        runningTasks.Add(chatTask);
                        return false;
                    }

                    case IpcMessageTypes.SetApiKeyRequest:
                    {
                        // Dedicated secret-bearing command — payload is never logged or echoed.
                        if (_chatProcessor != null)
                        {
                            await _chatProcessor.HandleSetApiKeyAsync(envelope, SendAsync).ConfigureAwait(false);
                        }

                        return false;
                    }

                    case IpcMessageTypes.GetApiKeyStatusRequest:
                    {
                        if (_chatProcessor != null)
                        {
                            await _chatProcessor.HandleGetApiKeyStatusAsync(envelope, SendAsync).ConfigureAwait(false);
                        }

                        return false;
                    }

                    case IpcMessageTypes.DeleteApiKeyRequest:
                    {
                        if (_chatProcessor != null)
                        {
                            await _chatProcessor.HandleDeleteApiKeyAsync(envelope, SendAsync).ConfigureAwait(false);
                        }

                        return false;
                    }

                    case IpcMessageTypes.ValidateProviderRequest:
                    {
                        if (_chatProcessor != null)
                        {
                            Task validateTask = _chatProcessor.RunValidateProviderAsync(envelope, _sessionCts.Token, SendAsync);
                            runningTasks.Add(validateTask);
                        }

                        return false;
                    }

                    default:
                        await TrySendFailureAsync(
                            envelope.RequestId,
                            IpcErrorCodes.UnknownMessageType,
                            "Unsupported message type " + envelope.MessageType).ConfigureAwait(false);
                        return false;
                }
            }
            catch (IpcProtocolException ex)
            {
                await TrySendFailureAsync(envelope.RequestId, ex.ErrorCode, ex.Message).ConfigureAwait(false);
                return false;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                Console.WriteLine("[Host] Send/receive transport error in session: " + ex.Message);
                return true;
            }
            catch (Exception ex)
            {
                // An unexpected application/protocol failure on one command must never kill the Host process.
                Console.WriteLine("[Host] Unexpected dispatch exception: " + ex.GetType().Name + ": " + ex.Message);
                await TrySendFailureAsync(envelope.RequestId, IpcErrorCodes.OperationException, ex.Message).ConfigureAwait(false);
                return false;
            }
        }

        private async Task RunLongOperationAsync(
            IpcEnvelope requestEnvelope,
            StartOperationRequestPayload payload,
            ActiveOperation active)
        {
            int lastCompletedStep = 0;
            try
            {
                await LongTestOperationRunner.RunAsync(
                    payload.TotalSteps,
                    TimeSpan.FromMilliseconds(payload.StepDelayMilliseconds),
                    async step =>
                    {
                        lastCompletedStep = step;
                        await SendAsync(IpcMessageCodec.Create(
                            IpcMessageTypes.OperationProgress,
                            requestEnvelope.RequestId,
                            new OperationProgressPayload
                            {
                                CurrentStep = step,
                                TotalSteps = payload.TotalSteps,
                                Message = "Step " + step + " of " + payload.TotalSteps
                            },
                            requestEnvelope.ConversationId)).ConfigureAwait(false);
                    },
                    active.Cancellation.Token).ConfigureAwait(false);

                await TrySendCompletedAsync(
                    requestEnvelope,
                    OperationOutcomes.Succeeded,
                    lastCompletedStep,
                    "Operation completed successfully.").ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("[Host] Operation cancelled: " + ShortId(requestEnvelope.RequestId) +
                    " after step " + lastCompletedStep);
                await TrySendCompletedAsync(
                    requestEnvelope,
                    OperationOutcomes.Cancelled,
                    lastCompletedStep,
                    "Operation cancelled.").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Transport closed or send timed out: session teardown handles the connection.
                Console.WriteLine("[Host] Operation ended without sending completion (" + ex.GetType().Name + ").");
            }
            finally
            {
                ActiveOperation ignored;
                _activeOperations.TryRemove(requestEnvelope.RequestId, out ignored);
                active.Cancellation.Dispose();
            }
        }

        private async Task TrySendCompletedAsync(
            IpcEnvelope requestEnvelope,
            string outcome,
            int completedSteps,
            string message)
        {
            try
            {
                await SendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.OperationCompleted,
                    requestEnvelope.RequestId,
                    new OperationCompletedPayload
                    {
                        Outcome = outcome,
                        CompletedSteps = completedSteps,
                        Message = message,
                        CompletedAtUtc = DateTime.UtcNow.ToString("O")
                    },
                    requestEnvelope.ConversationId)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[Host] Could not deliver operation completion: " + ex.GetType().Name);
            }
        }

        private async Task TrySendFailureAsync(string requestId, string errorCode, string message)
        {
            try
            {
                await SendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.OperationFailed,
                    string.IsNullOrWhiteSpace(requestId) ? Guid.Empty.ToString() : requestId,
                    new OperationFailedPayload
                    {
                        ErrorCode = errorCode,
                        Message = message
                    })).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Client pipe closed or write timed out before failure could be delivered.
            }
        }

        internal bool TryRegisterOperation(string requestId, CancellationTokenSource cts)
        {
            bool added = _activeOperations.TryAdd(requestId, new ActiveOperation(cts));
            if (added) _chatRequestIds[requestId] = 0;
            return added;
        }

        internal void RemoveOperation(string requestId, CancellationTokenSource cts)
        {
            ActiveOperation existing;
            if (_activeOperations.TryGetValue(requestId, out existing) && ReferenceEquals(existing.Cancellation, cts))
            {
                ActiveOperation removed;
                _activeOperations.TryRemove(requestId, out removed);
                byte ignoredByte;
                _chatRequestIds.TryRemove(requestId, out ignoredByte);
                _explicitCancelRequests.TryRemove(requestId, out ignoredByte);
            }
        }

        private bool TryConsumeUserCancellation(string requestId)
        {
            return _explicitCancelRequests.TryRemove(requestId, out _);
        }

        private static bool IsConversationCrudType(string messageType)
        {
            return messageType == IpcMessageTypes.CreateConversation ||
                   messageType == IpcMessageTypes.ListConversations ||
                   messageType == IpcMessageTypes.GetConversation ||
                   messageType == IpcMessageTypes.RenameConversation ||
                   messageType == IpcMessageTypes.DeleteConversation;
        }

        private Task TrySendChatFailureUnconfiguredAsync(IpcEnvelope envelope, bool sendProcessorUnavailable)
        {
            return TrySendFailureAsync(
                envelope.RequestId,
                IpcErrorCodes.OperationException,
                "Chat processor is not configured on this Host.");
        }

        private async Task SendAsync(IpcEnvelope envelope)
        {
            byte[] bytes = IpcMessageCodec.Encode(envelope);
            using (var writeTimeoutCts = new CancellationTokenSource(WriteTimeoutMilliseconds))
            {
                await _writeGate.WaitAsync(writeTimeoutCts.Token).ConfigureAwait(false);
                try
                {
                    await IpcFraming.WriteFrameAsync(_stream, bytes, writeTimeoutCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }
            }
        }

        private static string ShortId(string id)
        {
            return string.IsNullOrEmpty(id) || id.Length <= 8 ? id : id.Substring(0, 8);
        }

        private sealed class ActiveOperation
        {
            public ActiveOperation(CancellationTokenSource cancellation)
            {
                Cancellation = cancellation;
            }

            public CancellationTokenSource Cancellation { get; }
        }
    }
}
