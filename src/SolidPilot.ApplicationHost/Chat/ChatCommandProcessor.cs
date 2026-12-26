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
using SolidPilot.ApplicationHost.Persistence;
using SolidPilot.ApplicationHost.Context;
using SolidPilot.Core.Context;
using Microsoft.Data.Sqlite;
using SolidPilot.Contracts.Ipc;
using SolidPilot.Core.AI;
using SolidPilot.Core.Conversations;

namespace SolidPilot.ApplicationHost.Chat
{
    /// <summary>
    /// Host-side application orchestration for chat completions, provider connectivity and API-key management.
    /// Bridges IPC DTOs to ILLMProvider without exposing provider HTTP/SSE details to IPC or UI.
    /// </summary>
    public sealed class ChatCommandProcessor
    {
        private const int CheckpointIntervalMs = 500;
        private const int CheckpointNewCharsThreshold = 4096; // ~4 KB of newly accumulated text

        private static readonly LocalConservativeTokenEstimator LocalEstimator = new LocalConservativeTokenEstimator();
        private readonly ContextBudgetManager _budgetManager = new ContextBudgetManager();

        private readonly KimiProvider _kimiProvider;
        private readonly KimiProviderOptions _options;
        private readonly ConversationPersistenceService _persistence;
        private readonly ModelContextLimitResolver _modelLimits;
        private readonly ITokenEstimator _remoteTokenEstimator;

        public ChatCommandProcessor(
            KimiProvider kimiProvider,
            KimiProviderOptions options,
            ConversationPersistenceService persistence = null,
            ModelContextLimitResolver modelLimits = null,
            ITokenEstimator remoteTokenEstimator = null)
        {
            _kimiProvider = kimiProvider ?? throw new ArgumentNullException(nameof(kimiProvider));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _persistence = persistence;
            _modelLimits = modelLimits ?? new ModelContextLimitResolver(options);
            _remoteTokenEstimator = remoteTokenEstimator;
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
                _modelLimits.UpdateFromApiModels(connection.Models);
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
            Action<string, CancellationTokenSource> unregisterOperation,
            Func<string, bool> tryConsumeUserCancellation = null)
        {
            string requestId = envelope.RequestId;
            string model = _options.DefaultModelId;

            ChatCompletionRequestPayload payload;
            try
            {
                payload = IpcMessageCodec.GetPayload<ChatCompletionRequestPayload>(envelope);
                model = string.IsNullOrWhiteSpace(payload.Model) ? _options.DefaultModelId : SanitizeModelId(payload.Model);
            }
            catch (Exception ex) when (ex is IpcProtocolException || ex is ArgumentException)
            {
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload { Category = LlmErrorCategory.InvalidRequest.ToString(), Message = ex.Message },
                    envelope.ConversationId)).ConfigureAwait(false);
                return;
            }

            bool persisted = payload.PersistToHistory;
            bool streamMode = payload.Stream;

            if (persisted && _persistence == null)
            {
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload
                    {
                        Category = "StorageUnavailable",
                        Message = "Локальное хранилище истории SQLite недоступно в Application Host. Проверьте состояние файла истории и перезапустите Host."
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
                return;
            }

            // Register operation before writing DB turn so in-memory duplicate RequestId never creates orphan rows.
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
                        Message = "Запрос с таким RequestId уже выполняется."
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
                return;
            }

            LlmCompletionRequest llmRequest = null;
            string assistantMessageId = null;
            bool phaseCompleted = false;

            var fullContent = new StringBuilder();
            var reasoningBuilder = new StringBuilder();
            int sequence = 0;
            string modelUsed = model;

            // Single cancellation finalization path shared by budget-phase cancellation and generation-phase cancellation.
            // Resource cleanup (operation registration and CTS disposal) stays in the finally of the active phase block.
            async Task FinalizeCancellationAsync()
            {
                bool explicitUserCancel = tryConsumeUserCancellation != null
                    ? tryConsumeUserCancellation(requestId)
                    : true;

                DiagnosticLogger.Write("chat_cancelled", explicitUserCancel ? "Cancelled" : "Interrupted", null, "chunks=" + sequence);

                if (persisted)
                {
                    if (explicitUserCancel)
                    {
                        bool saved = await SafePersistDbAsync(
                            "cancel",
                            token => _persistence.CancelAssistantAsync(
                                assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), modelUsed, token),
                            3000).ConfigureAwait(false);
                        if (!saved)
                        {
                            await SendPersistenceWarningAsync(sendAsync, envelope,
                                "Отмена выполнена, но сохранить частичный ответ в SQLite не удалось.", "CancelSaveError").ConfigureAwait(false);
                        }

                        await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                            IpcMessageTypes.ChatCompletionCompleted,
                            requestId,
                            new ChatCompletionCompletedPayload
                            {
                                Outcome = ChatOutcomes.Cancelled,
                                FullContent = fullContent.ToString(),
                                FinishReason = "cancelled",
                                Model = modelUsed,
                                ReasoningContent = reasoningBuilder.Length > 0 ? reasoningBuilder.ToString() : null
                            },
                            envelope.ConversationId)).ConfigureAwait(false);
                    }
                    else
                    {
                        // Session disconnected or Host shutdown — finalize DB as Interrupted so next open sees partial text.
                        await SafePersistDbAsync(
                            "interrupt_on_session_end",
                            token => _persistence.InterruptAssistantAsync(
                                assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), modelUsed,
                                "Генерация остановлена (разрыв соединения или завершение Application Host)", token),
                            2500).ConfigureAwait(false);
                    }
                }
                else
                {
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
            }

            try
            {
                int maxCompletion = payload.MaxCompletionTokens.HasValue && payload.MaxCompletionTokens.Value > 0
                    ? payload.MaxCompletionTokens.Value
                    : _options.MaxCompletionTokens;

                var budgetReq = new ContextBudgetRequest
                {
                    Model = model,
                    MaxCompletionTokens = maxCompletion,
                    SafetyReserveTokens = _options.TokenSafetyReserveTokens,
                    PreservePairs = true
                };

                ModelContextLimitInfo limInfo = _modelLimits.Resolve(model);
                budgetReq.IsModelKnown = limInfo.IsModelKnown;
                budgetReq.ModelContextLimitTokens = limInfo.ContextLimitTokens;
                budgetReq.LimitSource = limInfo.Source;
                budgetReq.LimitStatus = limInfo.Status;

                if (persisted)
                {
                    if (string.IsNullOrWhiteSpace(envelope.ConversationId))
                    {
                        await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                            IpcMessageTypes.ChatCompletionFailed,
                            requestId,
                            new ChatCompletionFailedPayload
                            {
                                Category = "ConversationNotFound",
                                Message = "Для сохраняемого сообщения необходим ConversationId существующего диалога в Envelope."
                            },
                            envelope.ConversationId)).ConfigureAwait(false);
                        return;
                    }

                    ConversationTurnStart turn;
                    try
                    {
                        turn = await _persistence.BeginTurnAsync(
                            envelope.ConversationId, payload.UserMessage, model, requestId, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (ConversationPersistenceException cpe)
                    {
                        await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                            IpcMessageTypes.ChatCompletionFailed,
                            requestId,
                            new ChatCompletionFailedPayload { Category = cpe.Code, Message = cpe.Message },
                            envelope.ConversationId)).ConfigureAwait(false);
                        return;
                    }
                    catch (Exception ex)
                    {
                        int? code = ex is SqliteException se ? (int?)se.SqliteErrorCode : null;
                        DiagnosticLogger.Write("begin_turn_sqlite_error", ex.GetType().Name, code, null);
                        await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                            IpcMessageTypes.ChatCompletionFailed,
                            requestId,
                            new ChatCompletionFailedPayload
                            {
                                Category = "StorageError",
                                Message = "Не удалось сохранить сообщение в локальную историю SQLite. Обращение к модели не выполнялось."
                            },
                            envelope.ConversationId)).ConfigureAwait(false);
                        return;
                    }

                    if (!turn.Success)
                    {
                        await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                            IpcMessageTypes.ChatCompletionFailed,
                            requestId,
                            new ChatCompletionFailedPayload { Category = turn.ErrorCode, Message = turn.ErrorMessage },
                            envelope.ConversationId)).ConfigureAwait(false);
                        return;
                    }

                    assistantMessageId = turn.AssistantMessageId;
                    budgetReq.NewUserMessage = payload.UserMessage != null ? payload.UserMessage.Trim() : string.Empty;
                    budgetReq.SystemPrompt = payload.SystemPrompt;

                    // Full Completed history from SQLite (excluding just-inserted current user turn), no message-count truncation.
                    List<MessageRecord> completedRows = await _persistence.GetCompletedHistoryForContextAsync(
                        envelope.ConversationId, CancellationToken.None).ConfigureAwait(false);

                    var candidates = new List<ContextHistoryItem>();
                    foreach (var r in completedRows)
                    {
                        if (r == null || r.Id == turn.UserMessageId) continue;
                        candidates.Add(new ContextHistoryItem
                        {
                            Role = r.Role,
                            Content = r.Content,
                            ReasoningContent = r.ReasoningContent,
                            Status = r.Status,
                            Sequence = r.Sequence
                        });
                    }

                    budgetReq.History = candidates;
                }
                else
                {
                    // Legacy non-persisted mode also uses token budget (MaxContextMessages fixed cap removed here as well).
                    var nonSystem = new List<MessageRecord>();
                    string legacySys = payload.SystemPrompt;
                    if (payload.Messages != null)
                    {
                        long seqCounter = 1;
                        foreach (var m in payload.Messages)
                        {
                            if (m == null || string.IsNullOrWhiteSpace(m.Content)) continue;
                            if (!LlmRoles.IsValid(m.Role))
                            {
                                throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Недопустимая роль сообщения: допустимы system, user, assistant.");
                            }

                            if (m.Role == LlmRoles.System)
                            {
                                if (string.IsNullOrWhiteSpace(legacySys)) legacySys = m.Content;
                                continue;
                            }

                            nonSystem.Add(new MessageRecord { Role = m.Role, Content = m.Content, ReasoningContent = m.ReasoningContent, Status = ConversationMessageStatuses.Completed, Sequence = seqCounter++ });
                        }
                    }

                    int lastUserIdx = -1;
                    for (int i = nonSystem.Count - 1; i >= 0; i--)
                    {
                        if (nonSystem[i].Role == LlmRoles.User) { lastUserIdx = i; break; }
                    }

                    if (lastUserIdx < 0)
                    {
                        throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Нет пользовательского сообщения для отправки модели.");
                    }

                    budgetReq.SystemPrompt = legacySys;
                    budgetReq.NewUserMessage = nonSystem[lastUserIdx].Content;
                    var legacyCandidates = new List<ContextHistoryItem>();
                    // Include history strictly before the current user turn (i < lastUserIdx): items trailing after it are
                    // never relocated ahead of NewUserMessage, and NewUserMessage itself is never duplicated in history.
                    for (int i = 0; i < lastUserIdx; i++)
                    {
                        legacyCandidates.Add(new ContextHistoryItem
                        {
                            Role = nonSystem[i].Role,
                            Content = nonSystem[i].Content,
                            ReasoningContent = nonSystem[i].ReasoningContent,
                            Status = ConversationMessageStatuses.Completed,
                            Sequence = nonSystem[i].Sequence
                        });
                    }

                    budgetReq.History = legacyCandidates;
                }

                ContextBudgetResult budget = await BuildTokenBudgetAsync(budgetReq, operationCts.Token).ConfigureAwait(false);
                operationCts.Token.ThrowIfCancellationRequested();

                // Diagnostics: full numeric summary in stdout (shown in UI tech log) + non-secret journal entry (never prompt text).
                Console.WriteLine("[ContextBudget] " + (budget.Success ? "OK " : "REJECT ") + budget.Diagnostics.ToSummaryString());
                DiagnosticLogger.Write(
                    budget.Success ? "context_budget_ok" : "context_budget_rejected",
                    budget.Success ? "Ok" : budget.ErrorCode,
                    null,
                    budget.Diagnostics.ToSummaryString());

                if (!budget.Success)
                {
                    if (persisted && assistantMessageId != null)
                    {
                        // Persisted turn rows were created before budget check; finalize AI row as Failed so no Pending rows remain.
                        string msgId = assistantMessageId;
                        string errMsg = budget.ErrorMessage;
                        string errCat = budget.ErrorCode;
                        await SafePersistDbAsync(
                            "context_budget_rejected_db",
                            token => _persistence.FailAssistantAsync(msgId, string.Empty, null, model, errCat, errMsg, token),
                            3000).ConfigureAwait(false);
                    }

                    await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                        IpcMessageTypes.ChatCompletionFailed,
                        requestId,
                        new ChatCompletionFailedPayload
                        {
                            Category = budget.ErrorCode,
                            Message = budget.ErrorMessage,
                            HttpStatusCode = null,
                            PartialContent = null
                        },
                        envelope.ConversationId)).ConfigureAwait(false);
                    return;
                }

                llmRequest = new LlmCompletionRequest
                {
                    Model = model,
                    Messages = budget.SelectedMessages,
                    MaxCompletionTokens = maxCompletion,
                    ReasoningEffort = string.IsNullOrWhiteSpace(payload.ReasoningEffort) ? _options.ReasoningEffort : payload.ReasoningEffort
                };

                phaseCompleted = true;
            }
            catch (OperationCanceledException) when (operationCts.IsCancellationRequested)
            {
                await FinalizeCancellationAsync().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is LlmProviderException || ex is ArgumentException)
            {
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload { Category = LlmErrorCategory.InvalidRequest.ToString(), Message = ex.Message },
                    envelope.ConversationId)).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                DiagnosticLogger.Write("context_build_unexpected", ex.GetType().Name, null, null);
                await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                    IpcMessageTypes.ChatCompletionFailed,
                    requestId,
                    new ChatCompletionFailedPayload
                    {
                        Category = ContextBudgetErrorCodes.ContextBuildError,
                        Message = "Ошибка формирования контекста запроса (" + ex.GetType().Name + "). Запрос к модели не отправлен."
                    },
                    envelope.ConversationId)).ConfigureAwait(false);
            }
            finally
            {
                if (!phaseCompleted)
                {
                    tryConsumeUserCancellation?.Invoke(requestId);
                    unregisterOperation(requestId, operationCts);
                    operationCts.Dispose();
                }
            }

            if (!phaseCompleted || llmRequest == null)
            {
                return;
            }

            long lastCheckpointTicks = Environment.TickCount64;
            int lastCheckpointChars = 0;
            bool checkpointWarned = false;

            try
            {
                if (streamMode)
                {
                    string finishReason = null;
                    LlmUsage usage = null;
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
                            else if (ev.Type == LlmStreamEventType.ReasoningDelta)
                            {
                                // Accumulated and persisted to DB separately — never sent as answer text to UI.
                                reasoningBuilder.Append(ev.ReasoningDelta);
                            }
                            else if (ev.Type == LlmStreamEventType.Completed)
                            {
                                completedEventSeen = true;
                                finishReason = ev.FinishReason;
                                usage = ev.Usage;
                                if (!string.IsNullOrEmpty(ev.ReasoningContent)) reasoningBuilder.Clear().Append(ev.ReasoningContent);
                                if (!string.IsNullOrEmpty(ev.Model)) modelUsed = ev.Model;
                                break;
                            }

                            // Periodic cumulative checkpoint on the producer task itself (single-producer ordering:
                            // no timer thread races with terminal finalization).
                            if (persisted && ev.Type != LlmStreamEventType.Completed)
                            {
                                int currentChars = fullContent.Length + reasoningBuilder.Length;
                                long nowTicks = Environment.TickCount64;
                                long elapsedMs = nowTicks - lastCheckpointTicks;
                                bool dueByTime = elapsedMs >= CheckpointIntervalMs && currentChars > lastCheckpointChars;
                                bool dueBySize = (currentChars - lastCheckpointChars) >= CheckpointNewCharsThreshold;
                                if ((dueByTime || dueBySize) && currentChars > 0)
                                {
                                    lastCheckpointTicks = nowTicks;
                                    lastCheckpointChars = currentChars;
                                    bool cpOk = await SafePersistDbAsync(
                                        "checkpoint",
                                        token => _persistence.SaveAssistantCheckpointAsync(
                                            assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), token),
                                        2500).ConfigureAwait(false);

                                    if (!cpOk && !checkpointWarned)
                                    {
                                        checkpointWarned = true;
                                        await SendPersistenceWarningAsync(
                                            sendAsync, envelope,
                                            "Не удалось выполнить периодическое сохранение частичного ответа в SQLite. Поток продолжается, повтор сохранения запланирован.",
                                            "CheckpointError").ConfigureAwait(false);
                                    }
                                }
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

                    string finalText = fullContent.ToString();
                    string finalReasoning = reasoningBuilder.Length > 0 ? reasoningBuilder.ToString() : null;

                    if (persisted)
                    {
                        bool saved = await SafePersistDbAsync(
                            "complete",
                            token => _persistence.CompleteAssistantAsync(
                                assistantMessageId, finalText, finalReasoning, modelUsed, finishReason,
                                usage?.PromptTokens, usage?.CompletionTokens, usage?.TotalTokens, token),
                            3000).ConfigureAwait(false);

                        if (!saved)
                        {
                            await SendPersistenceWarningAsync(
                                sendAsync, envelope,
                                "Ответ завершён, но не удалось финально сохранить его в историю SQLite. После перезапуска этот ответ может отсутствовать или отображаться как прерванный.",
                                "FinalSaveError").ConfigureAwait(false);
                        }
                    }

                    await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                        IpcMessageTypes.ChatCompletionCompleted,
                        requestId,
                        new ChatCompletionCompletedPayload
                        {
                            Outcome = ChatOutcomes.Completed,
                            FullContent = finalText,
                            FinishReason = finishReason,
                            Model = modelUsed,
                            ReasoningContent = finalReasoning,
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
                    if (!string.IsNullOrEmpty(response.ReasoningContent)) reasoningBuilder.Clear().Append(response.ReasoningContent);
                    modelUsed = string.IsNullOrEmpty(response.Model) ? model : response.Model;
                    string finalText = response.Content ?? string.Empty;
                    string finalReasoning = reasoningBuilder.Length > 0 ? reasoningBuilder.ToString() : null;

                    if (persisted)
                    {
                        bool saved = await SafePersistDbAsync(
                            "complete_nonstream",
                            token => _persistence.CompleteAssistantAsync(
                                assistantMessageId, finalText, finalReasoning, modelUsed, response.FinishReason,
                                response.Usage?.PromptTokens, response.Usage?.CompletionTokens, response.Usage?.TotalTokens, token),
                            3000).ConfigureAwait(false);

                        if (!saved)
                        {
                            await SendPersistenceWarningAsync(
                                sendAsync, envelope,
                                "Ответ получен, но не удалось сохранить его в историю SQLite.",
                                "FinalSaveError").ConfigureAwait(false);
                        }
                    }

                    await SafeSendAsync(sendAsync, IpcMessageCodec.Create(
                        IpcMessageTypes.ChatCompletionCompleted,
                        requestId,
                        new ChatCompletionCompletedPayload
                        {
                            Outcome = ChatOutcomes.Completed,
                            FullContent = response.Content,
                            FinishReason = response.FinishReason,
                            Model = modelUsed,
                            ReasoningContent = finalReasoning,
                            PromptTokens = response.Usage?.PromptTokens,
                            CompletionTokens = response.Usage?.CompletionTokens,
                            TotalTokens = response.Usage?.TotalTokens
                        },
                        envelope.ConversationId)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (operationCts.IsCancellationRequested)
            {
                await FinalizeCancellationAsync().ConfigureAwait(false);
            }
            catch (LlmProviderException lex)
            {
                DiagnosticLogger.Write("chat_failed", lex.Category.ToString(), lex.HttpStatusCode, lex.ProviderErrorType ?? "no-type");

                if (persisted)
                {
                    bool saved = await SafePersistDbAsync(
                        "fail_provider",
                        token => _persistence.FailAssistantAsync(
                            assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), modelUsed,
                            lex.Category.ToString(), lex.Message, token),
                        3000).ConfigureAwait(false);
                    if (!saved)
                    {
                        await SendPersistenceWarningAsync(sendAsync, envelope,
                            "Ошибка генерации и ошибка сохранения частичного ответа в SQLite.", "ErrorSaveError").ConfigureAwait(false);
                    }
                }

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
                // IPC pipe to UI broken: cancel provider HTTP request immediately and finalize DB row as Interrupted.
                try { operationCts.Cancel(); } catch { }
                DiagnosticLogger.Write("chat_ipc_send_broken", "StreamInterrupted", null, ex.GetType().Name);

                if (persisted)
                {
                    await SafePersistDbAsync(
                        "interrupt_on_ipc_broken",
                        token => _persistence.InterruptAssistantAsync(
                            assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), modelUsed,
                            "Соединение с UI разорвано во время генерации", token),
                        2500).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Write("chat_unexpected", ex.GetType().Name, null, null);

                if (persisted)
                {
                    await SafePersistDbAsync(
                        "fail_unexpected",
                        token => _persistence.FailAssistantAsync(
                            assistantMessageId, fullContent.ToString(), reasoningBuilder.ToString(), modelUsed,
                            LlmErrorCategory.HttpError.ToString(), "Непредвиденная ошибка обработки запроса к провайдеру.", token),
                        3000).ConfigureAwait(false);
                }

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
                // Ensure cancellation marker never leaks even if cancelled after terminal branch finished.
                tryConsumeUserCancellation?.Invoke(requestId);
                unregisterOperation(requestId, operationCts);
                operationCts.Dispose();
            }
        }

        private async Task<bool> SafePersistDbAsync(
            string operationName,
            Func<CancellationToken, Task<bool>> writeFunc,
            int timeoutMs)
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    return await writeFunc(cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    int? sqlCode = ex is SqliteException se ? (int?)se.SqliteErrorCode : null;
                    // Never log conversation content — only operation label, exception type and numeric SQLite error code.
                    DiagnosticLogger.Write("sqlite_stream_persist_failed", operationName + "/" + ex.GetType().Name, sqlCode, null);
                    return false;
                }
            }
        }

        private static async Task SendPersistenceWarningAsync(
            Func<IpcEnvelope, Task> sendAsync,
            IpcEnvelope chatEnvelope,
            string message,
            string errorCategory)
        {
            try
            {
                // Envelope.RequestId of the warning frame is unique to avoid colliding with pending chat correlation;
                // the related chat RequestId is carried inside PersistenceWarningPayload.RequestId.
                await sendAsync(IpcMessageCodec.Create(
                    IpcMessageTypes.PersistenceWarning,
                    Guid.NewGuid().ToString("N"),
                    new PersistenceWarningPayload
                    {
                        ConversationId = chatEnvelope.ConversationId,
                        RequestId = chatEnvelope.RequestId,
                        Message = message,
                        ErrorCategory = errorCategory
                    },
                    chatEnvelope.ConversationId)).ConfigureAwait(false);
            }
            catch
            {
                // Pipe closed — warning logged already; never fail the chat operation on warning delivery.
            }
        }

        private async Task<ContextBudgetResult> BuildTokenBudgetAsync(ContextBudgetRequest request, CancellationToken ct)
        {
            ITokenEstimator estimator = LocalEstimator;
            bool remoteAuto = false;
            string mode = _options.TokenEstimationMode ?? "Auto";

            if (string.Equals(mode, "Remote", StringComparison.OrdinalIgnoreCase))
            {
                estimator = _remoteTokenEstimator ?? (ITokenEstimator)LocalEstimator;
                // Strict Remote mode: if no remote estimator was configured at startup, surface estimation failure rather than silently use local.
                if (_remoteTokenEstimator == null)
                {
                    return new ContextBudgetResult
                    {
                        Success = false,
                        ErrorCode = ContextBudgetErrorCodes.TokenEstimationFailed,
                        ErrorMessage = "Строгий режим Remote подсчёта токенов выбран, но официальный оценщик не настроен. Запрос не отправлен."
                    };
                }
            }
            else if (!string.Equals(mode, "Local", StringComparison.OrdinalIgnoreCase))
            {
                // Auto: official token-count API when model supported by endpoint AND API key present; else local conservative estimate.
                if (_remoteTokenEstimator != null &&
                    KimiTokenEstimator.IsSupportedByOfficialEndpoint(request.Model) &&
                    HasApiKeySafe())
                {
                    estimator = _remoteTokenEstimator;
                    remoteAuto = true;
                }
            }

            ContextBudgetResult result = await _budgetManager.BuildContextAsync(request, estimator, ct).ConfigureAwait(false);

            // Auto mode: if remote official token-count endpoint failed, recompute ENTIRE budget deterministically with local estimator
            // (never mix remote and local units inside one calculation; MethodName in diagnostics reflects actual local method).
            if (!result.Success &&
                result.ErrorCode == ContextBudgetErrorCodes.TokenEstimationFailed &&
                remoteAuto &&
                !ct.IsCancellationRequested)
            {
                DiagnosticLogger.Write("token_estimator_auto_fallback", "Local", null, null);
                Console.WriteLine("[ContextBudget] Remote token estimator failed; recomputing budget with LocalConservativeEstimateV1.");
                result = await _budgetManager.BuildContextAsync(request, LocalEstimator, ct).ConfigureAwait(false);
            }

            return result;
        }

        private bool HasApiKeySafe()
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
