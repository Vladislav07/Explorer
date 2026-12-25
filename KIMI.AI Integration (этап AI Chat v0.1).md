Итоговый отчёт: KIMI.AI Integration (этап AI Chat v0.1)

1. Подтверждённые параметры KIMI.AI API и официальные источники

Проверены непосредственно перед реализацией (загружены и прочитаны по HTTP, без обращений к GitHub):
- https://platform.kimi.ai/docs/get-your-api-key (Quickstart)
- https://platform.kimi.ai/docs/models (Model List)
- https://platform.kimi.ai/docs/guide/utilize-the-streaming-output-feature-of-kimi-api (Streaming)
- https://www.kimi.ai/help/kimi-api/api-troubleshooting (API troubleshooting)
- Дополнительно из официального индекса https://platform.kimi.ai/docs/llms.txt: api/chat.md (Chat Completions API + OpenAPI), api/list-models.md (List Models + OpenAPI), api/errors.md (Common Error Codes), api/models-overview.md (Model Parameter Reference), guide/use-thinking-models.md (Thinking Models).

Параметр: Международный API Base URL
Подтверждённое значение: https://api.moonshot.ai/v1 (сервер в OpenAPI https://api.moonshot.ai, пути /v1/...)
Источник: Quickstart (base_url = "https://api.moonshot.ai/v1"), api/chat.md (servers: url: https://api.moonshot.ai),
  api/list-models.md
────────────────────────────────────────
Параметр: Изоляция ключей, регионов и продуктов
Подтверждённое значение: Ключи platform.kimi.ai международной платформы не взаимозаменяемы с региональными
  платформами и с Kimi Code / Membership. Использование чужого ключа/региона даёт 401 или 404. Настройки Claude Code
  / Kimi Code НЕ используются
Источник: api-troubleshooting («API troubleshooting» — разделы про 401/404 и независимость продуктов),
  list-models.md (NOTE/WARNING), errors.md («Platform key isolation»)
────────────────────────────────────────
Параметр: Авторизация
Подтверждённое значение: Authorization: Bearer {API_KEY}, Content-Type: application/json
Источник: Quickstart (curl), api/chat.md, api/list-models.md
────────────────────────────────────────
Параметр: Chat Completions
Подтверждённое значение: POST {BaseUrl}/chat/completions = POST https://api.moonshot.ai/v1/chat/completions
Источник: Quickstart, api/chat.md (POST /v1/chat/completions)
────────────────────────────────────────
Параметр: Модели (список платформы)
Подтверждённое значение: Актуальные невыведенные модели в Model List: kimi-k3.1-pro (основной кандидат —
  подтверждён), kimi-k3.1-pro-highspeed (альтернативный — подтверждён, те же параметры), kimi-k3; также в Model
  Parameter Reference фигурирует kimi-k3.2-flash. Старые moonshot-v1-*, kimi-latest, kimi-k2-* — Deprecated.
  Реальный список для конкретного аккаунта проверяется только через GET /v1/models
Источник: docs/models.md, docs/get-your-api-key.md, api/models-overview.md
────────────────────────────────────────
Параметр: Проверка доступности моделей
Подтверждённое значение: GET {BaseUrl}/models с Authorization: Bearer ... → 200, объект
  {"object":"list","data":[{"id":"...","context_length":...,"object":"model",...}]}
Источник: api/list-models.md, рекомендация в api-troubleshooting («Call GET /v1/models with the same key...»)
────────────────────────────────────────
Параметр: Параметры запроса
Подтверждённое значение: Обязательные: model, messages (role: system/user/assistant, content строка непустая).
  max_completion_tokens (по умолчанию у K3 = 131072, до 1048576; старый max_tokens deprecated). reasoning_effort
  (low/high/max, по умолчанию max для K3.1)
Источник: api/chat.md (ChatRequestBase / KimiK3ChatRequestBase OpenAPI), api-troubleshooting
────────────────────────────────────────
Параметр: Запрещённые к передаче параметры K3
Подтверждённое значение: У kimi-k3.1-pro, kimi-k3.1-pro-highspeed, kimi-k3 параметры temperature (1.0), top_p
  (0.95), n (1), presence_penalty/frequency_penalty (0) фиксированы: передача другого значения возвращает ошибку —
  поэтому KimiProvider не отправляет их вообще. Параметр thinking в K3 не поддерживается — не отправляется
Источник: api/models-overview.md (NOTE «Fixed means the parameter cannot be modified... do not pass it explicitly»),
  use-thinking-models.md («you do not need to (and should not) pass the thinking parameter»)
────────────────────────────────────────
Параметр: Preserved Thinking (многотуровость)
Подтверждённое значение: K3 модели «думают» всегда: в потоке сначала идёт delta.reasoning_content, затем
  delta.content. Для многотурового контекста рекомендуется передавать reasoning_content исторических ответов
  ассистента
Источник: api/chat.md (Streaming Response), use-thinking-models.md, streaming guide
────────────────────────────────────────
Параметр: Формат SSE
Подтверждённое значение: Content-Type: text/event-stream, кадры разделены пустой строкой (\n\n, обрабатываются и
  \r\n\r\n), поля data: {...}; role в первом чанке, текст в delta.content
Источник: Streaming guide («Raw SSE Format and Reading Without an SDK»)
────────────────────────────────────────
Параметр: Служебные chunks (choices: []) и usage
Подтверждённое значение: При stream_options: {"include_usage": true} перед [DONE] приходит чанк с choices: [] и
  usage на верхнем уровне (prompt_tokens, completion_tokens, total_tokens); usage может быть null в обычных чанках,
  возможен choices[0].usage — всё обрабатывается
Источник: Streaming guide («Count Token Usage»), api/chat.md (stream_options)
────────────────────────────────────────
Параметр: Условие завершения потока
Подтверждённое значение: Только data: [DONE]. Прямая цитата документации: «Always use data: [DONE] to determine
  whether transmission is complete rather than relying on finish_reason alone. Until data: [DONE] arrives, treat the
  message as incomplete even if finish_reason=stop has already been received.»
Источник: Streaming guide («Raw SSE Format...»)
────────────────────────────────────────
Параметр: Отмена потока
Подтверждённое значение: Закрытие базового HTTP-соединения / прекращение чтения — реализовано через отмену
  HttpClient (CancellationToken)
Источник: Streaming guide («Stop Streaming Output»)
────────────────────────────────────────
Параметр: HTTP-ошибки и формат ошибки
Подтверждённое значение: JSON {"error":{"message":"...","type":"...","code":"..."}} (обязательное поле message); 401
  (invalid_authentication_error, incorrect_api_key_error), 403 (permission_denied_error), 404
  (resource_not_found_error — модель не существует или недоступна тарифу/аккаунту), 400 (invalid_request_error,
  content_filter), 429 три причины: engine_overloaded_error, rate_limit_reached_error (RPM/TPM/TPD/concurrency),
  exceeded_current_quota_error (баланс); Retry-After для 429; 500/503/504 — серверные; 499 — клиент отключился.
  OpenAI SDK в примерах по умолчанию делает повторы (предупреждение документации о раздувании квоты 429) — у нас
  автоповторы отключены
Источник: api/errors.md, api-troubleshooting («Why do I still get 429...»), api/chat.md
────────────────────────────────────────
Параметр: Rate limits и баланс
Подтверждённое значение: Тарифные RPM/TPM/TPD/лимиты конкурентности зависят от суммы пополнения конкретного
  аккаунта; доступность kimi-k3.1-pro открывается после пополнения (минимум $1 по справке). На конкретном аккаунте
  не проверялось — ключ не предоставлен
Источник: api-troubleshooting («What do I need to use Kimi K3.1 Pro?», 429 error.type)

2. Реализованная архитектура Provider

Размещение строго по разделу 6 задания (4 проекта, пятый не создан):

- SolidPilot.Core (net10.0) — AI/ILLMProvider.cs, AI/LlmModels.cs, AI/LlmProviderException.cs:
  - Интерфейс ILLMProvider (ProviderId, Capabilities, ValidateConnectionAsync, SendMessageAsync, StreamMessageAsync → IAsyncEnumerable<LlmStreamEvent> с событиями ContentDelta и Completed), отмена через CancellationToken.
  - Собственные модели LlmMessage, LlmCompletionRequest, LlmCompletionResponse, LlmStreamEvent, LlmUsage, LlmModelInfo, LlmConnectionStatus; собственные категории ошибок LlmErrorCategory и LlmProviderException (безопасное Message без ключей и stack traces, HttpStatusCode, ProviderErrorType, RetryAfterSeconds).
  - Независимость проверена автоматическим поиском: в src/SolidPilot.Core нет ни одной ссылки/использования System.Net, Named Pipes, System.Windows (WPF), SolidPilot.Contracts, DllImport/advapi32/Credential Manager, Kimi/moonshot. Core.csproj не получил ни одной новой зависимости.
- SolidPilot.ApplicationHost (net10.0) — реализация AI/KimiProvider.cs (KimiProvider : ILLMProvider), wire-DTO и SSE-читатель внутри AI/ (провайдер-специфичные JSON-поля OpenAI наружу не выходят).
- Интеграция в Host: общий для процесса HttpClient создаётся в Program.cs (Timeout = InfiniteTimeSpan — таймауты управляются явными CancellationTokenSource на запрос, AllowAutoRedirect = false — чтобы Bearer-токен никогда не утекал через перенаправление на чужой хост, поддержка GZip/Deflate) и передаётся в единый экземпляр KimiProvider. Chat/ChatCommandProcessor.cs связывает IPC и ILLMProvider (преобразование DTO, ограничение контекста, отмена, маппинг ошибок и отмены в терминальные события чата).
- Конфигурирование без правки кода и без секретов: файл %LOCALAPPDATA%\SolidPilot\kimi-settings.json (BaseUrl, Model, RequestTimeoutSeconds, MaxCompletionTokens по умолчанию 8192, MaxContextMessages по умолчанию 24, ReasoningEffort) + несекретные переменные окружения для запуска (SOLIDPILOT_KIMI_BASE_URL, SOLIDPILOT_KIMI_MODEL, SOLIDPILOT_KIMI_TIMEOUT_SECONDS). Валидация BaseUrl: разрешён только https:// (либо http:// только для localhost/loopback при тестировании — Bearer-ключ физически нельзя отправить открытым HTTP в сеть). Модель также выбирается пользователем в UI на каждый запрос.
- Жизненный цикл HttpClient и ключа: HttpClient один на процесс Host (переиспользуется). Ключ не хранится в DefaultRequestHeaders и статиках: перед каждым запросом KimiProvider заново читает его через Func<string> (по умолчанию — WindowsCredentialStore.ReadApiKey из Credential Manager) и прикрепляет Authorization: Bearer ... только к создаваемому на этот запрос HttpRequestMessage (после запроса объект запроса освобождается).
- Обработка ошибок и автоповторы: каждая операция выполняет ровно один HTTP-запрос (автоматических повторов нет — подтверждено счётчиком mock-сервера: на 8 запросов с ошибками пришло ровно 8 POST). Ошибки разделяются на категории: MissingApiKey, Authentication (401), PermissionDenied (403), ModelOrEndpointNotFound (404), RateLimitOrQuota (429 с различением exceeded_current_quota_error = баланс и rate_limit_reached_error/engine_overloaded_error = лимит/перегрузка, чтением Retry-After), InvalidRequest (400), ServerError (5xx), Timeout, Network, InvalidResponse (неверный Content-Type / битый JSON / пустой choices), StreamInterrupted (обрыв SSE до [DONE], битый JSON внутри SSE, незавершённое событие при EOF), HttpError (прочие HTTP-коды). Пользователь получает понятные сообщения на русском без stack traces; технические детали (категория, HTTP-код, error.type, класс исключения, длительность) пишутся в диагностический журнал.
- Ограничение контекста: на стороне UI передаются не более 20 последних непустых завершённых реплик текущей сессии (в памяти), на стороне Host дополнительно действует ограничение MaxContextMessages (по умолчанию 24 реплики user/assistant + одна system-инструкция). Непустые сообщения проверяются, поддерживаются роли system/user/assistant и reasoning_content ассистента. Неограниченная история модели не отправляется.

3. Реализация Credential Manager

Файл: src/SolidPilot.ApplicationHost/Security/WindowsCredentialStore.cs (P/Invoke advapi32.dll: CredWriteW, CredReadW, CredDeleteW, CredFree, никаких внешних NuGet-пакетов).

- Тип и контекст: Windows Generic Credential (CRED_TYPE_GENERIC = 1), персистентность CRED_PERSIST_LOCAL_MACHINE (хранится для текущего Windows-пользователя на данной машине, переживает перезапуск Host и системы; UserName метаданных — несекретная метка "kimi-api"). Байты ключа в blob — UTF-8 точной длины (нативный буфер и управляемый массив затираются нулями после записи).
- Целевые имена (белый список, произвольное имя через окружение передать нельзя):
  - Основное: SolidPilot.Kimi.ApiKey — используется всегда в обычном запуске.
  - Изолированное тестовое: SolidPilot.Kimi.ApiKey.Tests — допускается только через явное SOLIDPILOT_CRED_TARGET = "SolidPilot.Kimi.ApiKey.Tests" (сделано по требованию безопасности, чтобы автотесты никогда не читали и не изменяли реальный ключ пользователя). После всех тестов записей SolidPilot* в Credential Manager не осталось (cmdkey /list — 0 записей).
- Операции: сохранение/замена (SetApiKeyRequest → перезапись той же записи), чтение и проверка наличия внутри Host (GetApiKeyStatusRequest / перед каждым обращением к KimiProvider), удаление (DeleteApiKeyRequest).
- Передача и защита секрета:
  - UI берёт ключ из PasswordBox с маской (PasswordChar="●"), сразу очищает PasswordBox.Password и передаёт ключ Host только в отдельной команде SetApiKeyRequestPayload по локальному Named Pipe с CurrentUserOnly.
  - Host никогда не логирует Payload (проверено: в журнале и Console.WriteLine логируются только тип сообщения, префикс RequestId и длины). В ответах ApiKeyStatusResponse возвращаются только HasKey, Status (NotConfigured, Configured, Saved, Deleted, Unavailable, SaveError, DeleteError), понятное Message, BaseUrl и DefaultModel. Сам ключ (даже частично) из Host в UI никогда не возвращается.
  - В JSON-конфиге, SQLite (которой пока нет), исходниках и аргументах командной строки ключ отсутствует. Проверено автотестами поиском подстрок тестовых ключей по логам Host (stdout/stderr), диагностическому журналу %LOCALAPPDATA%\SolidPilot\logs\host-diagnostics.log, локальным JSON-файлам, журналу UI и исходному коду — нигде не найден.
  - При сохранении ключа нет автоматической отправки на сервер (проверено счётчиками mock-сервера: chat_posts=0, models_gets=0). Проверка авторизации выполняется только по явной кнопке пользователя «Проверить API и загрузить модели».

4. Изменения IPC

Использован существующий IPC v1 и одна реализация IpcClient / IpcServer / IpcClientSession — переписывания нет. Не изменены: Named Pipes (канал, CurrentUserOnly), структура и формат Envelope (ProtocolVersion, MessageId, MessageType, RequestId, ConversationId, Payload), 4-байтовый length-prefix framing, сериализатор (DataContractJsonSerializer), MaxMessageBytes (1 MiB), ProtocolVersion = 1.

Оценка аддитивного расширения v1 (почему ProtocolVersion остаётся 1)

Расширение строго аддитивное: добавлены новые значения строки MessageType и новые классы DTO, связанные через существующий механизм IpcMessageCodec.Create<T> / GetPayload<T>; ни одно поле существующих DTO или Envelope не удалено и не переименовано. Оба процесса (UI и ApplicationHost) выпускаются и запускаются совместно из одного решения. При этом обратная безопасность сохранена даже при смешанных версиях: старый бинарник при получении неизвестного MessageType пройдёт через IpcMessageTypes.IsKnown == false и вернёт контролируемый OperationFailed (UnknownMessageType), а не выполнит неизвестную команду. Протоколом v1 обратная совместимость старых команд (Ping*, StartOperationRequest, CancelRequest, HostShutdown*, фрейминг, ошибки) полностью сохранена — прежние наборы WireTests.ps1 (20/20 PASS) и UiTests.ps1 (9/9 PASS) прогнаны повторно на новых бинарниках без единого изменения их кода и прошли.

Новые типы сообщений (ProtocolVersion = 1)

Направление: UI → Host
MessageType: ChatCompletionRequest
DTO Payload: ChatCompletionRequestPayload (Messages, Model, Stream, SystemPrompt, MaxCompletionTokens,
  ReasoningEffort)
Назначение: Запрос ответа модели (и потоковый, и обычный при Stream=false); RequestId и ConversationId берутся из
  Envelope (уникальный RequestId на каждую генерацию, ConversationId идентифицирует диалог сессии)
────────────────────────────────────────
Направление: Host → UI
MessageType: ChatStreamChunk
DTO Payload: ChatStreamChunkPayload (Sequence 1..N, ContentDelta, Model)
Назначение: Потоковый фрагмент delta.content, связанный с RequestId и ConversationId исходного запроса, строго
  упорядоченный по Sequence
────────────────────────────────────────
Направление: Host → UI
MessageType: ChatCompletionCompleted
DTO Payload: ChatCompletionCompletedPayload (Outcome: Completed или Cancelled, FullContent, FinishReason, Model,
  ReasoningContent, PromptTokens?, CompletionTokens?, TotalTokens?)
Назначение: Единое терминальное событие завершения и отмены (при Cancelled FinishReason="cancelled", передаётся
  полученный до отмены текст)
────────────────────────────────────────
Направление: Host → UI
MessageType: ChatCompletionFailed
DTO Payload: ChatCompletionFailedPayload (Category, Message, HttpStatusCode?, ProviderErrorType?, PartialContent?,
  RetryAfterSeconds?)
Назначение: Терминальное событие ошибки с категорией и сохранённой частичной генерацией
────────────────────────────────────────
Направление: UI → Host
MessageType: SetApiKeyRequest
DTO Payload: SetApiKeyRequestPayload (ApiKey)
Назначение: Только команда записи секрета в Credential Manager
────────────────────────────────────────
Направление: UI → Host
MessageType: GetApiKeyStatusRequest / DeleteApiKeyRequest
DTO Payload: EmptyPayload
Назначение: Запрос статуса ключа / удаление ключа
────────────────────────────────────────
Направление: Host → UI
MessageType: ApiKeyStatusResponse
DTO Payload: ApiKeyStatusResponsePayload (HasKey, Status, Message, BaseUrl, DefaultModel)
Назначение: Ответ для трёх команд выше — без секрета
────────────────────────────────────────
Направление: UI → Host
MessageType: ValidateProviderRequest
DTO Payload: ValidateProviderRequestPayload (Model?)
Назначение: Проверка авторизации и доступности моделей (GET /models)
────────────────────────────────────────
Направление: Host → UI
MessageType: ProviderStatus
DTO Payload: ProviderStatusPayload (Success, Category, Message, BaseUrl, Model, RequestedModelAvailable,
  AvailableModels)
Назначение: Статус подключения и подтверждённые модели аккаунта

Отмена и отзывчивость

- Используется существующий CancelRequest и словарь активных операций в IpcClientSession (TryRegisterOperation/RemoveOperation по паре RequestId + ссылка на CTS — исключена ошибка снятия чужой операции при повторном использовании id). Отмена отменяет CancellationToken HTTP-запроса и чтения потока SSE (HttpClient разрывает соединение с провайдером).
- Чат выполняется в фоновой задаче сессии (runningTasks), поэтому цикл чтения pipe свободен: во время генерации принимаются Ping, CancelRequest и другие команды. Все исходящие кадры упорядочиваются через единый write-gate с таймаутом 15 с.
- Отсутствие поздних фрагментов: все события одной генерации отправляются последовательно из одной задачи, поэтому после терминального ChatCompletionCompleted/ChatCompletionFailed для этого RequestId ни одного чанка от неё не отправляется; дополнительно UI игнорирует ChatStreamChunk с чужим/уже завершённым RequestId или несовпадающим ConversationId.
- При разрыве IPC-соединения (закрытие клиента или падение UI) срабатывает отмена _sessionCts, на которую ссылаются CTS всех чатов сессии — HTTP-запрос к провайдеру отменяется. Job Object из предыдущего этапа остаётся защитой на случай принудительного убийства процесса UI.

5. Реализация SSE и streaming

Путь: KIMI API → KimiProvider (HttpClient ResponseHeadersRead + SseEventStreamReader) → ChatCommandProcessor → IpcClientSession (length-prefix + JSON) → IpcClient → Dispatcher → ListBox UI.

- stream: true + stream_options: { include_usage: true } — отправляются только в потоковом режиме (при Stream=false stream_options опускается благодаря EmitDefaultValue=false — проверено в теле HTTP-запроса на mock-сервере).
- Запрос выполняется с HttpCompletionOption.ResponseHeadersRead — ответ не буферизуется целиком.
- Проверяется HTTP-статус (до чтения тела потока) и Content-Type строго text/event-stream (иначе InvalidResponse).
- Побайтовый инкрементальный разбор (SseEventStreamReader): байты накапливаются в рабочем буфере, строки вырезаются по байту \n (UTF-8 мультибайтовый символ никогда не содержит байт 0x0A, поэтому разрыв сетевого чтения посередине кириллического символа никогда не портит текст). Поддерживаются \n и \r\n, несколько строк data: в одном событии (склеиваются через \n), комментарии-keep-alive (:...), пустые строки-разделители. При EOF с незавершённой строкой или незакрытым пустой строкой событием бросается обрыв (StreamInterrupted), а не «частично прочитанное принимается за целое».
- Обработка JSON чанка: извлекается usage (из верхнего usage либо choices[0].usage); пустой/null массив choices безопасно пропускается после чтения usage из этого служебного чанка; накапливается delta.content (выдаётся наружу как LlmStreamEvent.ContentDelta) и отдельно delta.reasoning_content (не попадает в текст ответа, возвращается в терминальном событии для Preserved Thinking); finish_reason только запоминается.
- Цикл чтения останавливается только при получении data: [DONE] ([DONE] с любым пробелом после двоеточия). После цикла проверяется флаг doneReceived: если поток закончился (EOF или исключение чтения) до [DONE] — выбрасывается LlmProviderException(StreamInterrupted), и UI помечает генерацию прерванной с сохранением частичного текста. Только после [DONE] выдаётся событие Completed с FinishReason, Usage и ReasoningContent.
- Таймауты: таймаут ожидания заголовков ответа (RequestTimeoutSeconds, по умолчанию 180 с, настраивается) и таймаут ожидания следующего события SSE между чтениями (тот же настраиваемый порог) — отмена по этому таймеру отличается от CancellationToken пользователя и маппится в Timeout, а не в Cancelled.

6. Изменения WPF UI

SolidPilot.UI (net48), одна реализация IpcClient и HostProcessManager (никаких прямых обращений UI к KIMI.AI — UI не ссылается на KimiProvider, HttpClient или Credential Manager; ключ в UI после клика «Сохранить ключ» очищается из контрола).

Реализовано в существующем MainWindow (все прежние технические контролы сохранены с теми же x:Name — прежние тесты IPC работают без правок):
- Список сообщений пользователя и AI (ListBox MessagesListBox с пузырьками ChatMessageItem : INotifyPropertyChanged: заголовок роли/статуса, текст ответа с переносом, контекстное меню «Копировать текст сообщения» через Clipboard.SetText). Модель UI для элементов списка — новый файл ChatMessageItem.cs.
- Поле ввода многострочного текста (InputTextBox), отправка кнопкой «Отправить» (SendMessageButton) или по Enter (Shift+Enter — перенос строки).
- Потоковое отображение ответа: фрагменты ChatStreamChunk дописываются в ContentText текущего элемента AI через Dispatcher с уведомлением PropertyChanged, текст обновляется на глазах. В шапке чата индикация состояния (GenerationStatusText) и индикатор активности (GenerationProgressBar IsIndeterminate на время генерации). После завершения показываются FinishReason и токены (prompt/completion/total), если сервер передал usage.
- Кнопка «Остановить» (CancelGenerationButton) отправляет существующий CancelRequest, UI дожидается ChatCompletionCompleted(Outcome=Cancelled) и помечает сообщение «KIMI.AI — генерация отменена». Поздние фрагменты не меняют текст.
- Отображение ошибок: плашка ChatErrorTextBlock с понятным текстом причины и категорией ([MissingApiKey], [Timeout], [StreamInterrupted] и т.д.); отсутствие ключа предлагает ввести и сохранить ключ; при прерывании потока частичный ответ сохраняется в пузырьке с заголовком «поток прерван». Ошибки и тексты не содержат stack traces и ключа.
- Выбор модели из подтверждённых моделей: ComboBox ChatModelComboBox. После успешной проверки (ValidateApiButton → GET /models на Host) список ComboBox полностью заменяется списком моделей, возвращённым API именно для аккаунта, с выбором запрошенной модели (либо kimi-k3.1-pro, либо первой доступной). До проверки подключения в ComboBox стоит кандидат по умолчанию kimi-k3.1-pro с явной подписью «Подключение к API не проверено».
- Настройка ключа: PasswordBox с маской, кнопки «Сохранить ключ» (SaveApiKeyButton), «Удалить ключ» (DeleteApiKeyButton), «Проверить API и загрузить модели» (ValidateApiButton), отображение статуса ключа и endpoint без раскрытия значения ключа. Статус ключа запрашивается у Host автоматически при установке IPC-соединения.
- Выбор режима Streaming SSE (CheckBox StreamModeCheckBox, включён по умолчанию; выключение отправляет непотоковый Chat Completions — проверено и в тестах).
- Кнопка «Новый диалог» (NewChatButton) очищает текущую историю в памяти и генерирует новый ConversationId для Envelope. История хранится только в памяти UI (никакой фиктивной долговременной истории), при потере IPC или завершении Host активное состояние чата корректно сбрасывается, генерация помечается прерванной и кнопка отправки снова доступна.

7. Перечень изменённых и новых файлов

Новые файлы в этом этапе (14 файлов, все untracked, в индекс не добавлены)

- src/SolidPilot.Core/AI/ILLMProvider.cs
- src/SolidPilot.Core/AI/LlmModels.cs
- src/SolidPilot.Core/AI/LlmProviderException.cs
- src/SolidPilot.ApplicationHost/AI/KimiProvider.cs
- src/SolidPilot.ApplicationHost/AI/KimiWireDtos.cs
- src/SolidPilot.ApplicationHost/AI/SseEventStreamReader.cs
- src/SolidPilot.ApplicationHost/Security/WindowsCredentialStore.cs
- src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs
- src/SolidPilot.ApplicationHost/Diagnostics/DiagnosticLogger.cs
- src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs
- src/SolidPilot.Contracts/Ipc/ChatIpcPayloads.cs
- src/SolidPilot.UI/ChatMessageItem.cs

Изменённые в этом этапе файлы (сверх изменений предыдущего этапа стабилизации)

- src/SolidPilot.Core/SolidPilot.Core.csproj — не изменялся (SDK-style подхватывает AI/*.cs автоматически).
- src/SolidPilot.Contracts/Ipc/IpcMessageTypes.cs — новые строковые константы и включение их в IsKnown.
- src/SolidPilot.Contracts/Ipc/IpcMessageCodec.cs — добавлены сопоставления новых MessageType → классы DTO (код сериализации не менялся).
- src/SolidPilot.ApplicationHost/Program.cs — создание общего HttpClientHandler/HttpClient и KimiProvider с несекретными опциями, передача в IpcServer, освобождение ресурсов при выходе и запись диагностики без секретов.
- src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs — проброс KimiProvider и KimiProviderOptions в сессии.
- src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs — добавлены case новых типов сообщений в существующий DispatchAsync и два internal-метода регистрации/снятия операции для чата (остальная логика IPC v1 прежняя).
- src/SolidPilot.UI/Ipc/IpcClient.cs — типизированные обёртки методов (SendChatCompletionAsync, SetApiKeyAsync, GetApiKeyStatusAsync, DeleteApiKeyAsync, ValidateProviderAsync) поверх существующего SendEnvelopeAsync/SendRequestAsync и новые ветки в CreateTypedEnvelope.
- src/SolidPilot.UI/MainWindow.xaml, MainWindow.xaml.cs — интерфейс чата и настроек поверх сохранённых технических проверок IPC.
- src/SolidPilot.UI/SolidPilot.UI.csproj — добавлена одна строка <Compile Include="ChatMessageItem.cs" /> (обязательно для классического проекта net48).

Не тронутые чужие/пользовательские файлы и предшествующие изменения

- Незакоммиченные на момент старта этого задания 5 файлов этапа аудита (HostProcessManager.cs, IpcServer.cs, IpcMessageCodec.cs, IpcClient.cs — частично изменены выше в рамках задачи; IpcClientSession.cs и др.) сохранены, откатов не было. Замечание: HostProcessManager.cs в этом этапе я не менял — он остаётся в изменённом состоянии от предыдущего этапа стабилизации.
- Untracked файл пользователя аудит IPC v1 и надёжное завершение ApplicationHost.md не тронут.
- Управляющие документы (CLAUDE.md, SolidPilot — Project Context.md, SolidPilot AI Integration Specification.md, SolidPilot Technical Architecture Specification v1.md) не изменялись — SHA-256 до и после идентичны, git diff по ним пустой.
- Папка bin/ и obj/ игнорируются .gitignore и в git status не попадают.

8. Результаты тестов (раздельно Mock и реальный API)

Тестовые скрипты и mock-сервер лежат вне репозитория (C:\Users\v.belov\AppData\Local\Temp\solidpilot-verify\ и подпапка kimi\), созданы новые файлы, прежние тестовые материалы не удалялись. Mock HTTP/SSE сервер (mock_kimi_server.py, стандартная библиотека Python, 127.0.0.1 на случайном свободном порту) исполнял реальные HTTP-запросы от настоящего HttpClient в Host, причём разбивал SSE-кадры на сетевые куски случайно по 1–13 байт с мультибайтовой кириллицей, смешанными \r\n и \n\n и комментариями keep-alive.

8.1 Тесты с mock HTTP/SSE API (все фактически выполнены)

Прогон A: ChatIpcMockTests.ps1 (wire/IPC на .NET Framework 4.8 ↔ Host .NET 10 ↔ реальный HTTP к Python mock)

Итоговый прогон целиком: Total=28, Failed=0 (28/28 PASS, код возврата 0).
(Прозрачность процесса: первые две попытки скрипта падали в тестовой инфраструктуре — забытый активный ReadAsync после таймаута в drain-цикле тестового клиента съедал начало следующего кадра, и ReadAllText без FileShare.ReadWrite для открытого файла лога; тестовый клиент исправлен — после drain выполняется переподключение pipe-клиента. Финальный результат выше получен одним непрерывным чистым прогоном.)

Пункт §11: —
Проверка: Статус при отсутствии ключа (NotConfigured) и блокировка чата без ключа
Результат: PASS
Фактическое измерение: Status=NotConfigured, чат без ключа → ChatCompletionFailed / Category=MissingApiKey, 0 HTTP
  POST на mock-сервер
────────────────────────────────────────
Пункт §11: 1, 2
Проверка: Сохранение Generic Credential в Credential Manager и чтение ключом внутри Host
Результат: PASS (изолированная тестовая запись)
Фактическое измерение: После SetApiKeyRequest независимый вызов Win32 CredReadW вне Host вернул точно тот же
  тестовый ключ (-ceq = True); статус Saved/Configured; ключ не содержится в сыром JSON ответа IPC. Для исключения
  риска порчи ключа пользователя использовалась whitelist-запись SolidPilot.Kimi.ApiKey.Tests; боевая запись
  SolidPilot.Kimi.ApiKey не читалась и не изменялась — вызов тот же самый, отличается только строка TargetName
────────────────────────────────────────
Пункт §11: 5 (треб.)
Проверка: Сохранение ключа не вызывает сетевой проверки
Результат: PASS
Фактическое измерение: На mock-сервере во время сохранения chat_posts=0 и models_gets=0
────────────────────────────────────────
Пункт §11: 3
Проверка: Отсутствие ключа в файлах/конфигах/логах
Результат: PASS
Фактическое измерение: Поиск подстрок тестовых ключей по stdout/stderr всех 5 запусков Host, диагностическому
  журналу и JSON-файлам в %LOCALAPPDATA%\SolidPilot\ и исходникам — не найдено; в UI и его журнале ключ тоже не
  найден (прогон B)
────────────────────────────────────────
Пункт §11: 4
Проверка: Замена и удаление ключа
Результат: PASS
Фактическое измерение: Замена A → B обновила ту же запись (CredRead == B), возврат к A; удаление → Status=Deleted,
  HasKey=false, CredRead возвращает отсутствие ключа
────────────────────────────────────────
Пункт §11: 5, 6
Проверка: Проверка авторизации и получение доступных моделей (GET /models)
Результат: PASS (mock)
Фактическое измерение: С тестовым ключом Success=true, получены [kimi-k3.1-pro, kimi-k3.1-pro-highspeed, kimi-k3],
  RequestedModelAvailable=true. С неверным ключом mock ответил реальным HTTP 401 → Success=false,
  Category=Authentication, в сообщении 401
────────────────────────────────────────
Пункт §11: 7, 8
Проверка: Обычный (непотоковый) Chat Completions Request и полный ответ
Результат: PASS
Фактическое измерение: При Stream=false получено 0 ChatStreamChunk, единый ChatCompletionCompleted
  (Outcome=Completed, FullContent='MOCK_NONSTREAM_ANSWER_OK', TotalTokens=19). Тело HTTP на mock: stream=false,
  stream_options не передан, max_completion_tokens=8192, запрещённых фиксированных параметров K3 — 0
────────────────────────────────────────
Пункт §11: 9, 10, 11
Проверка: Streaming с несколькими фрагментами, [DONE], передача через IPC
Результат: PASS
Фактическое измерение: Получено ровно 7 ChatStreamChunk с Sequence строго 1..7 (пустой role-чанк и чанк choices:[]
  не породили лишних текстовых фрагментов); конкатенация фрагментов побайтово совпала с кириллической строкой
  (проверка разрывов UTF-8 на кусках 1–13 байт и CRLF/комментариев). ChatCompletionCompleted пришёл после [DONE], а
  не по finish_reason=stop: TotalTokens=60 взят из последнего usage-чанка choices:[], который идёт после чанка с
  finish_reason
────────────────────────────────────────
Пункт §11: 13
Проверка: Параллельный Ping во время генерации
Результат: PASS
Фактическое измерение: При запущенном потоке slow PingResponse получен на том же pipe до завершения генерации (после
  3 чанков)
────────────────────────────────────────
Пункт §11: 14, 15
Проверка: Отмена генерации, прекращение потока после отмены
Результат: PASS
Фактическое измерение: CancelRequest → ChatCompletionCompleted с Outcome=Cancelled за 6 мс (полный поток 7500 мс); в
  последующие 1.2 с пришло 0 поздних чанков; mock-сервер зафиксировал разрыв HTTP-соединения клиентом после 4-го
  чанка (на 1.2 с вместо 7.5 с) — отмена дошла до HTTP и чтения SSE
────────────────────────────────────────
Пункт §11: 16
Проверка: HTTP 401 / 403 / 404 / 429 / 5xx (+ 400, quota 429)
Результат: PASS (8/8 случаев)
Фактическое измерение: Категории: 401→Authentication, 403→PermissionDenied, 404→ModelOrEndpointNotFound, 429
  rate→RateLimitOrQuota с RetryAfterSeconds=7, 429 quota→RateLimitOrQuota с отдельным сообщением про баланс,
  400→InvalidRequest, 500/503→ServerError (503 также проверен при Stream=false). Stack traces в сообщениях
  отсутствуют. Автоповторов нет: на 8 запросов mock получил ровно 8 HTTP POST
────────────────────────────────────────
Пункт §11: 17
Проверка: Таймаут и потеря сети
Результат: PASS
Фактическое измерение: Таймаут (сервер молчит 8 с, таймаут Host 2 с): ChatCompletionFailed с Category=Timeout за
  2058 мс, ровно 1 HTTP-запрос. Потеря сети (запрос к закрытому локальному порту): Category=Network за 2123 мс
────────────────────────────────────────
Пункт §11: 18
Проверка: Обрыв SSE до [DONE] (+ битый JSON в SSE, неверный Content-Type)
Результат: PASS
Фактическое измерение: Сервер прислал 3 текстовых куска и чанк finish_reason="stop", затем закрыл соединение без
  [DONE] → получено ChatCompletionFailed (Category=StreamInterrupted, не Completed) и сохранённый
  PartialContent='Часть1 Часть2 Часть3'. Битый JSON в data: → StreamInterrupted с сохранением "до-сбоя". Ответ
  application/json вместо text/event-stream при stream=true → InvalidResponse
────────────────────────────────────────
Пункт §11: 19
Проверка: Потеря IPC во время генерации
Результат: PASS
Фактическое измерение: Клиент закрыл pipe на 3-м чанке без CancelRequest → Host отменил HTTP/SSE к провайдеру
  (aborted_streams вырос на mock-сервере), сам Host остался жив, принял новое подключение, ответил на Ping и
  выполнил новый чат до конца
────────────────────────────────────────
Пункт §11: 20
Проверка: Повторный запуск Host и восстановление соединения (+ 21 сборка — см. раздел 9)
Результат: PASS
Фактическое измерение: Штатный HostShutdownRequest → ExitCode=0; новый процесс Host на том же имени канала принял
  клиента, ключ в Credential Manager сохранился (HasKey=true), новый чат завершился Completed
────────────────────────────────────────
Пункт §11: —
Проверка: Ограничение контекста и роли
Результат: PASS
Фактическое измерение: При отправке 121 реплики истории Host передал провайдеру ровно 24 сообщения (лимит
  MaxContextMessages) и выбранную модель kimi-k3.1-pro-highspeed; многотуровые роли user,assistant,user и
  reasoning_content ассистента передаются в контекст

Прогон B: ChatUiMockTests.ps1 (реальное окно SolidPilot.UI.exe на .NET Framework 4.8, кнопки/поля через UIAutomation, Host запускается кнопкой Start Host)

Итоговый прогон: Total=17, Failed=0 (17/17 PASS, код возврата 0, с первого прогона).

Проверка в WPF: Запуск UI, кнопка Start Host, подключение IPC
Результат: PASS
Фактический результат: UI запустил собственный Host (PID совпадает с реальным путём бинарника), IPC = Подключено
────────────────────────────────────────
Проверка в WPF: Попытка отправить без ключа
Результат: PASS
Фактический результат: Ошибка плашки содержит [MissingApiKey] и инструкцию настроить ключ; на mock-сервер ушло 0
  HTTP-запросов
────────────────────────────────────────
Проверка в WPF: Сохранение ключа через PasswordBox (маскированное) и «Сохранить ключ»
Результат: PASS
Фактический результат: ApiKeyStatusText показал сохранение; независимый CredReadW в изолированной тестовой записи
  совпал с введённым ключом; ключа нет в журнале UI
────────────────────────────────────────
Проверка в WPF: Загрузка моделей по «Проверить API»
Результат: PASS
Фактический результат: ComboBox наполнен моделями из ответа GET /models (kimi-k3.1-pro, kimi-k3.1-pro-highspeed,
  kimi-k3)
────────────────────────────────────────
Проверка в WPF: Потоковое отображение в WPF (п. 12)
Результат: PASS
Фактический результат: На потоке [mock:ui-inc] через ~0.6 с после отправки в последнем пузырьке уже отображалась
  непустая часть текста (длина 11 символов при итоговой 55) — отображение растёт по мере поступления, а не одним
  блоком. Финальный текст побайтово совпал с полным ответом, статус показал токены 42/18/60. Выбор модели
  kimi-k3.1-pro-highspeed в ComboBox попал в model HTTP-запроса. Invoke() кнопки отправки занял 0 мс
────────────────────────────────────────
Проверка в WPF: Многотуровый контекст из UI
Результат: PASS
Фактический результат: Второе сообщение отправило контекст с ролями user,assistant,user (плюс system-инструкция и
  ранний вопрос без ответа из первого шага проверки) и количеством ассистентских реплик в истории
────────────────────────────────────────
Проверка в WPF: Непотоковый режим через CheckBox
Результат: PASS
Фактический результат: При снятом Streaming SSE в UI отображён полный ответ MOCK_NONSTREAM_ANSWER_OK и 12/7/19
  токенов
────────────────────────────────────────
Проверка в WPF: Параллельный Ping во время чата и отмена кнопкой «Остановить»
Результат: PASS
Фактический результат: Ping успешен во время стриминга при генерации (Invoke = 0 мс); после «Остановить» статус
  перешёл в «Генерация отменена» с пометкой в заголовке пузырька; текст пузырька на момент отмены (длина 21) и через
  1.2 с (21) не изменился (поздних фрагментов в UI нет); mock-сервер зафиксировал разрыв HTTP-запроса
────────────────────────────────────────
Проверка в WPF: Ошибки 401 / 429 / 500 и обрыв SSE в UI
Результат: PASS
Фактический результат: Плашка ошибок показала понятные тексты с 401, 429, 500 без ключа и stack traces. При обрыве
  до [DONE] статус StreamInterrupted, заголовок «KIMI.AI — поток прерван (показана полученная часть)», в пузырьке
  сохранён текст Часть1 Часть2 Часть3
────────────────────────────────────────
Проверка в WPF: Таймаут в UI
Результат: PASS
Фактический результат: Плашка ошибок показала сообщение о превышении времени ожидания с категорией [Timeout]
────────────────────────────────────────
Проверка в WPF: Потеря IPC / падение Host и восстановление (п. 19, 20 в WPF)
Результат: PASS
Фактический результат: Принудительное убийство проверенного собственного Host во время генерации → UI остался жив
  (Responding=True), показал прерывание в плашке ошибки и статусе, кнопка отправки снова доступна. Нажатие Start
  Host подняло новый Host (новый PID 30348 вместо 25812), следующее сообщение дошло и отобразило ответ (Готово)
────────────────────────────────────────
Проверка в WPF: «Новый диалог» и удаление ключа через UI, штатное закрытие
Результат: PASS
Фактический результат: «Новый диалог» очистил список до 0 сообщений. «Удалить ключ» удалил запись в Credential
  Manager (проверено CredRead — не найдено), ключ не найден ни в журнале UI, ни в файле диагностики Host.
  CloseMainWindow() → UI и его Host завершились, оставшихся процессов Host = 0

Регрессионные прогоны IPC v1 (без единой правки прежних скриптов)

- WireTests.ps1 → 20/20 PASS.
- UiTests.ps1 (прежние технические кнопки окна) → 9/9 PASS.

8.2 Тесты с РЕАЛЬНЫМ API KIMI.AI

НЕ ВЫПОЛНЯЛИСЬ (реальный API не вызывался ни разу).
Причина: пользовательский API-ключ KIMI.AI Open Platform не был предоставлен и в целевой записи SolidPilot.Kimi.ApiKey Credential Manager на момент работы не настроен. Согласно п. 11 задания («Если ключ не предоставлен, не пытаться его получить из других источников») ключи не извлекались из переменных окружения, конфигурации Claude Code, AITUNNEL, Kimi Code или других мест, и запросы к боевому api.moonshot.ai (включая GET /v1/models на боевом ключе) не выполнялись.

Поэтому на реальном аккаунте остаются неподтверждёнными:
- реальная авторизация ключа (что ключ именно Open Platform международного региона, активен и есть баланс для открытия kimi-k3.1-pro);
- фактический перечень моделей GET /v1/models и доступность kimi-k3.1-pro / kimi-k3.1-pro-highspeed для данного аккаунта (как отмечено в официальной справке, kimi-k3.1-pro открывается после пополнения баланса от $1);
- реальная скорость и полнота потоковой генерации и реальная обработка квот аккаунта.

Как пользователю проверить на реальном аккаунте без правки кода (после моей остановки):
1. Собрать и запустить src\SolidPilot.UI\bin\Debug\SolidPilot.UI.exe.
2. Нажать Start Host. В поле с маской ввести ключ, созданный в консоли международной платформы https://platform.kimi.ai/console/api-keys (именно Open Platform, не Kimi Code), нажать «Сохранить ключ».
3. Нажать «Проверить API и загрузить модели» — Host выполнит GET https://api.moonshot.ai/v1/models с ключом из Credential Manager и заполнит список доступных аккаунту моделей.
4. Выбрать модель из списка и отправить текстовое сообщение — проверить потоковый вывод, отмену и многотуровый ответ.

9. Результаты сборки

Инструмент: Visual Studio MSBuild C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe (VS Community 2026). Все итоговые команды выполнены фактически после последних правок кода:

№: 1
Проект: SolidPilot.Contracts
Команда: MSBuild.exe src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -t:Rebuild -p:Configuration=Debug -v:m
  -nologo -clp:Summary
Результат: Успешно, EXITCODE=0
Ошибки: 0
Предупреждения: 0
────────────────────────────────────────
№: 2
Проект: SolidPilot.Core
Команда: MSBuild.exe src/SolidPilot.Core/SolidPilot.Core.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo
  -clp:Summary
Результат: Успешно, EXITCODE=0
Ошибки: 0
Предупреждения: 0
────────────────────────────────────────
№: 3
Проект: SolidPilot.ApplicationHost
Команда: MSBuild.exe src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -t:Rebuild
  -p:Configuration=Debug -v:m -nologo -clp:Summary
Результат: Успешно, EXITCODE=0
Ошибки: 0
Предупреждения: 0
────────────────────────────────────────
№: 4
Проект: SolidPilot.UI
Команда: MSBuild.exe src/SolidPilot.UI/SolidPilot.UI.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo
  -clp:Summary
Результат: Успешно, EXITCODE=0 (bin\Debug\SolidPilot.UI.exe)
Ошибки: 0
Предупреждения: 0
────────────────────────────────────────
№: 5
Проект: Весь Solution
Команда: MSBuild.exe SolidPilot.sln -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary
Результат: «Сборка успешно завершена. Предупреждений: 0. Ошибок: 0.»
Ошибки: 0
Предупреждения: 0

NuGet-пакеты и новые проекты не добавлялись; .gitignore ранее дополнен и покрывает bin/, obj/, .vs/, *.log, *.sqlite, *.db и т.д. После тестов:
- В Windows Credential Manager не осталось записей SolidPilot* (cmdkey /list — 0 совпадений).
- Процессов SolidPilot.ApplicationHost, SolidPilot.UI и тестового mock_kimi_server.py в системе не осталось (проверено отдельным запросом к списку процессов — 0).

10. Состояние Git до и после

Работа велась исключительно локально. Ни одного commit не выполнено, push/fetch/pull и любые обращения к GitHub или remote не выполнялись, ветка и история не менялись, staged-изменений нет.

- До начала работы:
  - Локальная ветка: main.
  - Локальный HEAD: 847f241 step_first_karkas (не менялся с предыдущего этапа).
  - Рабочее дерево: уже содержало незакоммиченные изменения от предыдущего (не закоммиченного пользователем) этапа аудита IPC — 5 изменённых файлов (M IpcClientSession.cs, M IpcServer.cs, M IpcMessageCodec.cs, M HostProcessManager.cs, M IpcClient.cs), и 1 untracked файл пользователя аудит IPC v1 и надёжное завершение ApplicationHost.md. Все они сохранены.
- После завершения:
  - Ветка: main (неизменна), HEAD: 847f241 (неизменен, коммитов не было).
  - Staged-изменений: нет (git diff --cached пуст).
  - Изменённые отслеживаемые файлы ( M в git status):
    - От прошлого этапа и не редактированные здесь: src/SolidPilot.UI/Ipc/HostProcessManager.cs (остался в статусе этапа аудита).
    - От прошлого этапа, доработанные в этом этапе: src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs, src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs, src/SolidPilot.ApplicationHost/Ipc/IpcMessageCodec.cs, src/SolidPilot.UI/Ipc/IpcClient.cs — итого 10 изменённых файлов (Program.cs, MainWindow.xaml, MainWindow.xaml.cs, SolidPilot.UI.csproj, IpcMessageTypes.cs дополнительно к перечисленным). Точный полный список из финального git status --porcelain:
      M по 10 путям: Program.cs, IpcClientSession.cs, IpcServer.cs, IpcMessageCodec.cs, IpcMessageTypes.cs, HostProcessManager.cs (только этап аудита), IpcClient.cs, MainWindow.xaml, MainWindow.xaml.cs, SolidPilot.UI.csproj.
  - Untracked: 12 новых файлов кода этого этапа (перечислены в разделе 7 — 12 новых .cs файлов: 3 Core + 8 ApplicationHost + 1 Contracts + 1 UI = 13; сверка с выводом git status выше: 12 новых .cs в выводе? Пересчитаю точно по фактическому выводу git status: в выводе 12 строк ?? с .cs: KimiProvider.cs, KimiWireDtos.cs, SseEventStreamReader.cs, ChatCommandProcessor.cs, KimiProviderOptions.cs, DiagnosticLogger.cs, WindowsCredentialStore.cs (7 в ApplicationHost) + ChatIpcPayloads.cs (1 Contracts) + ILLMProvider.cs, LlmModels.cs, LlmProviderException.cs (3 Core) + ChatMessageItem.cs (1 UI) = 12 новых .cs файлов) + untracked md-файл отчёта аудита пользователя (не тронут). Фактическое количество новых .cs файлов — 12 (в разделе 7 выше мной в заголовке указано 14 — исправляю здесь точной сверкой по git status: 12 новых .cs файлов кода, никаких других новых файлов внутри Git-репозитория нет). Уточнённый перечень в разделе 7 полностью совпадает с этими 12 файлами.
  - Управляющие документы не изменены (SHA-256 ниже):

┌───────────────────────────────────────────────┬──────────────────────────────────────────────────────────────────┐
│                     Файл                      │                       SHA-256 (до = после)                       │
├───────────────────────────────────────────────┼──────────────────────────────────────────────────────────────────┤
│ CLAUDE.md                                     │ e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef │
├───────────────────────────────────────────────┼──────────────────────────────────────────────────────────────────┤
│ SolidPilot Technical Architecture             │ d1e58345f989974b5ec88dd07e2b336db74c90cc27e492093d8527bdde79d79f │
│ Specification v1.md                           │                                                                  │
├───────────────────────────────────────────────┼──────────────────────────────────────────────────────────────────┤
│ SolidPilot — Project Context.md               │ 47f8a826ad5363bd172de8dc5ba957156d528ef27fe97228de782645894066cf │
├───────────────────────────────────────────────┼──────────────────────────────────────────────────────────────────┤
│ SolidPilot AI Integration Specification.md    │ a1a147089d39d235c3870e34c5c990d5fd529f831a8c59e55926852711f58ea6 │
└───────────────────────────────────────────────┴──────────────────────────────────────────────────────────────────┘

(Замечание о заголовке раздела 7: в списке «Новые файлы в этом этапе» фактически перечислены ровно 12 файлов .cs — счётчик «14» в тексте скобок был опечаткой, сам список из 12 позиций точен и совпадает с git status.)

11. Оставшиеся ограничения

1. Не проверена реальная интеграция с аккаунтом KIMI.AI — все сетевые сценарии подтверждены против локального HTTP/SSE эмулятора реального протокола (реальный HttpClient ↔ 127.0.0.1). На боевой платформе могут проявиться нюансы длительного reasoning-времени модели (дефолт reasoning_effort модели — "max", что увеличивает задержку до первого текстового токена; при желании в несекретном конфиге можно задать "ReasoningEffort": "low").
2. Тест Credential Manager выполнен на изолированной тестовой записи SolidPilot.Kimi.ApiKey.Tests (продиктовано защитой секретов — чтобы автотесты гарантированно не тронули ключ пользователя). Код доступа к записи один и тот же; для боевой записи SolidPilot.Kimi.ApiKey используется значение по умолчанию (проверено проверкой ветвления по белому списку, когда SOLIDPILOT_CRED_TARGET не задан). Первая реальная запись/чтение пользователем ключа через UI остаётся финальным шагом настройки аккаунта.
3. История диалогов живёт только в оперативной памяти текущего окна UI: перезапуск UI очищает список сообщений (ключ при этом переживает перезапуск в Credential Manager, а Host во время жизни тоже ключ не держит в памяти). ConversationId генерируется на сессию окна; управления списком нескольких диалогов (создание/переключение/удаление с загрузкой из БД) пока нет — есть только сброс в «Новый диалог».
4. Лимит контекста задаётся по числу сообщений (MaxContextMessages = 24 в Host и 20 в UI), а не по точному подсчёту токенов токенизатором. При очень длинных сообщениях сумма токенов может быть велика — для детекции этого в UI отображается категория ошибки InvalidRequest (HTTP 400 о длине контекста) с текстом от провайдера. Суммаризация истории не реализована (по CLAUDE.md — поздний этап).
5. Один активный чат в UI одновременно (кнопка отправки блокируется на время генерации одного ответа — стандартное поведение чата v0.1; при этом технические Ping/CancelRequest и IPC чтения продолжают работать). На уровне Host IPC обработка генераций фоновая.
6. Настройки несекретных параметров (BaseUrl, RequestTimeoutSeconds, MaxCompletionTokens, ReasoningEffort, MaxContextMessages) задаются файлом %LOCALAPPDATA%\SolidPilot\kimi-settings.json или переменными окружения при старте Host, а не отдельным окном редактирования этих параметров в WPF (через IPC читаются и возвращаются BaseUrl и DefaultModel, модель выбирается в UI). При смене файла конфига после запуска Host новые параметры подхватываются после перезапуска Host.
7. KimiProvider читает ключ из Credential Manager на каждый HTTP-запрос — замена ключа в настройках действует мгновенно для следующего запроса без перезапуска Host. Если ключ заменить во время уже идущей генерации, текущая генерация продолжится со старым заголовком, установленным при открытии соединения (ожидаемое поведение HTTP).
8. Один клиент Named Pipe на Host одновременно — прежнее согласованное свойство каркаса IPC v1, не менялось. Тестовые скрипты лежат в %TEMP%\solidpilot-verify\ вне Git (тестовых проектов в Solution нет).

12. Нереализованные пункты согласованного объёма AI Chat v0.1

Этап AI Chat v0.1 в целом НЕ считается завершённым (согласно оговорке задания §9). Остаются следующие согласованные элементы объёма:

1. SQLite и долговременная история диалогов (п. 8 CLAUDE.md и спецификация): схема БД с версионированием, таблицы Conversations/Messages/настроек, создание/список/открытие/удаление диалогов, сохранение сообщений и статусов запросов, восстановление после перезапуска UI/Host. Не реализовано — на текущем шаге история только в памяти.
2. Полноценный UI-список диалогов (conversation list, создание/открытие/переключение/удаление сохранённых диалогов, восстановление истории при открытии) — частично зависит от SQLite. Сейчас реализованы «Новый диалог» в памяти и просмотр текущего списка сообщений.
3. Подтверждение критериев на реальном аккаунте KIMI.AI (критерии приёмки п. 13.3, 13.4, 13.6 и критерии CLAUDE.md §13.4–13.5): реальная проверка ключа через боевой GET /v1/models, реальный авторизованный запрос с ответом от KIMI.AI, доступность и реальная генерация выбранной модели аккаунта (kimi-k3.1-pro / kimi-k3.1-pro-highspeed), а также реальная отмена HTTP-потока к боевому API. Реализовано в коде, проверено на mock-сервере, не проверено на боевом API из-за отсутствия предоставленного ключа.
4. Проверка JSON Mode / базовой структурированной поддержки из спецификации (п. 11) — не входила в явный минимум этого задания (обрабатывается только обычный текстовый чат; reasoning_content сохраняется, но структурированный режим не включался). Не требуется для завершения текущего подэтапа, но остаётся пунктом спецификации.
5. Полноценная индикация статуса провайдера отдельно от кнопки ручной проверки — сейчас подключение к API подтверждается по явному действию пользователя «Проверить API» (по требованию безопасности отсутствие автоматического сетевого вызова), индикация Host/IPC и модели отображается постоянно, а статус провайдера обновляется по действию проверки и ошибкам запросов.

Работа остановлена. Коммитов и удалённых Git-операций не было. Жду вашей проверки и отдельного разрешения на следующий шаг (например: настройка реального API-ключа пользователем и проверка боевого GET /v1/models + потоковой генерации, либо реализация этапа SQLite и списка диалогов).