using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.AI;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Core.AI;

namespace SolidPilot.ApplicationHost.Chat
{
    /// <summary>
    /// Host-side application orchestration for chat completions, provider connectivity and API-key management.
    /// Bridges IPC DTOs to ILLMProvider without exposing provider HTTP/SSE details to IPC or UI.
    /// </summary>
    public sealed class ChatCommandProcessor
    {
        private readonly KimiProvider _kimiProvider;
        private readonly KimiProviderOptions _options;

        public ChatCommandProcessor(KimiProvider kimiProvider, KimiProviderOptions options)
        {
            _kimiProvider = kimiProvider ?? throw new ArgumentNullException(nameof(kimiProvider));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        // NEVER log 'envelope.Payload' of SetApiKeyRequest: it contains the secret.
        public async Task HandleSetApiKeyAsync(IpcEnvelope envelope, Func<IpcEnvelope, Task> sendAsync)
        {
            ApiKeyStatusResponsePayload responsePayload;
            try
            {
                var request = IpcMessageCodec.GetPayload<SetApiKeyRequestPayload>(envelope);
                WindowsCredentialStore.SaveApiKey(request.ApiKey);
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = true,
                    Status = ApiKeyStatuses.Saved,
                    Message = "Ключ сохранён в Windows Credential Manager. Авторизация не выполнялась — нажмите «Проверить API» для проверки.",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
                DiagnosticLogger.Write("api_key_saved", "Saved", null, "Credential Manager write succeeded");
            }
            catch (ArgumentException ex)
            {
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = SafeHasKey(),
                    Status = ApiKeyStatuses.SaveError,
                    Message = "Ошибка сохранения: " + ex.Message,
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
            }
            catch (Exception ex)
            {
                string codeInfo = ex is Win32Exception win ? "Win32=" + win.NativeErrorCode : ex.GetType().Name;
                DiagnosticLogger.Write("api_key_save_failed", "SaveError", null, codeInfo);
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = SafeHasKey(),
                    Status = ApiKeyStatuses.SaveError,
                    Message = "Ошибка сохранения ключа в Windows Credential Manager (" + codeInfo + ").",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
            }

            await sendAsync(IpcMessageCodec.Create(
                IpcMessageTypes.ApiKeyStatusResponse, envelope.RequestId, responsePayload, envelope.ConversationId)).ConfigureAwait(false);
        }

        public async Task HandleGetApiKeyStatusAsync(IpcEnvelope envelope, Func<IpcEnvelope, Task> sendAsync)
        {
            ApiKeyStatusResponsePayload responsePayload;
            try
            {
                IpcMessageCodec.GetPayload<EmptyPayload>(envelope);
                bool hasKey = WindowsCredentialStore.HasApiKey();
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = hasKey,
                    Status = hasKey ? ApiKeyStatuses.Configured : ApiKeyStatuses.NotConfigured,
                    Message = hasKey
                        ? "Ключ настроен в Windows Credential Manager (значение не отображается)."
                        : "API-ключ не настроен. Введите ключ KIMI API Open Platform и нажмите «Сохранить ключ».",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
            }
            catch (Exception ex)
            {
                string codeInfo = ex is Win32Exception win ? "Win32=" + win.NativeErrorCode : ex.GetType().Name;
                DiagnosticLogger.Write("api_key_status_failed", "Unavailable", null, codeInfo);
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = false,
                    Status = ApiKeyStatuses.Unavailable,
                    Message = "Ключ недоступен: ошибка чтения Windows Credential Manager (" + codeInfo + ").",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
            }

            await sendAsync(IpcMessageCodec.Create(
                IpcMessageTypes.ApiKeyStatusResponse, envelope.RequestId, responsePayload, envelope.ConversationId)).ConfigureAwait(false);
        }

        public async Task HandleDeleteApiKeyAsync(IpcEnvelope envelope, Func<IpcEnvelope, Task> sendAsync)
        {
            ApiKeyStatusResponsePayload responsePayload;
            try
            {
                IpcMessageCodec.GetPayload<EmptyPayload>(envelope);
                bool removed = WindowsCredentialStore.DeleteApiKey();
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = false,
                    Status = ApiKeyStatuses.Deleted,
                    Message = removed ? "Ключ удалён из Windows Credential Manager." : "Ключ не был настроен — удаление выполнено (пустое состояние).",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
                DiagnosticLogger.Write("api_key_deleted", "Deleted", null, removed ? "deleted" : "already-absent");
            }
            catch (Exception ex)
            {
                string codeInfo = ex is Win32Exception win ? "Win32=" + win.NativeErrorCode : ex.GetType().Name;
                DiagnosticLogger.Write("api_key_delete_failed", "DeleteError", null, codeInfo);
                responsePayload = new ApiKeyStatusResponsePayload
                {
                    HasKey = SafeHasKey(),
                    Status = ApiKeyStatuses.DeleteError,
                    Message = "Ошибка удаления ключа из Windows Credential Manager (" + codeInfo + ").",
                    BaseUrl = _options.BaseUrl,
                    DefaultModel = _options.DefaultModelId
                };
            }

            await sendAsync(IpcMessageCodec.Create(
                IpcMessageTypes.ApiKeyStatusResponse, envelope.RequestId, responsePayload, envelope.ConversationId)).ConfigureAwait(false);
        }

        public async Task RunValidateProviderAsync(IpcEnvelope envelope, CancellationToken sessionToken, Func<IpcEnvelope, Task> sendAsync)
        {
            string requestedModel = null;
            ProviderStatusPayload status;
            try
            {
                var request = IpcMessageCodec.GetPayload<ValidateProviderRequestPayload>(envelope);
                requestedModel = string.IsNullOrWhiteSpace(request.Model) ? _options.DefaultModelId : SanitizeModelId(request.Model);

                LlmConnectionStatus connection = await _kimiProvider.ValidateConnectionAsync(sessionToken).ConfigureAwait(false);
                var ids = new List<string>();
                foreach (LlmModelInfo m in connection.Models)
                {
                    if (!string.IsNullOrWhiteSpace(m.Id)) ids.Add(m.Id);
                }

                bool requestedAvailable = ContainsOrdinal(ids, requestedModel);
                string message = connection.Message;
                if (!requestedAvailable && !string.IsNullOrEmpty(requestedModel))
                {
                    message += " Модель '" + requestedModel + "' не найдена в списке доступных моделей вашего аккаунта.";
                }

                status = new ProviderStatusPayload
                {
                    Success = true,
                    Category = "Connected",
                    Message = message,
                    BaseUrl = _options.BaseUrl,
                    Model = requestedModel,
                    RequestedModelAvailable = requestedAvailable,
                    AvailableModels = ids
                };
                DiagnosticLogger.Write("provider_validated", "Connected", 200, "models=" + ids.Count);
            }
            catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
            {
                return;
            }
            catch (LlmProviderException lex)
            {
                DiagnosticLogger.Write("provider_validate_failed", lex.Category.ToString(), lex.HttpStatusCode, lex.ProviderErrorType ?? lex.Category.ToString());
                status = new ProviderStatusPayload
                {
                    Success = false,
                    Category = lex.Category.ToString(),
                    Message = lex.Message,
                    BaseUrl = _options.BaseUrl,
                    Model = string.IsNullOrEmpty(requestedModel) ? _options.DefaultModelId : requestedModel,
                    RequestedModelAvailable = false,
                    AvailableModels = new List<string>()
                };
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Write("provider_validate_unexpected", ex.GetType().Name, null, null);
                status = new ProviderStatusPayload
                {
                    Success = false,
                    Category = LlmErrorCategory.HttpError.ToString(),
                    Message = "Ошибка проверки подключения к провайдеру (" + ex.GetType().Name + ").",
                    BaseUrl = _options.BaseUrl,
                    Model = string.IsNullOrEmpty(requestedModel) ? _options.DefaultModelId : requestedModel,
                    RequestedModelAvailable = false,
                    AvailableModels = new List<string>()
                };
            }

            try
            {
                await sendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.ProviderStatus, envelope.RequestId, status, envelope.ConversationId)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Client disconnected during validation — session teardown cleans up.
            }
        }

        public async Task RunChatAsync(
            IpcEnvelope envelope,
            CancellationToken sessionToken,
            Func<IpcEnvelope, Task> sendAsync,
            Func<string, CancellationTokenSource, bool> tryRegisterOperation,
            Action<string, CancellationTokenSource> unregisterOperation)
        {
            string requestId = envelope.RequestId;
            string model = _options.DefaultModelId;

            // Parse & validate synchronously (first await happens inside, but we return a tracked task and
            // handle validation errors here as ChatCompletionFailed so UI always gets a chat terminal).
            LlmCompletionRequest llmRequest;
            bool streamMode;
            try
            {
                ChatCompletionRequestPayload payload = IpcMessageCodec.GetPayload<ChatCompletionRequestPayload>(envelope);
                streamMode = payload.Stream;
                model = string.IsNullOrWhiteSpace(payload.Model) ? _options.DefaultModelId : SanitizeModelId(payload.Model);
                llmRequest = BuildContextRequest(payload, model);
            }
            catch (Exception ex) when (ex is IpcProtocolException || ex is LlmProviderException || ex is ArgumentException)
            {
                string message = ex.Message;
                string category = ex is LlmProviderException lex ? lex.Category.ToString() : LlmErrorCategory.InvalidRequest.ToString();
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload { Category = category, Message = message, PartialContent = null },
                    envelope.ConversationId)).ConfigureAwait(false);
                return;
            }

            var operationCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
            if (!tryRegisterOperation(requestId, operationCts))
            {
                operationCts.Dispose();
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload
                    {
                        Category = "DuplicateRequestId",
                        Message = "Запрос с таким RequestId уже выполняется.",
                        PartialContent = null
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
                return;
            }

            var fullContent = new StringBuilder();
            int sequence = 0;
            string modelUsed = model;

            try
            {
                if (streamMode)
                {
                    string finishReason = null;
                    LlmUsage usage = null;
                    string reasoningContent = null;
                    bool completedEventSeen = false;

                    IAsyncEnumerator<LlmStreamEvent> enumerator =
                        _kimiProvider.StreamMessageAsync(llmRequest, operationCts.Token).GetAsyncEnumerator(operationCts.Token);
                    try
                    {
                        while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            LlmStreamEvent ev = enumerator.Current;
                            if (ev == null) continue;

                            if (ev.Type == LlmStreamEventType.ContentDelta)
                            {
                                fullContent.Append(ev.ContentDelta);
                                sequence++;
                                await sendAsync(IpcMessageCodec.Create(
                                    IpcMessageTypes.ChatStreamChunk,
                                    requestId,
                                    new ChatStreamChunkPayload
                                    {
                                        Sequence = sequence,
                                        ContentDelta = ev.ContentDelta,
                                        Model = ev.Model ?? modelUsed
                                    },
                                    envelope.ConversationId)).ConfigureAwait(false);
                            }
                            else if (ev.Type == LlmStreamEventType.Completed)
                            {
                                completedEventSeen = true;
                                finishReason = ev.FinishReason;
                                usage = ev.Usage;
                                reasoningContent = ev.ReasoningContent;
                                if (!string.IsNullOrEmpty(ev.Model)) modelUsed = ev.Model;
                                break;
                            }
                        }
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }

                    if (!completedEventSeen)
                    {
                        throw new LlmProviderException(
                            LlmErrorCategory.StreamInterrupted,
                            "Поток завершился без подтверждения завершения генерации.");
                    }

                    await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                        IpcMessageTypes.ChatCompletionCompleted,
                        requestId,
                        new ChatCompletionCompletedPayload
                        {
                            Outcome = ChatOutcomes.Completed,
                            FullContent = fullContent.ToString(),
                            FinishReason = finishReason,
                            Model = modelUsed,
                            ReasoningContent = reasoningContent,
                            PromptTokens = usage?.PromptTokens,
                            CompletionTokens = usage?.CompletionTokens,
                            TotalTokens = usage?.TotalTokens
                        },
                        envelope.ConversationId)).ConfigureAwait(false);
                }
                else
                {
                    LlmCompletionResponse response = await _kimiProvider.SendMessageAsync(llmRequest, operationCts.Token).ConfigureAwait(false);
                    fullContent.Append(response.Content);
                    modelUsed = string.IsNullOrEmpty(response.Model) ? model : response.Model;

                    await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                        IpcMessageTypes.ChatCompletionCompleted,
                        requestId,
                        new ChatCompletionCompletedPayload
                        {
                            Outcome = ChatOutcomes.Completed,
                            FullContent = response.Content,
                            FinishReason = response.FinishReason,
                            Model = modelUsed,
                            ReasoningContent = response.ReasoningContent,
                            PromptTokens = response.Usage?.PromptTokens,
                            CompletionTokens = response.Usage?.CompletionTokens,
                            TotalTokens = response.Usage?.TotalTokens
                        },
                        envelope.ConversationId)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (operationCts.IsCancellationRequested)
            {
                // Cancellation from CancelRequest, session disconnect or Host shutdown.
                DiagnosticLogger.Write("chat_cancelled", "Cancelled", null, "chunks=" + sequence);
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionCompleted,
                    requestId,
                    new ChatCompletionCompletedPayload
                    {
                        Outcome = ChatOutcomes.Cancelled,
                        FullContent = fullContent.ToString(),
                        FinishReason = "cancelled",
                        Model = modelUsed
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
            }
            catch (LlmProviderException lex)
            {
                DiagnosticLogger.Write("chat_failed", lex.Category.ToString(), lex.HttpStatusCode, lex.ProviderErrorType ?? "no-type");
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload
                    {
                        Category = lex.Category.ToString(),
                        Message = lex.Message,
                        HttpStatusCode = lex.HttpStatusCode,
                        ProviderErrorType = lex.ProviderErrorType,
                        PartialContent = fullContent.Length > 0 ? fullContent.ToString() : null,
                        RetryAfterSeconds = lex.RetryAfterSeconds
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is ObjectDisposedException)
            {
                // IPC pipe to UI broken: cancel provider HTTP request immediately via linked CTS.
                try { operationCts.Cancel(); } catch { }
                DiagnosticLogger.Write("chat_ipc_send_broken", "StreamInterrupted", null, ex.GetType().Name);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Write("chat_unexpected", ex.GetType().Name, null, null);
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload
                    {
                        Category = LlmErrorCategory.HttpError.ToString(),
                        Message = "Непредвиденная ошибка обработки запроса к провайдеру (" + ex.GetType().Name + ").",
                        PartialContent = fullContent.Length > 0 ? fullContent.ToString() : null
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
            }
            finally
            {
                unregisterOperation(requestId, operationCts);
                operationCts.Dispose();
            }
        }

        private LlmCompletionRequest BuildContextRequest(ChatCompletionRequestPayload payload, string model)
        {
            if (payload.Messages == null || payload.Messages.Count == 0)
            {
                throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Диалог не содержит сообщений для отправки.");
            }

            // Bounded context-window policy: keep one system instruction and last MaxContextMessages user/assistant turns.
            var nonSystemTurns = new List<LlmMessage>();
            string systemFromHistory = null;

            foreach (ChatMessageDto m in payload.Messages)
            {
                if (m == null || string.IsNullOrWhiteSpace(m.Content))
                {
                    continue;
                }

                string role = (m.Role ?? string.Empty).Trim().ToLowerInvariant();
                if (role == LlmRoles.User || role == LlmRoles.Assistant)
                {
                    nonSystemTurns.Add(new LlmMessage
                    {
                        Role = role,
                        Content = m.Content,
                        ReasoningContent = role == LlmRoles.Assistant ? m.ReasoningContent : null
                    });
                }
                else if (role == LlmRoles.System)
                {
                    if (systemFromHistory == null) systemFromHistory = m.Content;
                }
                else
                {
                    throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Недопустимая роль сообщения: допустимы system, user, assistant.");
                }
            }

            var result = new List<LlmMessage>();
            if (!string.IsNullOrWhiteSpace(payload.SystemPrompt))
            {
                result.Add(new LlmMessage { Role = LlmRoles.System, Content = payload.SystemPrompt });
            }
            else if (!string.IsNullOrWhiteSpace(systemFromHistory))
            {
                result.Add(new LlmMessage { Role = LlmRoles.System, Content = systemFromHistory });
            }

            int maxTurns = Math.Max(1, _options.MaxContextMessages);
            int skipCount = Math.Max(0, nonSystemTurns.Count - maxTurns);
            for (int i = skipCount; i < nonSystemTurns.Count; i++)
            {
                result.Add(nonSystemTurns[i]);
            }

            if (result.Count == 0 || (result.Count == 1 && result[0].Role == LlmRoles.System))
            {
                throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Нет пользовательских сообщений для отправки модели.");
            }

            int maxOut = payload.MaxCompletionTokens.HasValue && payload.MaxCompletionTokens.Value > 0
                ? payload.MaxCompletionTokens.Value
                : _options.MaxCompletionTokens;

            return new LlmCompletionRequest
            {
                Model = model,
                Messages = result,
                MaxCompletionTokens = maxOut,
                ReasoningEffort = string.IsNullOrWhiteSpace(payload.ReasoningEffort) ? _options.ReasoningEffort : payload.ReasoningEffort
            };
        }

        private static async Task SafeSendAsync(Func<IpcEnvelope, Task> sendAsync, IpcEnvelope envelope)
        {
            try
            {
                await sendAsync(envelope).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Never throw from terminal notification delivery (client pipe may be closed).
            }
        }

        private static bool SafeHasKey()
        {
            try
            {
                return WindowsCredentialStore.HasApiKey();
            }
            catch
            {
                return false;
            }
        }

        private static bool ContainsOrdinal(List<string> list, string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (string s in list)
            {
                if (string.Equals(s, value, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        private static string SanitizeModelId(string model)
        {
            string m = (model ?? string.Empty).Trim();
            if (m.Length > 100) m = m.Substring(0, 100);
            return m;
        }
    }
}
