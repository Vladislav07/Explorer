тоговый отчёт по §13

1. Фактическая архитектура нового механизма

Фиксированный лимит MaxContextMessages = 24 больше не применяется при выборе контекста ни в персистентном режиме (история из SQLite), ни в неперсистентном legacy-режиме. В обоих путях выбор выполняет единый бюджетный модуль. Свойство MaxContextMessages оставлено в KimiProviderOptions только для чтения старых JSON-файлов настроек без ошибки (комментарий legacy, в алгоритме отбора не вызывается — проверено grep по src/).

Разделение на 4 независимых компонента (как требовало задание):

1. Оценка токенов — ITokenEstimator (Core, заменяемый интерфейс) с явными свойствами:
   - MethodName, IsEstimated (true и у локальной, и у официальной API-оценки — официальная документация сама называет результат estimate);
   - IncludesMessageFormatOverhead — критично для защиты от двойного учёта служебного формата сообщений.
     Две реализации:
   - LocalConservativeTokenEstimator (Core, офлайн, детерминированная): консервативная оценка ceil(chars × 0.6) отдельно по Content и ReasoningContent; формат не включён (IncludesMessageFormatOverhead = false).
   - KimiTokenEstimator (ApplicationHost, официальный эндпоинт POST {BaseUrl}/tokenizers/estimate-token-count, задокументированный API KIMI): формат уже учтён сервером (IncludesMessageFormatOverhead = true), передаёт ReasoningContent у assistant-реплик, Bearer-ключ берётся из Windows Credential Manager только в момент запроса. В памяти кэшируется только пара (SHA-256 хэш тела, число токенов) (до 1024 записей FIFO) — тексты промптов в кэше не хранятся.
2. Модель параметров бюджета — ContextBudgetRequest (Core): Model, IsModelKnown, ModelContextLimitTokens (long?), LimitSource, LimitStatus, MaxCompletionTokens (фактически передаваемый в LlmCompletionRequest резерв генерации), SafetyReserveTokens (настраиваемый резерв безопасности, по умолчанию 1024), настройки формата (FormatOverheadBaseTokens = 16, FormatOverheadPerMessageTokens = 6 — используются только если оценщик не включает формат), PreservePairs = true, SystemPrompt, NewUserMessage, History (список с ролями, текстом, ReasoningContent, статусом и Sequence).
3. Алгоритм отбора — ContextBudgetManager (Core, детерминированный, не знает про HTTP, SQLite, IPC или KimiProvider): BuildContextAsync(request, estimator, ct). Для лимита модели в ApplicationHost отвечает отдельный ModelContextLimitResolver.
4. Результат с диагностикой — ContextBudgetResult / ContextBudgetDiagnostics (Core): SelectedMessages (уже готовый List<LlmMessage> для провайдера) либо ErrorCode + безопасное ErrorMessage, плюс полный набор диагностических полей и компактный ToSummaryString() (~170 символов, без текста промптов и секретов).

Интеграция в чат (ChatCommandProcessor.RunChatAsync):
- При PersistToHistory=true после прежнего атомарного BeginTurnAsync история читается из SQLite методом GetCompletedHistoryForContextAsync без LIMIT (строка нового вопроса исключается из истории по Id и передаётся в NewUserMessage). Статусы передаются в бюджет как есть — фильтрация не-Completed выполняется в алгоритме и перепроверяется тестами.
- Ошибки бюджета возвращаются как ChatCompletionFailed с Category равным коду ошибки бюджета до HTTP-вызова к модели. Уже созданная строка ассистента в SQLite финализируется через FailAssistantAsync (не остаётся «вечной» Pending/Streaming), в Messages.ErrorCategory записывается код ошибки бюджета. Блок бюджета очищает регистрацию операции и CancellationTokenSource в finally при раннем выходе.
- На каждый расчёт пишется строка [ContextBudget] OK ... / REJECT ... в stdout Host (попадает в техжурнал UI) и в DiagnosticLogger (только числа/коды/имена моделей и методов, без текста сообщений).

2. Перечень созданных и изменённых файлов

Созданы (6 файлов, untracked, не закоммичены):
- src/SolidPilot.Core/Context/ITokenEstimator.cs
- src/SolidPilot.Core/Context/LocalConservativeTokenEstimator.cs
- src/SolidPilot.Core/Context/ContextBudgetModels.cs (коды ошибок, модели запроса/результата, диагностика, ToSummaryString())
- src/SolidPilot.Core/Context/ContextBudgetManager.cs
- src/SolidPilot.ApplicationHost/Context/ModelContextLimitResolver.cs
- src/SolidPilot.ApplicationHost/Context/KimiTokenEstimator.cs

Изменены (8 файлов, суммарно по git diff +286 / −113 строк):
- src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs (+221 / −75)
- src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs (+36 / −3)
- src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs (+6 / −2 — только проброс опциональных параметров конструктора)
- src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs (+10 / −2 — только проброс опциональных параметров конструктора)
- src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceService.cs (+5 / −21)
- src/SolidPilot.ApplicationHost/Persistence/SqliteMessageRepository.cs (+3 / −8)
- src/SolidPilot.ApplicationHost/Program.cs (+4 / −1 — создание ModelContextLimitResolver и KimiTokenEstimator на общем HttpClient процесса)
- src/SolidPilot.Core/Conversations/IMessageRepository.cs (+1 / −1)

Намеренно НЕ изменены: SolidPilot.Contracts (все DTO, Envelope, framing, ProtocolVersion = 1, сериализатор DataContractJsonSerializer), SolidPilot.UI, все 4 .csproj, SolidPilot.sln, KimiProvider.cs и его HTTP/SSE-логика, DDL/схема SQLite (user_version = 1), состав из 4 проектов и их TFM (net48, netstandard2.0, два net10.0). Пятый проект и новые NuGet-пакеты не добавлялись. Новые .cs легли в SDK-style проекты (Core и ApplicationHost), поэтому правка .csproj не потребовалась.

Тестовые файлы (вне репозитория и вне Git, в %TEMP%\solidpilot-verify\):
- token-tests/runner/ (Runner.csproj, Program.cs) — внешний C# раннер 21 детерминированного unit-теста на ссылки на собранные DLL проекта.
- token-tests/mock_token_server.py — копия mock-сервера с POST .../tokenizers/estimate-token-count (проверка Bearer, инъекция ошибки 500 по маркеру [mock:est-fail], учёт reasoning_content и формата, статистика estimate_calls) и моделью kimi-mock-zero-limit (context_length: 0).
- token-tests/TokenBudgetWireTests.ps1 — 12 интеграционных проверок Host по Named Pipes с изолированной БД и изолированной записью SolidPilot.Kimi.ApiKey.Tests (удаляется в конце).
- kimi/ChatIpcMockTests.TokenBudget.ps1 и sqlite/SqliteWireTests.TokenBudget.ps1 — новые копии рядом с оригиналами, отличающиеся ровно одним утверждением про старый лимит 24. Оригиналы ChatIpcMockTests.ps1 и SqliteWireTests.ps1 не менялись.

3. Принцип определения лимита модели

Лимит задаётся строго по точному идентификатору модели (сравнение Ordinal, никаких префиксов и наследования лимита одной модели другой). ModelContextLimitResolver.Resolve(modelId) перебирает источники в порядке приоритета и фиксирует LimitSource и LimitStatus:

1. Явное переопределение через env SOLIDPILOT_MODEL_CONTEXT_LIMITS (JSON-объект {modelId: tokens}) → ExplicitOverride (Limit = null при значении ≤ 0 → MissingContextLimit).
2. Несекретный файл настроек ModelContextLimits в kimi-settings.json → ConfiguredExplicit.
3. Ответ KIMI API GET /models (context_length), полученный при успешной проверке подключения ValidateConnectionAsync и закэшированный на текущий процесс по точному ID модели → VerifiedByApi (источник "KIMI API GET /models (context_length)").
4. Встроенная таблица официально задокументированных точных ID (источник https://platform.kimi.ai/docs/pricing/chat.md, DocumentedOfficial):
   - kimi-k3.1-pro, kimi-k3.1-pro-highspeed, kimi-k3 → 1 048 576 токенов;
   - kimi-k2.7-code, kimi-k2.7-code-highspeed, kimi-k2.6 → 262 144 токена (в документации помечены deprecated, лимит приведён для них отдельно и ни на кого не распространяется).

Разделение ошибок лимита/модели:
- Модель неизвестна нигде (ни в таблице, ни в /models с положительным context_length, ни в явных конфигах) → IsModelKnown = false → UnknownModel.
- Модель известна (например, вернулась из /models, но с context_length: 0, или точный ID есть в официальном enum, но лимит неизвестен, или задан явный override ≤ 0) → IsModelKnown = true, ContextLimitTokens = null → MissingContextLimit. Выдуманный лимит никогда не подставляется.

Единая формула бюджета ввода (резерв безопасности и генерации вычитаются ровно один раз):
AvailableInputTokens = ModelContextLimitTokens - MaxCompletionTokens - SafetyReserveTokens
Резерв безопасности по умолчанию — 1024 токена (TokenSafetyReserveTokens в настройках или SOLIDPILOT_TOKEN_SAFETY_RESERVE); MaxCompletionTokens передаётся тот самый, который реально уходит в запрос к KIMI. Формат API учитывается ровно один раз через флаг IncludesMessageFormatOverhead оценщика.

4. Используемый метод оценки токенов и его ограничения

Проверена официальная документация KIMI Platform: существует эндпоинт POST /v1/tokenizers/estimate-token-count (https://platform.kimi.ai/docs/api/estimate.md), принимающий {model, messages} и возвращающий {"data":{"total_tokens": N}}. Официальный enum моделей эндпоинта: kimi-k3.1-pro, kimi-k3.1-pro-highspeed, kimi-k3, kimi-k2.7-code, kimi-k2.7-code-highspeed, kimi-k2.6 (например, kimi-k3.2-flash в списке эндпоинта нет — поддержка проверяется по точному ID, а не по догадке).

Режимы TokenEstimationMode (по умолчанию "Auto", env SOLIDPILOT_TOKEN_ESTIMATOR_MODE):
- Local — всегда LocalConservativeTokenEstimator (ceil(0.6 × chars) по Content и ReasoningContent + оверхед формата 16 + 6 на сообщение, так как локальный оценщик формат не включает). Все значения IsEstimated = true — это оценка, а не точный подсчёт токенизатора модели.
- Remote (строгий) — только KimiTokenEstimator (официальный эндпоинт). При сетевой ошибке, HTTP 401/5xx или кривом ответе → TokenEstimationFailed до вызова чата, без скрытого перехода на локальную оценку.
- Auto (по умолчанию) — использует официальный эндпоинт, если точная модель есть в OfficialEstimateModels и ключ API присутствует; иначе сразу берёт локальный оценщик. Если официальный запрос упал с ошибкой оценки — весь расчёт бюджета пересчитывается заново целиком локальным оценщиком (в одной системе единиц, без смешивания значений разных оценщиков), с записью в лог Remote token estimator failed; recomputing budget with LocalConservativeEstimateV1 и итоговым mth=LocalConservativeEstimateV1 в диагностике.

ReasoningContent учитывается и при локальной оценке, и в запросе к официальному эндпоинту (включается в DTO сообщения ассистента). Совместимость reasoning_content обеспечивается его сохранением только для Completed assistant-реплик и передачей в историю K3 (для Preserved Thinking).

Ограничения метода оценки:
- Локальный оценщик — эвристическая консервативная аппроксимация, не BPE-токенизатор конкретной модели. Для текста с высокой плотностью символов на токен (длинные URL, идентификаторы, CJK) реальное число токенов может отличаться — резерв безопасности SafetyReserveTokens и консервативный коэффициент снижают, но не исключают этот риск.
- Официальный estimate-token-count сам возвращает оценку (IsEstimated = true), требует сетевого запроса и действующего API-ключа, поддерживает ограниченный список моделей и при переполнении истории требует повторных HTTP-вызовов при подборе (митируется in-memory хэш-кэшем до 1024 записей и тем, что estimate вызывается только до чат-запроса, а не во время стриминга).
- При офлайн-работе без ключа и без кэша context_length лимит берётся из явной конфигурации или документированной таблицы точных ID.

5. Алгоритм отбора сообщений

1. Предварительные проверки до оценки: !IsModelKnown → UnknownModel; ModelContextLimitTokens == null или <= 0 → MissingContextLimit; MaxCompletionTokens <= 0 или SafetyReserveTokens < 0 → ContextBuildError; AvailableInputTokens <= 0 → ContextBudgetExceeded. HTTP к модели не выполняется.
2. Фильтрация истории: остаются только сообщения с Status == "Completed" и ролью user или assistant. Pending, Streaming, Cancelled, Failed, Interrupted исключаются (считаются в ExcludedByStatusCount). Сортировка строго по Sequence по возрастанию (хронология). Записи в SQLite не читаются на изменение и не удаляются.
3. Обязательная часть: оцениваются SystemPrompt (отдельный system в начале, если задан) и NewUserMessage (user в конце). Полный обязательный список [system?] + [newUser] оценивается с учётом правила формата оценщика. Если total > AvailableInputTokens → NewMessageExceedsBudget (новое сообщение + системный промпт важнее любой истории и не обрезаются).
4. Построение атомарных единиц истории (BuildTurnUnits): каждая реплика user открывает новый unit; следующая assistant присоединяется к нему только если последний элемент текущего unit — user (целая пара [user, assistant]). Так пара никогда не разрезается и не превращается в «осиротевший» ответ без вопроса.
5. Отбор с конца: единицы перебираются от самой свежей к старейшей; кандидат = [system?] + накопленные_единицы_в_хронологическом_порядке + [newUser], полный список каждый раз меряется через оценщик. Если единица помещается (<= AvailableInputTokens) — включается; если не помещается целиком — break (переход к границе более старых ходов: отбор останавливается на непрерывном хвосте целых пар, нет ни «дыр» в середине истории, ни молчаливого обрезания текста большого сообщения).
6. Контроль инварианта и выдача: итоговый размер проверяется lastFittingEstimate <= AvailableInputTokens. Заполняются все поля диагностики (ModelContextLimitTokens, Model, TokenEstimationMethod, IsEstimated, SystemPromptTokens, NewUserMessageTokens, HistoryTokens, FormatOverheadTokens, MaxCompletionTokens как резерв генерации, SafetyReserveTokens, AvailableInputTokens, EstimatedTotalInputTokens, IncludedHistoryMessageCount, ExcludedHistoryMessageCount, ExcludedByStatusCount, ExcludedByBudgetCount, TotalRequestMessageCount).

6. Примеры расчёта бюджета

Пример А — локальный оценщик, большой бюджет (фактические цифры из прогона TokenBudgetWireTests.ps1):
- Модель m-large, лимит 6000 (ExplicitOverride), MaxCompletionTokens = 50, SafetyReserveTokens = 20.
- AvailableInputTokens = 6000 − 50 − 20 = 5930.
- Результат: sys=2; usr=15; hst=1806; ovh=184; avIn=5930; totIn=2007 → 2007 ≤ 5930, включено исторических сообщений 26, все не-Completed реплики исключены. Строка лога: [ContextBudget] OK m=m-large;lim=6000;lstat=ExplicitOverride;mth=LocalConservativeEstimateV1;est=True;sys=2;usr=15;hst=1806;ovh=184;genR=50;safR=20;avIn=5930;totIn=2007;inc=26;exc=0;exSt=0;exBg=0.

Пример Б — тот же диалог в SQLite, но лимит модели другой (тест T13):
- Модель m-small, лимит 260, те же genR=50, safR=20 → AvailableInputTokens = 190.
- Обязательные system + новый вопрос помещаются; из хвоста влезает только самая свежая целая пара → отправлено 2 исторических сообщения (total=45/190, pairsOk=True, новый вопрос последним). На одной и той же истории в SQLite m-small шлёт 2 исторических сообщения, а m-large — 28.

Пример В — официальный эндпоинт оценки (фаза Remote):
- Доступный бюджет ввода 430; итоговый набор (системный + выбранные целые пары из истории с reasoning_content + новый вопрос) оценён сервером в 314 токенов ≤ 430. HTTP-вызовов к /tokenizers/estimate-token-count — 10; в последнем запросе оценки reasoning_content реально присутствовал (5 элементов).

Пример Г — отказ до обращения к модели:
- Новое сообщение слишком длинное (тест NewMessageExceedsBudget) или MaxCompletionTokens + SafetyReserveTokens съедают весь лимит (ContextBudgetExceeded при лимите ≤ суммы резервов): в обоих случаях прирост HTTP POST к /chat/completions на mock-сервере = 0, Host продолжает отвечать на Ping.

7. Результаты сборки и всех тестов

Сборка (VS 2026 MSBuild C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe, Debug, /t:Rebuild):
- SolidPilot.sln целиком: успешно, 0 ошибок, 0 предупреждений (exit=0).
- Каждый из 4 проектов отдельно (Contracts, Core, ApplicationHost, UI): все /t:Rebuild завершились с exit=0.

Новые тесты Token-Based Context Management:
- Core / менеджер бюджета / резолвер лимитов (внешний C# раннер в %TEMP%): 21/21 PASS, повторно прогнано уже на финально пересобранных DLL. Покрыты все ветки: точные границы, пары User/Assistant, порядок, фильтр статусов, обязательность нового сообщения, остановка на непомещающейся большой паре без пропуска через неё к старым, reasoning_content в тексте и токенах, отсутствие двойного учёта формата, все 6 кодов ошибок (UnknownModel, MissingContextLimit, TokenEstimationFailed при броске исключения оценщиком и при Remote HTTP 500, NewMessageExceedsBudget, ContextBudgetExceeded, ContextBuildError при некорректных резервах), размер и содержимое строки диагностики, источники лимита и отсутствие наследования между моделями.
- Host по Named Pipes (TokenBudgetWireTests.ps1, реальный процесс Host + реальный pipe-клиент + локальный mock HTTP + реальный SQLite файл в %TEMP%): 12/12 PASS (покрыты проверки отказа до API с 0 HTTP-POST, сохранение Failed с ErrorCategory в SQLite без зависших Pending, неизменность/отсутствие удаления всех 29 строк истории в БД, целостность пар/хронология/статусы, разные модели на одной истории, диагностика в логе без текста промптов и ключей, лимиты из /models включая context_length=0, реальный HTTP вызов официального пути оценки с Bearer и reasoning_content, строгий Remote при 500 → TokenEstimationFailed и живой Host, Auto с официальным методом и штатный Auto fallback при сбое оценки, стриминг с [DONE] и отмена Cancelled).

Регрессия — прогон неизменённых оригинальных скриптов:

┌────────────────────────┬───────────────┬────────────────────────────────────────────────────────────────────────┐
│ Набор (оригинал, без   │ Фактический   │                               Пояснение                                │
│        правок)         │   результат   │                                                                        │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│ WireTests.ps1          │ 20/20 PASS    │ IPC v1, фрейминг, 200 КБ, 1 MiB+ отказ, отмена, Job/рестарт            │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│ UiTests.ps1            │ 9/9 PASS      │ WPF net48 UI, Ping, отмена, падение/перезапуск Host, Invoke 0 мс       │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│ ChatUiMockTests.ps1    │ 17/17 PASS    │ WPF + mock стриминг, отмена, ошибки, перезапуск Host, ключ не в логах  │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│ SqliteUiTests.ps1      │ 12/12 PASS    │ Сайдбар, CRUD, отмена/восстановление из БД, убийство Host, отсутствие  │
│                        │               │ ключа в БД                                                             │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│                        │               │ Единственный FAIL — строка 397 message_count -le 24: фактически        │
│ ChatIpcMockTests.ps1   │ 27/28 PASS    │ токенный бюджет вместил все 121 коротких сообщения                     │
│                        │               │ (message_count=121). Все 27 других проверок KIMI/IPC/секретов PASS     │
├────────────────────────┼───────────────┼────────────────────────────────────────────────────────────────────────┤
│                        │               │ Единственный FAIL — строка 399 message_count -eq 25: фактически в      │
│ SqliteWireTests.ps1    │ 23/24 PASS    │ токенный бюджет вошли все 31 предыдущих user/assistant + новый вопрос  │
│                        │               │ + system = 32 сообщения. Все 23 других проверок БД/SSE/отмен/падений   │
│                        │               │ PASS                                                                   │
└────────────────────────┴───────────────┴────────────────────────────────────────────────────────────────────────┘

Два старых утверждения проверяют именно отменённый заданием фиксированный лимит 24, поэтому их провал в неизменённых скриптах ожидаем и документирован. Оригиналы не правились; отдельно созданы адаптированные копии рядом с ними с заменой только этого одного утверждения на проверку токенного бюджета (отсутствие капа 24, system первым, новый вопрос последним, выбранная модель):
- ChatIpcMockTests.TokenBudget.ps1 → 28/28 PASS
- SqliteWireTests.TokenBudget.ps1 → 24/24 PASS

8. Выявленные ограничения и нерешённые вопросы

1. Реальный KIMI Cloud не вызывался. Официальный эндпоинт estimate-token-count, формат {"data":{"total_tokens":N}}, заголовок Bearer и context_length в GET /models взяты из официальной документации platform.kimi.ai и проверены против локального HTTP mock-сервера (реальный HTTP, реальный Bearer из Credential Manager), но не против боевого api.moonshot.ai — это остаётся проверить с вашим реальным ключом.
2. Кэш context_length из GET /models живёт только в памяти процесса Host и заполняется при выполнении ValidateConnectionAsync (проверка ключа/подключения через UI или IPC). Если пользователь сразу шлёт сообщение неизвестной таблице модели (не kimi-k3* из документации) до обновления списка моделей, бюджет вернёт UnknownModel — это безопасное поведение без выдуманного лимита, но для новых кастомных моделей потребуется либо нажать проверку подключения (если /models отдаёт их с context_length > 0), либо явно задать ModelContextLimits в kimi-settings.json или SOLIDPILOT_MODEL_CONTEXT_LIMITS.
3. Эвристическая природа локального оценщика (0.6 токена на символ): для редких моделей вне списка официального токен-эндпоинта или в Local-режиме точность ниже официального подсчёта; безопасность пограничных случаев обеспечивается настраиваемым SafetyReserveTokens (по умолчанию 1024).
4. Подбор бюджета в Remote/Auto делает несколько HTTP-запросов к estimate-token-count на длинных историях (по одному на проверяемую кандидатную историю/единицу; в тесте — 10 вызовов). На сверхдлинных диалогах с миллионным окном это добавляет задержку перед стартом генерации; кэш по SHA-256 снижает число сетевых вызовов при повторных/похожих составах. Суммаризация истории — вне рамок этого задания.
5. Дефолтный файл БД: прогон SqliteWireTests.ps1 своим тестом DB1 (Default path) создал пустую схему %LOCALAPPDATA%\SolidPilot\solidpilot.db (файл до теста не существовал; в нём user_version=1, 0 диалогов, 0 сообщений, лежит вне Git-репозитория и под .gitignore). Файл не удалялся.
6. В тестовом скрипте TokenBudgetWireTests.ps1 при отладке были исправлены ошибки самого тестового кода PowerShell 5.1 (двойное оборачивание Object[] через @($x | ConvertFrom-Json), wildcard-шаблон -like с квадратными скобками, отсутствие перенаправления stdin при вызове db_inspect.py, запуск сценариев Auto в диалоге со старым маркером [mock:est-fail], и сравнение со снимком БД, снятым до штатной стартовой реконсиляции Pending/Streaming → Interrupted). В коде продукта по результатам прогонов ошибок не обнаружено — правки вносились только в тестовую инфраструктуру %TEMP%.

9. Полный перечень изменений в git diff

git diff (не в индексе, относительно HEAD = 10ab9c8) содержит ровно 8 изменённых tracked-файлов (286 insertions(+), 113 deletions(-)):

Файл: src/SolidPilot.Core/Conversations/IMessageRepository.cs
+/-: +1 / −1
Содержание изменений: GetCompletedForContextAsync(conversationId, maxMessages, ct) заменён на
  GetCompletedHistoryForContextAsync(string conversationId, CancellationToken ct) — без лимита по числу сообщений
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Persistence/SqliteMessageRepository.cs
+/-: +3 / −8
Содержание изменений: Реализация GetCompletedHistoryForContextAsync: SELECT ... FROM Messages WHERE ConversationId =
  $cid AND Status = 'Completed' AND Role IN ('user', 'assistant') ORDER BY [Sequence] DESC без LIMIT. Схема БД не
  тронута
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceService.cs
+/-: +5 / −21
Содержание изменений: Метод сервиса делегирует GetCompletedHistoryForContextAsync в репозиторий; удалены
  DefaultContextLimit = 24 и старый GetModelContextAsync
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs
+/-: +36 / −3
Содержание изменений: Добавлены TokenEstimationMode ("Auto"), TokenSafetyReserveTokens (1024), ModelContextLimits
  (Dictionary<string, long>); чтение файла с UseSimpleDictionaryFormat = true, чтение новых полей из JSON,
  env-переопределения SOLIDPILOT_TOKEN_ESTIMATOR_MODE и SOLIDPILOT_TOKEN_SAFETY_RESERVE, нормализация значений.
  MaxContextMessages помечен legacy
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Program.cs
+/-: +4 / −1
Содержание изменений: Создание общего ModelContextLimitResolver и KimiTokenEstimator (на том же HttpClient) и
  передача их в IpcServer
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs
+/-: +10 / −2
Содержание изменений: Поля и опциональные параметры конструктора modelLimits, remoteTokenEstimator, проброс в
  IpcClientSession. Логика сокетов/pipe, версии протокола и кадров не менялась
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs
+/-: +6 / −2
Содержание изменений: Опциональные параметры конструктора modelLimits, remoteTokenEstimator, проброс в
  ChatCommandProcessor. Ветки dispatch, CancelRequest и обработка конвертов не менялись
────────────────────────────────────────
Файл: src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs
+/-: +221 / −75
Содержание изменений: Подключены ContextBudgetManager, ModelContextLimitResolver, локальный и официальный оценщики;
  кэширование /models context_length после ValidateConnectionAsync; метод BuildTokenBudgetAsync с режимами
  Local/Remote/Auto и целостным fallback Auto на локальный пересчёт; блок подготовки llmRequest в RunChatAsync (и
  персистентный, и legacy-путь) переведён на токенный бюджет с очисткой операции в finally при раннем выходе,
  финализацией строки AI через FailAssistantAsync и отправкой ChatCompletionFailed с кодом ошибки бюджета до вызова
  HTTP; логирование [ContextBudget] в stdout и DiagnosticLogger; удалён старый BuildContextRequest. Блоки
  SSE-стриминга, [DONE], отмены, чекпоинтов и финализации БД ниже по потоку не изменены

Staged-изменений нет (git diff --cached пуст). Untracked-файлы в репозитории — только 6 новых .cs в каталогах src/SolidPilot.Core/Context/ и src/SolidPilot.ApplicationHost/Context/ (пять проектов не добавлялось). Пользовательские untracked-файлы прошлых этапов уже были включены в ваш коммит 10ab9c8 и в этой сессии не удалялись и не перезаписывались.

10. Итоговый git status и подтверждение отсутствия commit

- Фактический корень репозитория: C:\Users\v.belov\source_work\SwPilot\work
- Текущая локальная ветка: main (смена ветки не выполнялась)
- HEAD: 10ab9c82c810f728d0b134ceafd2ae7311e4a4dd (10ab9c8 SQLite Persistence Implementation Report) — совпадает с HEAD на старте этапа. Ни одного нового коммита не создано, история не переписывалась, staged пуст, GitHub/remote не запрашивались.
- SHA-256 четырёх управляющих документов неизменны:
  - CLAUDE.md — e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef
  - SolidPilot — Project Context.md — 47f8a826ad5363bd172de8dc5ba957156d528ef27fe97228de782645894066cf
  - SolidPilot AI Integration Specification.md — a1a147089d39d235c3870e34c5c990d5fd529f831a8c59e55926852711f58ea6
  - SolidPilot Technical Architecture Specification v1.md — d1e58345f989974b5ec88dd07e2b336db74c90cc27e492093d8527bdde79d79f
- cmdkey /list не содержит ни одной записи SolidPilot* (изолированная тестовая запись SolidPilot.Kimi.ApiKey.Tests удалена после тестов; основная запись пользователя тестами не читалась и не менялась). Процессов SolidPilot.ApplicationHost, SolidPilot.UI, SLDWORKS.exe и тестовых mock python в системе не осталось.

Итоговый git status (дословно по состоянию файлов):
On branch main
Changes not staged for commit:
        modified:   src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs
        modified:   src/SolidPilot.ApplicationHost/Configuration/KimiProviderOptions.cs
        modified:   src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs
        modified:   src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs
        modified:   src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceService.cs
        modified:   src/SolidPilot.ApplicationHost/Persistence/SqliteMessageRepository.cs
        modified:   src/SolidPilot.ApplicationHost/Program.cs
        modified:   src/SolidPilot.Core/Conversations/IMessageRepository.cs

Untracked files:
        src/SolidPilot.ApplicationHost/Context/
        src/SolidPilot.Core/Context/

no changes added to commit

Работа остановлена согласно заданию — ожидаю вашей проверки.