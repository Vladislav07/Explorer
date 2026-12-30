using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.Contracts.Ipc;

namespace SolidPilot.UI.Ipc
{
    /// <summary>
    /// Asynchronous Named Pipe client with one background read loop, write serialization,
    /// RequestId correlation and CancellationToken support. Never blocks the WPF UI thread.
    /// </summary>
    public sealed class IpcClient : IDisposable
    {
        private readonly ConcurrentDictionary<string, PendingCall> _pending =
            new ConcurrentDictionary<string, PendingCall>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);

        private NamedPipeClientStream _pipe;
        private CancellationTokenSource _lifetimeCts;
        private Task _readLoopTask;
        private int _connectionId;

        public event Action<IpcEnvelope> MessageReceived;
        public event Action<string> Disconnected;

        public bool IsConnected
        {
            get
            {
                try
                {
                    return _pipe != null && _pipe.IsConnected &&
                        (_readLoopTask == null || !_readLoopTask.IsCompleted);
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        public async Task ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
        {
            int connectionId = Interlocked.Increment(ref _connectionId);
            CancellationTokenSource previousCts = _lifetimeCts;
            Task previousLoop = _readLoopTask;
            Disconnect();

            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectCts.CancelAfter(timeout);
                try
                {
                    await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    pipe.Dispose();
                    throw new TimeoutException("Подключение к Named Pipe " + pipeName + " превысило таймаут " + timeout.TotalSeconds + " с.");
                }
                catch
                {
                    pipe.Dispose();
                    throw;
                }
            }

            _pipe = pipe;
            var currentCts = new CancellationTokenSource();
            _lifetimeCts = currentCts;
            var currentPipe = pipe;
            Task currentLoop = Task.Run(() => ReadLoopAsync(currentPipe, currentCts.Token, connectionId));
            _readLoopTask = currentLoop;

            // Dispose replaced CancellationTokenSource only after its read loop has stopped using it.
            if (previousCts != null)
            {
                _ = Task.Run(async () =>
                {
                    if (previousLoop != null)
                    {
                        try
                        {
                            await previousLoop.ConfigureAwait(false);
                        }
                        catch
                        {
                            // Read loop failures are reported via Disconnected.
                        }
                    }

                    previousCts.Dispose();
                });
            }
        }

        public Task<PingResponsePayload> PingAsync(string message, CancellationToken cancellationToken)
        {
            var payload = new PingRequestPayload
            {
                Message = message,
                ClientTimestampUtc = DateTime.UtcNow.ToString("O")
            };

            return SendRequestAsync<PingResponsePayload>(
                IpcMessageTypes.PingRequest,
                Guid.NewGuid().ToString("N"),
                payload,
                IpcMessageTypes.PingResponse,
                TimeSpan.FromSeconds(10),
                null,
                cancellationToken);
        }

        public async Task StartOperationAsync(
            int totalSteps,
            int stepDelayMilliseconds,
            string requestId,
            CancellationToken cancellationToken)
        {
            await SendRequestAsync<OperationStartedPayload>(
                IpcMessageTypes.StartOperationRequest,
                requestId,
                new StartOperationRequestPayload
                {
                    TotalSteps = totalSteps,
                    StepDelayMilliseconds = stepDelayMilliseconds
                },
                IpcMessageTypes.OperationStarted,
                TimeSpan.FromSeconds(10),
                null,
                cancellationToken).ConfigureAwait(false);
        }

        public Task<ConversationHistoryPayload> CreateConversationAsync(string conversationId, string modelId, CancellationToken cancellationToken)
        {
            return SendRequestAsync<ConversationHistoryPayload>(
                IpcMessageTypes.CreateConversation,
                Guid.NewGuid().ToString("N"),
                new CreateConversationRequestPayload { ConversationId = conversationId, ModelId = modelId },
                IpcMessageTypes.ConversationCreated,
                TimeSpan.FromSeconds(15),
                conversationId,
                cancellationToken);
        }

        public Task<ListConversationsResponsePayload> ListConversationsAsync(CancellationToken cancellationToken)
        {
            return SendRequestAsync<ListConversationsResponsePayload>(
                IpcMessageTypes.ListConversations,
                Guid.NewGuid().ToString("N"),
                new ListConversationsRequestPayload { Limit = 200 },
                IpcMessageTypes.ConversationListResponse,
                TimeSpan.FromSeconds(15),
                null,
                cancellationToken);
        }

        public Task<ConversationHistoryPayload> GetConversationAsync(string conversationId, int? limit, CancellationToken cancellationToken)
        {
            return SendRequestAsync<ConversationHistoryPayload>(
                IpcMessageTypes.GetConversation,
                Guid.NewGuid().ToString("N"),
                new GetConversationRequestPayload { ConversationId = conversationId, Limit = limit },
                IpcMessageTypes.ConversationDetails,
                TimeSpan.FromSeconds(15),
                conversationId,
                cancellationToken);
        }

        public Task<RenameConversationResponsePayload> RenameConversationAsync(string conversationId, string title, CancellationToken cancellationToken)
        {
            return SendRequestAsync<RenameConversationResponsePayload>(
                IpcMessageTypes.RenameConversation,
                Guid.NewGuid().ToString("N"),
                new RenameConversationRequestPayload { ConversationId = conversationId, Title = title },
                IpcMessageTypes.ConversationRenamed,
                TimeSpan.FromSeconds(15),
                conversationId,
                cancellationToken);
        }

        public Task<DeleteConversationResponsePayload> DeleteConversationAsync(string conversationId, CancellationToken cancellationToken)
        {
            return SendRequestAsync<DeleteConversationResponsePayload>(
                IpcMessageTypes.DeleteConversation,
                Guid.NewGuid().ToString("N"),
                new DeleteConversationRequestPayload { ConversationId = conversationId },
                IpcMessageTypes.ConversationDeleted,
                TimeSpan.FromSeconds(15),
                conversationId,
                cancellationToken);
        }

        public async Task SendChatCompletionAsync(
            ChatCompletionRequestPayload payload,
            string requestId,
            string conversationId,
            CancellationToken cancellationToken)
        {
            IpcEnvelope envelope = IpcMessageCodec.Create(
                IpcMessageTypes.ChatCompletionRequest,
                requestId,
                payload,
                conversationId);

            await SendEnvelopeAsync(envelope, cancellationToken).ConfigureAwait(false);
        }

        public Task<ApiKeyStatusResponsePayload> SetApiKeyAsync(string apiKey, CancellationToken cancellationToken)
        {
            return SendRequestAsync<ApiKeyStatusResponsePayload>(
                IpcMessageTypes.SetApiKeyRequest,
                Guid.NewGuid().ToString("N"),
                new SetApiKeyRequestPayload { ApiKey = apiKey },
                IpcMessageTypes.ApiKeyStatusResponse,
                TimeSpan.FromSeconds(10),
                null,
                cancellationToken);
        }

        public Task<ApiKeyStatusResponsePayload> GetApiKeyStatusAsync(CancellationToken cancellationToken)
        {
            return SendRequestAsync<ApiKeyStatusResponsePayload>(
                IpcMessageTypes.GetApiKeyStatusRequest,
                Guid.NewGuid().ToString("N"),
                new EmptyPayload(),
                IpcMessageTypes.ApiKeyStatusResponse,
                TimeSpan.FromSeconds(10),
                null,
                cancellationToken);
        }

        public Task<ApiKeyStatusResponsePayload> DeleteApiKeyAsync(CancellationToken cancellationToken)
        {
            return SendRequestAsync<ApiKeyStatusResponsePayload>(
                IpcMessageTypes.DeleteApiKeyRequest,
                Guid.NewGuid().ToString("N"),
                new EmptyPayload(),
                IpcMessageTypes.ApiKeyStatusResponse,
                TimeSpan.FromSeconds(10),
                null,
                cancellationToken);
        }

        public Task<ProviderStatusPayload> ValidateProviderAsync(string model, CancellationToken cancellationToken)
        {
            return SendRequestAsync<ProviderStatusPayload>(
                IpcMessageTypes.ValidateProviderRequest,
                Guid.NewGuid().ToString("N"),
                new ValidateProviderRequestPayload { Model = model },
                IpcMessageTypes.ProviderStatus,
                TimeSpan.FromSeconds(45),
                null,
                cancellationToken);
        }

        public async Task CancelOperationAsync(string targetRequestId, CancellationToken cancellationToken)
        {
            IpcEnvelope cancelEnvelope = IpcMessageCodec.Create(
                IpcMessageTypes.CancelRequest,
                targetRequestId,
                new CancelRequestPayload
                {
                    TargetRequestId = targetRequestId,
                    Reason = "Cancelled by user via WPF UI"
                });

            await SendEnvelopeAsync(cancelEnvelope, cancellationToken).ConfigureAwait(false);
        }

        public Task<HostShutdownResponsePayload> ShutdownHostAsync(CancellationToken cancellationToken)
        {
            return SendRequestAsync<HostShutdownResponsePayload>(
                IpcMessageTypes.HostShutdownRequest,
                Guid.NewGuid().ToString("N"),
                new HostShutdownRequestPayload { Reason = "User requested shutdown" },
                IpcMessageTypes.HostShutdownResponse,
                TimeSpan.FromSeconds(5),
                null,
                cancellationToken);
        }

        public Task<PairingCandidatesResponsePayload> GetPairingCandidatesAsync(string requestId, CancellationToken cancellationToken)
        {
            return SendRequestAsync<PairingCandidatesResponsePayload>(
                IpcMessageTypes.PairingCandidatesRequest,
                requestId,
                new EmptyPayload(),
                IpcMessageTypes.PairingCandidatesResponse,
                TimeSpan.FromSeconds(15),
                null,
                cancellationToken);
        }

        public Task SendPairingDecisionAsync(PairingDecisionRequestPayload payload, string requestId, CancellationToken cancellationToken)
        {
            return SendEnvelopeAsync(IpcMessageCodec.Create(
                IpcMessageTypes.PairingDecisionRequest,
                requestId,
                payload), cancellationToken);
        }

        public Task CancelPairingAsync(string targetRequestId, CancellationToken cancellationToken)
        {
            return CancelOperationAsync(targetRequestId, cancellationToken);
        }

        public async Task SendEnvelopeAsync(IpcEnvelope envelope, CancellationToken cancellationToken)
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("IPC не подключён к Host.");
            }

            byte[] frame = IpcMessageCodec.Encode(envelope);
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await IpcFraming.WriteFrameAsync(_pipe, frame, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public void Disconnect()
        {
            try
            {
                _lifetimeCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            try
            {
                if (_pipe != null)
                {
                    _pipe.Close();
                    _pipe.Dispose();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // Pipe already closed/broken.
            }
        }

        private async Task<TPayload> SendRequestAsync<TPayload>(
            string messageType,
            string requestId,
            object payload,
            string expectedResponseType,
            TimeSpan timeout,
            string conversationId,
            CancellationToken cancellationToken)
            where TPayload : class
        {
            // Encode explicit DTO via the typed Create overload so contract validation is enforced.
            IpcEnvelope envelope = CreateTypedEnvelope(messageType, requestId, payload, conversationId);
            envelope.RequestId = requestId;

            var pending = new PendingCall(expectedResponseType);
            if (!_pending.TryAdd(requestId, pending))
            {
                throw new InvalidOperationException("RequestId уже используется: " + requestId);
            }

            try
            {
                await SendEnvelopeAsync(envelope, cancellationToken).ConfigureAwait(false);

                Task completed = await Task.WhenAny(
                    pending.Completion.Task,
                    Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);

                if (!ReferenceEquals(completed, pending.Completion.Task))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    throw new TimeoutException("Таймаут ожидания " + expectedResponseType + " для RequestId " + requestId);
                }

                IpcEnvelope response = await pending.Completion.Task.ConfigureAwait(false);
                if (response.MessageType == IpcMessageTypes.OperationFailed)
                {
                    var failure = IpcMessageCodec.GetPayload<OperationFailedPayload>(response);
                    throw new IpcProtocolException(failure.ErrorCode, failure.Message);
                }

                return IpcMessageCodec.GetPayload<TPayload>(response);
            }
            finally
            {
                PendingCall removed;
                _pending.TryRemove(requestId, out removed);
            }
        }

        private static IpcEnvelope CreateTypedEnvelope(
            string messageType,
            string requestId,
            object payload,
            string conversationId)
        {
            switch (messageType)
            {
                case IpcMessageTypes.PingRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (PingRequestPayload)payload, conversationId);
                case IpcMessageTypes.StartOperationRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (StartOperationRequestPayload)payload, conversationId);
                case IpcMessageTypes.HostShutdownRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (HostShutdownRequestPayload)payload, conversationId);
                case IpcMessageTypes.SetApiKeyRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (SetApiKeyRequestPayload)payload, conversationId);
                case IpcMessageTypes.GetApiKeyStatusRequest:
                case IpcMessageTypes.DeleteApiKeyRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (EmptyPayload)payload, conversationId);
                case IpcMessageTypes.ValidateProviderRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (ValidateProviderRequestPayload)payload, conversationId);
                case IpcMessageTypes.CreateConversation:
                    return IpcMessageCodec.Create(messageType, requestId, (CreateConversationRequestPayload)payload, conversationId);
                case IpcMessageTypes.ListConversations:
                    return IpcMessageCodec.Create(messageType, requestId, (ListConversationsRequestPayload)payload, conversationId);
                case IpcMessageTypes.GetConversation:
                    return IpcMessageCodec.Create(messageType, requestId, (GetConversationRequestPayload)payload, conversationId);
                case IpcMessageTypes.RenameConversation:
                    return IpcMessageCodec.Create(messageType, requestId, (RenameConversationRequestPayload)payload, conversationId);
                case IpcMessageTypes.DeleteConversation:
                    return IpcMessageCodec.Create(messageType, requestId, (DeleteConversationRequestPayload)payload, conversationId);
                case IpcMessageTypes.PairingCandidatesRequest:
                    return IpcMessageCodec.Create(messageType, requestId, (EmptyPayload)payload, conversationId);
                default:
                    throw new ArgumentException("Unsupported client request message type: " + messageType);
            }
        }

        private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken, int connectionId)
        {
            string closeReason = "Соединение закрыто.";
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    byte[] frame = await IpcFraming.ReadFrameAsync(pipe, cancellationToken).ConfigureAwait(false);
                    if (frame == null)
                    {
                        closeReason = "Host закрыл Named Pipe (EOF).";
                        break;
                    }

                    IpcEnvelope envelope;
                    try
                    {
                        envelope = IpcMessageCodec.DecodeEnvelope(frame);
                    }
                    catch (IpcProtocolException ex)
                    {
                        closeReason = "Некорректный пакет от Host: " + ex.Message;
                        break;
                    }

                    if (envelope.ProtocolVersion != IpcDefaults.ProtocolVersion)
                    {
                        closeReason = "Неподдерживаемая версия протокола от Host: " + envelope.ProtocolVersion;
                        break;
                    }

                    PendingCall pending;
                    if (envelope.RequestId != null &&
                        _pending.TryGetValue(envelope.RequestId, out pending) &&
                        (envelope.MessageType == pending.ExpectedResponseType ||
                         envelope.MessageType == IpcMessageTypes.OperationFailed))
                    {
                        pending.Completion.TrySetResult(envelope);
                    }

                    try
                    {
                        MessageReceived?.Invoke(envelope);
                    }
                    catch
                    {
                        // UI subscriber exceptions must not kill the IPC read loop.
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    closeReason = "Соединение отключено клиентом.";
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                closeReason = "Соединение отключено клиентом.";
            }
            catch (Exception ex)
            {
                closeReason = ex.Message;
            }

            SignalClosed(closeReason, connectionId);
        }

        private void SignalClosed(string reason, int connectionId)
        {
            if (connectionId != Interlocked.CompareExchange(ref _connectionId, 0, 0))
            {
                return;
            }

            foreach (string key in _pending.Keys)
            {
                PendingCall removed;
                if (_pending.TryRemove(key, out removed))
                {
                    removed.Completion.TrySetException(new IOException(reason));
                }
            }

            try
            {
                Disconnected?.Invoke(reason);
            }
            catch
            {
                // Never propagate subscriber exceptions into transport teardown.
            }
        }

        public void Dispose()
        {
            Disconnect();
            _lifetimeCts?.Dispose();
            _pipe?.Dispose();
        }

        private sealed class PendingCall
        {
            public PendingCall(string expectedResponseType)
            {
                ExpectedResponseType = expectedResponseType;
            }

            public string ExpectedResponseType { get; }

            public TaskCompletionSource<IpcEnvelope> Completion { get; } =
                new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
