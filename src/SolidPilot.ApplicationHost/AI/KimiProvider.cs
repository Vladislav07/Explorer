using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SolidPilot.ApplicationHost.Configuration;
using SolidPilot.ApplicationHost.Diagnostics;
using SolidPilot.ApplicationHost.Security;
using SolidPilot.Core.AI;

namespace SolidPilot.ApplicationHost.AI
{
    /// <summary>
    /// KIMI.AI (OpenAI-compatible Chat Completions) adapter.
    /// - HttpClient instance is injected/reused; API key is read fresh from Windows Credential Manager per request
    ///   and set only on that request's Authorization header (never stored in DefaultRequestHeaders/static state).
    /// - No automatic retries: every user action performs at most one HTTP request.
    /// - SSE completion is recognized ONLY by data: [DONE]; finish_reason alone never completes a stream.
    /// </summary>
    public sealed class KimiProvider : ILLMProvider
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly string[] Roles = { LlmRoles.System, LlmRoles.User, LlmRoles.Assistant };
        private static readonly TimeSpan ValidateConnectionTimeoutCap = TimeSpan.FromSeconds(30);

        private readonly HttpClient _httpClient;
        private readonly KimiProviderOptions _options;
        private readonly Func<string> _apiKeyReader;

        public KimiProvider(HttpClient httpClient, KimiProviderOptions options, Func<string> apiKeyReader = null)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _apiKeyReader = apiKeyReader ?? WindowsCredentialStore.ReadApiKey;
        }

        public string ProviderId => "kimi";

        public LlmProviderCapabilities Capabilities { get; } = new LlmProviderCapabilities
        {
            SupportsStreaming = true,
            ReportsTokenUsage = true,
            SupportedRoles = Roles
        };

        public string EffectiveBaseUrl => _options.BaseUrl;

        public async Task<LlmConnectionStatus> ValidateConnectionAsync(CancellationToken cancellationToken)
        {
            string apiKey = GetApiKeyOrThrow();
            TimeSpan validateTimeout = _options.RequestTimeout < ValidateConnectionTimeoutCap
                ? _options.RequestTimeout
                : ValidateConnectionTimeoutCap;

            // Single monotonic budget shared by HTTP headers and response body read (never two independent timeouts).
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan GetRemainingBudget()
            {
                TimeSpan remaining = validateTimeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new LlmProviderException(LlmErrorCategory.Timeout, "Превышено время ожидания проверки подключения к KIMI.AI (GET /models).");
                }
                return remaining;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (var req = new HttpRequestMessage(HttpMethod.Get, BuildUri("models")))
                {
                    ApplyHeaders(req, apiKey, "application/json");
                    TimeSpan headersBudget = GetRemainingBudget();
                    using (HttpResponseMessage resp = await SendCheckedAsync(req, false, headersBudget, cancellationToken).ConfigureAwait(false))
                    {
                        TimeSpan bodyBudget = GetRemainingBudget();
                        string body = await ReadBodyWithTimeoutAsync(resp, 8 * 1024 * 1024, bodyBudget, cancellationToken).ConfigureAwait(false);
                        KimiModelsResponseDto parsed;
                        try
                        {
                            parsed = Deserialize<KimiModelsResponseDto>(body);
                        }
                        catch (Exception ex) when (!(ex is LlmProviderException) && !(ex is OutOfMemoryException))
                        {
                            DiagnosticLogger.Write("models_parse_failed", "InvalidResponse", 200, ex.GetType().Name);
                            throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ GET /models не является корректным JSON списка моделей.");
                        }

                        if (parsed?.Data == null)
                        {
                            throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ GET /models не содержит массив data.");
                        }

                        var models = new List<LlmModelInfo>();
                        foreach (KimiModelDto m in parsed.Data)
                        {
                            if (!string.IsNullOrWhiteSpace(m.Id))
                            {
                                models.Add(new LlmModelInfo { Id = m.Id, ContextLength = m.ContextLength });
                            }
                        }

                        return new LlmConnectionStatus
                        {
                            IsConnected = true,
                            Message = "Подключение к KIMI.AI подтверждено (GET /models). Доступно моделей: " + models.Count,
                            Models = models
                        };
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new OperationCanceledException(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                DiagnosticLogger.Write("models_read_timeout", "Timeout", null, null);
                throw new LlmProviderException(LlmErrorCategory.Timeout, "Превышено время ожидания тела или заголовков при проверке подключения к KIMI.AI (GET /models).");
            }
            catch (HttpRequestException)
            {
                DiagnosticLogger.Write("models_network_error", "Network", null, "HttpRequestException");
                throw new LlmProviderException(LlmErrorCategory.Network, "Ошибка сети при проверке подключения к KIMI.AI (GET /models).");
            }
        }

        public async Task<LlmCompletionResponse> SendMessageAsync(LlmCompletionRequest request, CancellationToken cancellationToken)
        {
            ValidateCompletionRequest(request);
            string apiKey = GetApiKeyOrThrow();

            var bodyDto = BuildWireRequest(request, stream: false);
            byte[] jsonBytes = Serialize(bodyDto);

            using (var req = new HttpRequestMessage(HttpMethod.Post, BuildUri("chat/completions")))
            {
                req.Content = new ByteArrayContent(jsonBytes);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                ApplyHeaders(req, apiKey, "application/json");

                TimeSpan timeout = request.Timeout ?? _options.RequestTimeout;
                using (var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    ioCts.CancelAfter(timeout);
                    try
                    {
                        using (HttpResponseMessage resp = await SendCheckedAsync(req, false, timeout, cancellationToken).ConfigureAwait(false))
                        {
                            string body = await ReadBodyWithTimeoutAsync(resp, 32 * 1024 * 1024, timeout, cancellationToken).ConfigureAwait(false);
                            KimiChatCompletionDto parsed;
                            try
                            {
                                parsed = Deserialize<KimiChatCompletionDto>(body);
                            }
                            catch (Exception ex) when (!(ex is LlmProviderException) && !(ex is OutOfMemoryException))
                            {
                                DiagnosticLogger.Write("completion_parse_failed", "InvalidResponse", (int)resp.StatusCode, ex.GetType().Name);
                                throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ Chat Completions не является корректным JSON.", (int)resp.StatusCode);
                            }

                            if (parsed?.Choices == null || parsed.Choices.Count == 0 || parsed.Choices[0]?.Message == null)
                            {
                                throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ Chat Completions не содержит choices[0].message.", (int)resp.StatusCode);
                            }

                            KimiChoiceDto choice = parsed.Choices[0];
                            return new LlmCompletionResponse
                            {
                                Model = string.IsNullOrEmpty(parsed.Model) ? request.Model : parsed.Model,
                                Content = choice.Message.Content ?? string.Empty,
                                ReasoningContent = choice.Message.ReasoningContent,
                                FinishReason = choice.FinishReason,
                                Usage = MapUsage(parsed.Usage)
                            };
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        DiagnosticLogger.Write("completion_read_timeout", "Timeout", null, null);
                        throw new LlmProviderException(LlmErrorCategory.Timeout, "Превышено время ожидания тела ответа KIMI.AI.");
                    }
                    catch (HttpRequestException)
                    {
                        DiagnosticLogger.Write("completion_read_network", "Network", null, "HttpRequestException during body read");
                        throw new LlmProviderException(LlmErrorCategory.Network, "Ошибка сети при чтении ответа KIMI.AI.");
                    }
                }
            }
        }

        public async IAsyncEnumerable<LlmStreamEvent> StreamMessageAsync(
            LlmCompletionRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ValidateCompletionRequest(request);
            string apiKey = GetApiKeyOrThrow();
            TimeSpan timeout = request.Timeout ?? _options.RequestTimeout;

            var bodyDto = BuildWireRequest(request, stream: true);
            byte[] jsonBytes = Serialize(bodyDto);

            // Send headers & validate status/Content-Type BEFORE entering yield loop (normal async method allows catch).
            HttpResponseMessage response = null;
            Stream stream = null;
            try
            {
                response = await SendChatStreamResponseAsync(jsonBytes, apiKey, timeout, cancellationToken).ConfigureAwait(false);
                stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                stream?.Dispose();
                response?.Dispose();
                throw;
            }

            try
            {
                var reader = new SseEventStreamReader(stream);
                var contentBuilder = new StringBuilder();
                var reasoningBuilder = new StringBuilder();
                string lastModel = request.Model;
                string finishReason = null;
                LlmUsage lastUsage = null;
                bool doneReceived = false;

                while (true)
                {
                    string dataJson = await ReadNextSsePayloadAsync(reader, timeout, cancellationToken).ConfigureAwait(false);
                    if (dataJson == null)
                    {
                        break; // EOF reached
                    }

                    if (string.Equals(dataJson.Trim(), "[DONE]", StringComparison.Ordinal))
                    {
                        doneReceived = true;
                        break;
                    }

                    KimiChatCompletionDto chunk = ParseStreamChunkOrThrow(dataJson);
                    if (!string.IsNullOrEmpty(chunk.Model))
                    {
                        lastModel = chunk.Model;
                    }

                    // Usage may be at top-level (final stats chunk with choices: []) or on choices[0].usage (provider variants).
                    KimiUsageDto usageDto = chunk.Usage;
                    if (usageDto == null && chunk.Choices != null && chunk.Choices.Count > 0)
                    {
                        usageDto = chunk.Choices[0].Usage;
                    }

                    if (usageDto != null)
                    {
                        lastUsage = MapUsage(usageDto);
                    }

                    // Service chunks (e.g. usage stats or heartbeat metadata) may carry choices: [] — skip safely.
                    if (chunk.Choices == null || chunk.Choices.Count == 0)
                    {
                        continue;
                    }

                    KimiChoiceDto choice = chunk.Choices[0];
                    if (choice == null)
                    {
                        continue;
                    }

                    string contentDelta = choice.Delta?.Content;
                    string reasoningDelta = choice.Delta?.ReasoningContent;

                    if (!string.IsNullOrEmpty(reasoningDelta))
                    {
                        reasoningBuilder.Append(reasoningDelta);
                        yield return new LlmStreamEvent
                        {
                            Type = LlmStreamEventType.ReasoningDelta,
                            ReasoningDelta = reasoningDelta,
                            Model = lastModel
                        };
                    }

                    if (!string.IsNullOrEmpty(choice.FinishReason))
                    {
                        finishReason = choice.FinishReason;
                    }

                    if (!string.IsNullOrEmpty(contentDelta))
                    {
                        contentBuilder.Append(contentDelta);
                        yield return new LlmStreamEvent
                        {
                            Type = LlmStreamEventType.ContentDelta,
                            ContentDelta = contentDelta,
                            Model = lastModel
                        };
                    }
                }

                if (!doneReceived)
                {
                    DiagnosticLogger.Write("sse_missing_done", "StreamInterrupted", null, "EOF before data: [DONE]");
                    throw new LlmProviderException(
                        LlmErrorCategory.StreamInterrupted,
                        "Поток ответа прерван до получения маркера завершения data: [DONE] (генерация не завершена).");
                }

                yield return new LlmStreamEvent
                {
                    Type = LlmStreamEventType.Completed,
                    Model = lastModel,
                    FinishReason = finishReason,
                    Usage = lastUsage,
                    ReasoningContent = reasoningBuilder.Length > 0 ? reasoningBuilder.ToString() : null
                };
            }
            finally
            {
                stream?.Dispose();
                response?.Dispose();
            }
        }

        private async Task<HttpResponseMessage> SendChatStreamResponseAsync(
            byte[] jsonBytes,
            string apiKey,
            TimeSpan timeout,
            CancellationToken callerToken)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, BuildUri("chat/completions")))
            {
                req.Content = new ByteArrayContent(jsonBytes);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                ApplyHeaders(req, apiKey, "text/event-stream");

                HttpResponseMessage resp = await SendCheckedAsync(req, true, timeout, callerToken).ConfigureAwait(false);
                string mediaType = resp.Content?.Headers?.ContentType?.MediaType;
                if (string.IsNullOrEmpty(mediaType) || !mediaType.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    string foundType = mediaType ?? "<отсутствует>";
                    resp.Dispose();
                    DiagnosticLogger.Write("sse_wrong_content_type", "InvalidResponse", (int)HttpStatusCode.OK, foundType);
                    throw new LlmProviderException(
                        LlmErrorCategory.InvalidResponse,
                        "API не вернул потоковый Content-Type text/event-stream (получено: " + foundType + ").");
                }

                return resp;
            }
        }

        private async Task<HttpResponseMessage> SendCheckedAsync(
            HttpRequestMessage request,
            bool isStream,
            TimeSpan timeout,
            CancellationToken callerToken)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken))
            {
                timeoutCts.CancelAfter(timeout);
                HttpResponseMessage resp = null;
                try
                {
                    resp = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

                    if (!resp.IsSuccessStatusCode)
                    {
                        LlmProviderException mapped = await MapHttpErrorAsync(resp, callerToken).ConfigureAwait(false);
                        resp.Dispose();
                        throw mapped;
                    }

                    return resp;
                }
                catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
                {
                    resp?.Dispose();
                    // Propagate cancellation directly — never convert user cancellation into an error.
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    resp?.Dispose();
                    DiagnosticLogger.Write("http_timeout", "Timeout", null, ex.GetType().Name);
                    throw new LlmProviderException(LlmErrorCategory.Timeout, "Превышено время ожидания ответа KIMI.AI (" + timeout.TotalSeconds.ToString("0") + " с).");
                }
                catch (HttpRequestException ex)
                {
                    resp?.Dispose();
                    // Never include request content or headers in diagnostics.
                    DiagnosticLogger.Write("http_network_error", "Network", null, ex.GetType().Name + " inner=" + (ex.InnerException?.GetType().Name ?? "none"));
                    throw new LlmProviderException(
                        LlmErrorCategory.Network,
                        "Недоступность API KIMI.AI или ошибка сети (не удалось установить HTTP-соединение).",
                        innerException: null);
                }
            }
        }

        private async Task<LlmProviderException> MapHttpErrorAsync(HttpResponseMessage resp, CancellationToken callerToken)
        {
            int status = (int)resp.StatusCode;
            string body = string.Empty;
            try
            {
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken))
                {
                    readCts.CancelAfter(TimeSpan.FromSeconds(15));
                    body = await ReadContentLimitedAsync(resp, 256 * 1024, readCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Error body could not be read — still map by HTTP status.
            }

            string errorType = null;
            string providerMsg = null;
            try
            {
                var err = Deserialize<KimiErrorEnvelopeDto>(body);
                errorType = err?.Error?.Type;
                providerMsg = err?.Error?.Message;
            }
            catch
            {
                // Non-JSON error body (e.g. proxy HTML page) — do not surface raw HTML/stack traces.
            }

            int? retryAfter = null;
            if (resp.Headers.TryGetValues("Retry-After", out IEnumerable<string> values))
            {
                foreach (string v in values)
                {
                    if (int.TryParse(v, out int seconds) && seconds >= 0)
                    {
                        retryAfter = seconds;
                        break;
                    }
                }
            }

            string safeType = string.IsNullOrWhiteSpace(errorType) ? null : TrimSafe(errorType, 80);
            string safeDetail = string.IsNullOrWhiteSpace(providerMsg) ? null : TrimSafe(providerMsg, 240);
            string detailSuffix = string.IsNullOrEmpty(safeType) && string.IsNullOrEmpty(safeDetail)
                ? string.Empty
                : " [" + (safeType ?? "error") + (string.IsNullOrEmpty(safeDetail) ? "" : ": " + safeDetail) + "]";

            DiagnosticLogger.Write("provider_http_error", status.ToString(), status, safeType ?? "no-error-type");

            LlmErrorCategory category;
            string userMessage;

            switch (status)
            {
                case 401:
                    category = LlmErrorCategory.Authentication;
                    userMessage = "Ошибка авторизации KIMI.AI (HTTP 401): ключ недействителен, не для этой платформы/региона или это ключ Kimi Code. Проверьте ключ в настройках.";
                    break;
                case 403:
                    category = LlmErrorCategory.PermissionDenied;
                    userMessage = "Отсутствует разрешение на доступ к API (HTTP 403): проверьте права/тариф аккаунта или ограничение по IP в организации.";
                    break;
                case 404:
                    category = LlmErrorCategory.ModelOrEndpointNotFound;
                    userMessage = "Модель или endpoint не найдены (HTTP 404): проверьте имя модели и её доступность для вашего аккаунта (обновите список моделей).";
                    break;
                case 429:
                    category = LlmErrorCategory.RateLimitOrQuota;
                    if (string.Equals(safeType, "exceeded_current_quota_error", StringComparison.OrdinalIgnoreCase))
                    {
                        userMessage = "Недостаточный баланс или квота аккаунта (HTTP 429, exceeded_current_quota_error). Проверьте баланс в консоли KIMI API.";
                    }
                    else if (string.Equals(safeType, "engine_overloaded_error", StringComparison.OrdinalIgnoreCase))
                    {
                        userMessage = "Сервис модели временно перегружен (HTTP 429, engine_overloaded_error). Повторите позже.";
                    }
                    else
                    {
                        userMessage = "Превышен лимит запросов (HTTP 429, rate limit). Снизьте частоту обращений.";
                    }

                    if (retryAfter.HasValue)
                    {
                        userMessage += " Рекомендуемая пауза (Retry-After): " + retryAfter.Value + " с.";
                    }

                    break;
                case 400:
                    category = LlmErrorCategory.InvalidRequest;
                    userMessage = "Некорректный запрос к KIMI.AI (HTTP 400)" + (string.IsNullOrEmpty(safeDetail) ? ". Проверьте параметры и длину контекста." : detailSuffix);
                    break;
                case 500:
                case 502:
                case 503:
                case 504:
                    category = LlmErrorCategory.ServerError;
                    userMessage = "Временная ошибка сервера KIMI.AI (HTTP " + status + "). Повторите запрос позже. Автоматический повтор отключён.";
                    break;
                default:
                    category = LlmErrorCategory.HttpError;
                    userMessage = "Ошибка HTTP " + status + " при обращении к KIMI.AI" + detailSuffix;
                    break;
            }

            // Strip CRLF from error detail for clean UI display.
            userMessage = userMessage.Replace("\r", " ").Replace("\n", " ");
            return new LlmProviderException(category, userMessage, status, safeType, retryAfter);
        }

        private string GetApiKeyOrThrow()
        {
            string key;
            try
            {
                key = _apiKeyReader();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is UnauthorizedAccessException)
            {
                DiagnosticLogger.Write("credential_read_failed", "MissingApiKey", null, ex.GetType().Name);
                throw new LlmProviderException(LlmErrorCategory.MissingApiKey, "API-ключ недоступен: не удалось прочитать Windows Credential Manager.");
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new LlmProviderException(LlmErrorCategory.MissingApiKey, "API-ключ KIMI.AI не настроен. Введите и сохраните API-ключ в разделе настроек.");
            }

            return key;
        }

        private static void ApplyHeaders(HttpRequestMessage req, string apiKey, string acceptMediaType)
        {
            // Key attached ONLY to this single request instance, never to shared HttpClient.DefaultRequestHeaders.
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Headers.Accept.Clear();
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
        }

        private Uri BuildUri(string relativePath)
        {
            return new Uri(_options.BaseUrl.TrimEnd('/') + "/" + relativePath, UriKind.Absolute);
        }

        private static void ValidateCompletionRequest(LlmCompletionRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Model))
            {
                throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Не указана модель для запроса.");
            }

            if (request.Messages == null || request.Messages.Count == 0)
            {
                throw new LlmProviderException(LlmErrorCategory.InvalidRequest, "Список сообщений диалога пуст.");
            }
        }

        private KimiChatRequest BuildWireRequest(LlmCompletionRequest request, bool stream)
        {
            var messages = new List<KimiMessageDto>(request.Messages.Count);
            foreach (LlmMessage m in request.Messages)
            {
                if (m == null || string.IsNullOrWhiteSpace(m.Role))
                {
                    continue;
                }

                messages.Add(new KimiMessageDto
                {
                    Role = m.Role,
                    Content = m.Content ?? string.Empty,
                    ReasoningContent = m.Role == LlmRoles.Assistant ? m.ReasoningContent : null
                });
            }

            return new KimiChatRequest
            {
                Model = request.Model,
                Messages = messages,
                Stream = stream,
                StreamOptions = stream ? new KimiStreamOptions { IncludeUsage = true } : null,
                MaxCompletionTokens = request.MaxCompletionTokens ?? _options.MaxCompletionTokens,
                ReasoningEffort = string.IsNullOrWhiteSpace(request.ReasoningEffort) ? _options.ReasoningEffort : request.ReasoningEffort
            };
        }

        private static async Task<string> ReadBodyWithTimeoutAsync(HttpResponseMessage resp, int maxBytes, TimeSpan timeout, CancellationToken callerToken)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(callerToken))
            {
                cts.CancelAfter(timeout);
                return await ReadContentLimitedAsync(resp, maxBytes, cts.Token).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadContentLimitedAsync(HttpResponseMessage resp, int maxBytes, CancellationToken cancellationToken)
        {
            using (Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                using (var ms = new MemoryStream())
                {
                    byte[] buffer = new byte[16384];
                    while (true)
                    {
                        int n = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                        if (n == 0)
                        {
                            break;
                        }

                        ms.Write(buffer, 0, n);
                        if (ms.Length > maxBytes)
                        {
                            throw new LlmProviderException(LlmErrorCategory.InvalidResponse, "Ответ API превысил допустимый размер буфера чтения.");
                        }
                    }

                    return Utf8.GetString(ms.ToArray());
                }
            }
        }

        private static async Task<string> ReadNextSsePayloadAsync(
            SseEventStreamReader reader,
            TimeSpan timeout,
            CancellationToken callerToken)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken))
            {
                timeoutCts.CancelAfter(timeout);
                try
                {
                    return await reader.ReadEventAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    DiagnosticLogger.Write("sse_timeout", "Timeout", null, ex.GetType().Name);
                    throw new LlmProviderException(LlmErrorCategory.Timeout, "Истекло время ожидания следующего фрагмента потока KIMI.AI.");
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException)
                {
                    DiagnosticLogger.Write("sse_read_aborted", "StreamInterrupted", null, ex.GetType().Name);
                    throw new LlmProviderException(
                        LlmErrorCategory.StreamInterrupted,
                        "Сетевое соединение оборвалось до завершения потока SSE: " + ex.Message);
                }
            }
        }

        private static KimiChatCompletionDto ParseStreamChunkOrThrow(string dataJson)
        {
            try
            {
                return Deserialize<KimiChatCompletionDto>(dataJson)
                    ?? throw new SerializationException("Null chunk");
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                DiagnosticLogger.Write("sse_chunk_invalid_json", "StreamInterrupted", null, ex.GetType().Name);
                throw new LlmProviderException(
                    LlmErrorCategory.StreamInterrupted,
                    "Поток SSE прерван: получен некорректный JSON в data-событии.");
            }
        }

        private static byte[] Serialize<T>(T value)
        {
            using (var ms = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(ms, value);
                return ms.ToArray();
            }
        }

        private static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new SerializationException("Empty JSON body.");
            }

            using (var ms = new MemoryStream(Utf8.GetBytes(json), false))
            {
                return new DataContractJsonSerializer(typeof(T)).ReadObject(ms) as T;
            }
        }

        private static LlmUsage MapUsage(KimiUsageDto dto)
        {
            if (dto == null)
            {
                return null;
            }

            return new LlmUsage
            {
                PromptTokens = dto.PromptTokens,
                CompletionTokens = dto.CompletionTokens,
                TotalTokens = dto.TotalTokens
            };
        }

        private static string TrimSafe(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length > max ? s.Substring(0, max) : s;
        }
    }
}
