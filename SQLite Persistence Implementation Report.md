# SolidPilot — Отчёт о реализации SQLite Persistence Layer и Conversation Management

Дата: 25.12.2026. Работа выполнена локально, без обращений к GitHub/remote, без `git fetch/pull/push`, без создания локальных коммитов. Управляющие документы (`CLAUDE.md`, `SolidPilot — Project Context.md`, `SolidPilot AI Integration Specification.md`, `SolidPilot Technical Architecture Specification v1.md`) **не изменялись** (SHA-256 до и после идентичны, см. §17).

Легенда статусов:
- **[Реализовано и проверено]** — код написан и подтверждён фактическими сборками/тестами с указанными командами.
- **[Реализовано, но не проверено]** — код написан, отдельного целевого прогона именно этого вызова/варианта не выполнялось.
- **[Запланировано]** — в согласованном объёме есть, но реализация отложена.
- **[Заблокировано]** — выполнение невозможно без внешнего ввода (ключа API).

---

## 1. Фактический корень локального репозитория и ветка

- **Корень Git-репозитория и рабочий каталог:** `C:\Users\v.belov\source_work\SwPilot\work` (определено через `git rev-parse --show-toplevel`).
- **Локальная ветка:** `main` (`git branch --show-current`).
- **Локальный `HEAD` до и после работы:** `6553e0f5cfd393513a3bc2a76f4e9b4e6951fab0` (`6553e0f KIMI.AI Integration (этап AI Chat v0.1)`).

## 2. Исходное состояние Git (зафиксировано до изменений)

- Ветка `main`, `HEAD = 6553e0f`.
- `git status --porcelain=v1 -uall`:
  - **staged изменений:** нет (`git diff --cached` пуст).
  - **unstaged (изменённых отслеживаемых) файлов:** нет (`git diff` пуст) — рабочее дерево исходного кода было полностью чистым, весь код этапа KIMI.AI уже входил в коммит пользователя `6553e0f`.
  - **untracked файлов:** ровно 1 файл — `Plan_SQLitePersistenceLayer_ConversationManagement.md` (сохранённая пользователем копия отчёта прошлого этапа). Файл **не изменялся и не удалялся** — он остался untracked и нетронутым после всех работ (проверено финальным `git status`).
- База данных `%LOCALAPPDATA%\SolidPilot\solidpilot.db` до начала реализации **не существовала** (проверено `Test-Path` → `False`).
- Процессов `SOLIDWORKS` (`SLDWORKS.exe`), `SolidPilot.ApplicationHost` и `SolidPilot.UI` на старте не было.
- SDK и инструменты: .NET SDK `10.0.401`, Visual Studio Community 2026 MSBuild (`C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe`), reference assemblies .NET Framework 4.8 установлены. Доступ к NuGet.org проверен (`GET https://api.nuget.org/v3/index.json` → HTTP 200) — `nuget.org` не относится к GitHub и использован только для разрешённого пакета SQLite.

## 3. Краткое уточнение архитектуры Persistence Layer по фактическому коду

Утверждённый граф проектов и зависимостей сохранён **без изменений** (ровно 4 проекта, те же Target Framework, те же ссылки проектов):

| Проект | Target Framework | Роль в персистентности (проверено поиском по коду) |
|---|---|---|
| `SolidPilot.Core` | `net10.0` | Только прикладные модели записей (`ConversationRecord`, `MessageRecord`, страницы, `ConversationTurnStart`, константы статусов) и чистые интерфейсы `IConversationRepository` / `IMessageRepository` в пространстве `Conversations/`. **Не ссылается** на `Microsoft.Data.Sqlite`, `SqliteConnection`, `SqliteCommand`, SQL, `Contracts`, UI или HTTP. |
| `SolidPilot.Contracts` | `netstandard2.0` | Только новые DTO и константы `MessageType` (аддитивно), плюс два опциональных поля в `ChatCompletionRequestPayload`. Сериализатор `DataContractJsonSerializer`, Envelope и framing не менялись. |
| `SolidPilot.ApplicationHost` | `net10.0` | **Единственный владелец SQLite и логики диалогов.** В `Persistence/` размещены отдельные классы ответственности: управление соединениями (`SqliteConnectionManager`), пути (`DatabasePaths`), инициализация (`DatabaseInitializer`), миграции (`SchemaMigrator`), репозиторий диалогов (`SqliteConversationRepository`), репозиторий сообщений (`SqliteMessageRepository`), прикладной сервис (`ConversationPersistenceService`). SQL присутствует только в репозиториях и инфраструктуре инициализации/миграций — в `ChatCommandProcessor`, `ConversationIpcHandler`, `ConversationPersistenceService` и `IpcClientSession` **нет ни одного SQL-запроса**. |
| `SolidPilot.UI` | `net48` | Только WPF-представление и IPC-вызовы через единственный существующий `IpcClient` по Named Pipes. Не ссылается на `Core` или `ApplicationHost` (автоматически подтверждено компилятором, когда тип Core на входе метода UI был заменён на контрактный DTO `ConversationHistoryPayload`). Доступа к файлу БД и SQL у UI нет. |

`KimiProvider` остаётся отдельным адаптером KIMI.AI в `ApplicationHost/AI`. Его HTTP/SSE-логика не переносилась ни в Persistence Layer, ни в UI. Добавлена только выдача промежуточных событий `ReasoningDelta` внутри `ILLMProvider` (Core enum), чтобы Host накапливал `reasoning_content` отдельно от текста ответа и сохранял его в БД; в `ChatStreamChunk` пользователю по-прежнему уходят только текстовые дельты `delta.content`.

## 4. Реализованная архитектура SQLite [Реализовано и проверено]

- **Пакет:** `Microsoft.Data.Sqlite` `10.0.16` (добавлен только в `SolidPilot.ApplicationHost.csproj` как `PackageReference` с точной версией). NuGet автоматически разрешил транзитивные пакеты (проверено по `obj/project.assets.json`): `Microsoft.Data.Sqlite.Core 10.0.16` (используется группа `net8.0` — совместима с `net10.0`), `SQLitePCLRaw.core 2.1.14`, `SQLitePCLRaw.bundle_e_sqlite3 2.1.14`, `SQLitePCLRaw.lib.e_sqlite3 2.1.14`, `SQLitePCLRaw.provider.e_sqlite3 2.1.14`. EF Core и `Microsoft.Extensions.*` не подтянуты.
- **Нативный runtime:** `e_sqlite3.dll` поставляется внутри NuGet-пакета и при сборке лежит в `src/SolidPilot.ApplicationHost/bin/Debug/net10.0/runtimes/win-x64/native/e_sqlite3.dll` (а также `win-x86` и `win-arm64`). На реальных запусках Host библиотека успешно загрузилась без указания дополнительного RID и без какой-либо установки SQLite Server. SQLite работает внутри процесса Host как встроенная библиотека; внешнего сервера, службы или процесса БД нет.
- **Инициализация native provider:** в `Program.cs` перед первым открытием БД выполняется `SQLitePCL.Batteries_V2.Init()`.
- **Путь БД:** по умолчанию `%LOCALAPPDATA%\SolidPilot\solidpilot.db` (`DatabasePaths.GetDefaultDatabasePath`). Родительский каталог и отсутствующие вложенные каталоги создаются автоматически при старте Host. Несекретная переменная окружения `SOLIDPILOT_DB_PATH` позволяет направить тесты в изолированный файл в `%TEMP%` — все массовые тестовые прогоны выполнялись на временных БД, чтобы не засорять историю пользователя.
- **Жизненный цикл БД в Host:** в `Program.cs` `ConversationPersistenceService.InitializeAsync` вызывается **до запуска `IpcServer` и до принятия первого подключения UI**: создаются каталог/файл, включается WAL, запускаются миграции и проверка `quick_check`, и выполняется восстановление прерванных сообщений (`Pending`/`Streaming` → `Interrupted`).
- **Отказоустойчивость при невозможности открыть БД:** если файл БД не открывается или версия схемы неподдерживаемая, Host **не падает**: пишет ошибку в диагностику, поднимает pipe и обслуживает `Ping` и настройки ключа, а команды диалогов и персистентного чата отклоняют контролируемыми ошибками `StorageUnavailable` **без обращения к платной модели**. (Проверено тестами на каталоге с именем `.db` и на `user_version = 99`.)
- **Соединения и транзакции:**
  - Строка подключения строится `SqliteConnectionStringBuilder` (`Mode = ReadWriteCreate`, `Cache = Private`, `Pooling = true`, `DefaultTimeout = 5`).
  - Соединения открываются коротко через `using` на каждую операцию и возвращаются в пул ADO.NET; глобального общего открытого соединения между потоками нет.
  - На **каждом** открытом соединении выполняются `PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;`. При инициализации файла дополнительно `PRAGMA journal_mode = WAL;` (проверяется возврат `'wal'`, иначе инициализация завершается ошибкой) и `PRAGMA synchronous = NORMAL;`.
  - Внутри `SqliteConnectionManager` один процессный `SemaphoreSlim(1,1)` сериализует доступ к БД из фоновых задач Host, исключая гонки `MAX(Sequence)+1` и параллельного использования открытых объектов ADO.NET. Чтение панели/потоков IPC при этом не зависит от сети.
  - Многошаговые изменения выполняются внутри транзакций `BEGIN IMMEDIATE` (`conn.BeginTransaction(false)`) с `Commit` при успехе и `Rollback` при исключении.
  - Используются асинхронные методы библиотеки (`OpenAsync`, `ExecuteNonQueryAsync`, `ExecuteScalarAsync`, `ExecuteReaderAsync`/`ReadAsync`) с `CancellationToken`. Сам native SQLite синхронен по природе C API — короткие SQL-вызовы исполняются внутри защищённой секции менеджера, а сетевые ожидания HTTP/SSE и передача IPC никогда не удерживают транзакцию БД.
  - Таймауты ожидания внешних блокировок ограничены `busy_timeout = 5000` мс и `DefaultTimeout = 5` с. Проверены оба случая: ошибка открытия файла и внешняя блокировка записи (`SQLITE_BUSY`, код 5) во время потока.

## 5. Схема таблиц и индексов [Реализовано и проверено]

Использованы две основные таблицы (`STRICT` намеренно не применялся — типы контролируются через `TEXT`/`INTEGER`, `NOT NULL`, `CHECK`, PK/FK и `UNIQUE`, работает на любой современной версии SQLite):

### Таблица `Conversations`
| Колонка | Тип / ограничения | Назначение |
|---|---|---|
| `Id` | `TEXT NOT NULL PRIMARY KEY` | Стабильный GUID в формате `"D"` в нижнем регистре (нормализуется через `Guid.Parse(...).ToString("D").ToLowerInvariant()` на входе) |
| `Title` | `TEXT NOT NULL DEFAULT 'Новый диалог'` | Заголовок (авто- или ручной), макс. 120 символов |
| `TitleManuallySet` | `INTEGER NOT NULL DEFAULT 0 CHECK (TitleManuallySet IN (0,1))` | Дополнительное служебное поле: защищает ручной заголовок от перезаписи автозаголовком |
| `CreatedUtc` | `TEXT NOT NULL` | ISO-8601 UTC `"O"` (`DateTime.UtcNow.ToString("O", InvariantCulture)`) |
| `UpdatedUtc` | `TEXT NOT NULL` | Время последнего изменения (создание/сообщения/отмена/удаление/переименование); по нему сортируется список `ORDER BY UpdatedUtc DESC` |
| `LastMessageUtc` | `TEXT NULL` | Время последнего сообщения/активности сообщений диалога |
| `LastModel` | `TEXT NULL` | Последняя использованная/выбранная модель диалога |

**Индекс:** `IX_Conversations_UpdatedUtc` (`UpdatedUtc DESC, Id`).

### Таблица `Messages`
| Колонка | Тип / ограничения | Назначение |
|---|---|---|
| `Id` | `TEXT NOT NULL PRIMARY KEY` | GUID сообщения |
| `ConversationId` | `TEXT NOT NULL`, FK → `Conversations(Id)` `ON DELETE CASCADE ON UPDATE RESTRICT` | Внешний ключ диалога |
| `[Sequence]` | `INTEGER NOT NULL CHECK ([Sequence] > 0)` | Порядковый номер сообщения внутри диалога (1, 2, 3…, начисляется внутри транзакции `MAX([Sequence])+1`) |
| `Role` | `TEXT NOT NULL CHECK (Role IN ('system','user','assistant'))` | Роль |
| `Content` | `TEXT NOT NULL DEFAULT ''` | Текст ответа (полный либо накопленный частичный) |
| `ReasoningContent` | `TEXT NULL` | Отдельное поле `reasoning_content` |
| `Status` | `TEXT NOT NULL CHECK (Status IN ('Pending','Streaming','Completed','Cancelled','Failed','Interrupted'))` | Статус из согласованного набора из 6 значений |
| `Model` | `TEXT NULL` | Для AI-сообщения: сначала запрошенная, при завершении фактическая модель |
| `FinishReason` | `TEXT NULL` | `stop` / `length` / `cancelled` / `error` / `interrupted` и т.д. |
| `ErrorCategory` | `TEXT NULL` | Безопасная категория ошибки (`ServerError`, `StreamInterrupted`, `Interrupted` и др.) |
| `ErrorMessage` | `TEXT NULL` | Короткое понятное сообщение ошибки (обрезается до 500 символов, без stack traces и ключей) |
| `PromptTokens`, `CompletionTokens`, `TotalTokens` | `INTEGER NULL` | Данные `usage` (заполняются только при получении финального `usage`, при отмене остаются `NULL`) |
| `CreatedUtc` | `TEXT NOT NULL` | Время создания записи (ISO-8601 UTC `"O"`) |
| `UpdatedUtc` | `TEXT NOT NULL` | Время последнего изменения строки |
| `RequestId` | `TEXT NULL` | `RequestId` IPC-запроса чата (проставляется обеим строкам пары) |

**Ограничения и индексы таблицы `Messages`:**
- `CONSTRAINT UQ_Messages_Conversation_Sequence UNIQUE (ConversationId, [Sequence])` — гарантирует уникальность и целостность порядка внутри диалога; этот же уникальный составной индекс обслуживает выборку истории `WHERE ConversationId = ? ORDER BY [Sequence] ASC` (отдельный дублирующий индекс не создавался).
- `UX_Messages_AssistantRequestId` — **частичный уникальный индекс** `ON Messages (RequestId) WHERE Role = 'assistant' AND RequestId IS NOT NULL`: максимум одна AI-строка на один `RequestId` генерации (основа идемпотентности и корреляции).
- `IX_Messages_Status` (`Status`) — быстрая стартовая реконсиляция `Pending`/`Streaming`.
- Третья таблица `ApplicationSettings` не создавалась, чтобы не плодить лишнюю схему: последняя активная модель хранится в `Conversations.LastModel`, а восстановление последнего диалога при старте UI идёт выбором самого свежего диалога по `UpdatedUtc DESC`.

### Правила статусов
- **Пользовательское сообщение** вставляется сразу со `Status = 'Completed'` (завершено после успешного сохранения — п. 5 задания).
- **AI-сообщение:** создаётся в паре с пользовательским в `Pending` (до HTTP-запроса) → переходит в `Streaming` при первом накопительном чекпоинте → фиксируется в один из терминальных статусов:
  - `Completed` — поток дошёл до `data: [DONE]` (либо получен непотоковый ответ); сохраняются полный `Content`, `ReasoningContent`, `Model`, `FinishReason`, все три `*Tokens`, `UpdatedUtc` (и `LastModel`/`LastMessageUtc` в диалоге).
  - `Cancelled` — только **явная команда пользователя `CancelRequest`** (Host различает её от разрыва соединения по отдельному словарю отметок); сохраняются частичные `Content` и `ReasoningContent`, `FinishReason = 'cancelled'`.
  - `Failed` — ошибки провайдера/HTTP/SSE (`LlmProviderException` — включая обрыв потока с `ErrorCategory = 'StreamInterrupted'`), непредвиденные ошибки запроса; сохраняются частичные `Content` и `ReasoningContent`, безопасные `ErrorCategory` и `ErrorMessage`.
  - `Interrupted` — разрыв IPC-соединения без `CancelRequest`, штатная остановка Host во время генерации, разрыв pipe при отправке чанка и **восстановление при следующем старте Host** (перевод оставшихся `Pending`/`Streaming`). Сохраняется уже накопленный в БД частичный текст.

Переходы в терминальные статусы выполняются условием SQL `WHERE Id = $id AND Status IN ('Pending','Streaming')` — повторная финализация идемпотентна и никогда не перезаписывает уже зафиксированный терминальный статус. Чекпоинты также обновляют только активные строки (`Pending`/`Streaming`).

## 6. Механизм миграций [Реализовано и проверено]

- Версия схемы хранится в штатном `PRAGMA user_version` (текущая версия = `1`).
- `DatabaseInitializer.InitializeAsync` при старте Host:
  1. Создаёт каталог БД (`Directory.CreateDirectory`).
  2. Открывает соединение, включает `PRAGMA journal_mode = WAL` (проверка ответа `wal`) и `PRAGMA synchronous = NORMAL`.
  3. Вызывает `SchemaMigrator.MigrateAsync`: читает `user_version`; если версия `0` — выполняет `ApplyVersion1Async` (создание таблиц и индексов DDL) и `PRAGMA user_version = 1` **внутри одной транзакции** (`COMMIT` фиксирует и схему, и номер версии; при ошибке — `ROLLBACK`, частичной схемы не остаётся).
  4. Проверяет `PRAGMA quick_check` (ожидается `'ok'`, иначе ошибка инициализации).
  5. Выполняет восстановление прерванных сообщений `RecoverInterruptedMessagesAsync`.
- Повторный запуск при `user_version = 1` **не выполняет DDL повторно** (тест проверил побайтовое совпадение SQL-определений в `sqlite_master` до и после перезапуска и сохранность всех записей).
- При `user_version` выше поддерживаемой (`> 1`, проверено значением `99`) мигратор отказывается работать с базой (`InvalidOperationException` без понижения версии и без изменения файла: проверено, что `user_version` остался `99`, а CRUD возвращает контролируемый `StorageUnavailable`).
- Переходов схемы `1 → 2` в этой версии продукта нет (первая поставляемая схема — v1), поэтому миграции между уже выпущенными версиями выше v1 в коде отсутствуют — это явно указано как ограничение покрытия в §12. Стратегия для будущих версий: добавлять упорядоченные шаги `while (version < CurrentSchemaVersion)` внутри транзакций с повышением `user_version` на каждом шаге.

## 7. Новые IPC MessageType и DTO [Реализовано и проверено]

Фундамент IPC v1 **не изменён**: `Envelope` и все его 6 полей (`ProtocolVersion=1`, `MessageId`, `MessageType`, `RequestId`, `ConversationId`, `Payload`), 4-byte uint32 little-endian length prefix, UTF-8 JSON, `DataContractJsonSerializer`, `MaxMessageBytes = 1 048 576` и Named Pipes (`CurrentUserOnly`). Расширение строго аддитивное: новые строковые значения в белом списке `IpcMessageTypes.IsKnown`, новые DTO в словаре `IpcMessageCodec.PayloadTypesByMessageType` и два новых опциональных свойства в `ChatCompletionRequestPayload` (`EmitDefaultValue = false` — старые клиентские JSON без этих полей разбираются как раньше).

### Новые `MessageType`
| Запрос (UI → Host) | Payload DTO | Ответ (Host → UI) | Payload DTO ответа | Назначение |
|---|---|---|---|---|
| `CreateConversation` | `CreateConversationRequestPayload` (`ConversationId?`, `Title?`, `ModelId?`) | `ConversationCreated` | `ConversationHistoryPayload` | Создание диалога (если `ConversationId` не передан — генерирует Host; если ID уже существует — идемпотентный возврат существующего без дубля) и возврат сводки/страницы |
| `ListConversations` | `ListConversationsRequestPayload` (`Limit?`, `Offset?`) | `ConversationListResponse` | `ListConversationsResponsePayload` (`Conversations`, `TotalCount`) | Список диалогов с сортировкой `UpdatedUtc DESC` и пагинацией (default Limit 200, max 500) |
| `GetConversation` | `GetConversationRequestPayload` (`ConversationId`, `Limit?`, `Offset?`) | `ConversationDetails` | `ConversationHistoryPayload` | Открытие диалога и получение его истории (при `Offset=null` — последние сообщения диалога, default `Limit=50`, max 200, с бюджетом страницы до ~400k символов под лимит 1 MiB и флагом `HasMore`) |
| `RenameConversation` | `RenameConversationRequestPayload` (`ConversationId`, `Title`) | `ConversationRenamed` | `RenameConversationResponsePayload` (`Conversation`) | Переименование (ставит `TitleManuallySet=1`); пустой заголовок отклоняется |
| `DeleteConversation` | `DeleteConversationRequestPayload` (`ConversationId`) | `ConversationDeleted` | `DeleteConversationResponsePayload` (`ConversationId`, `Deleted`) | Каскадное удаление диалога и сообщений (при активной генерации в этом диалоге Host защитно отклоняет `ConversationBusy`) |

### Общие DTO и расширения существующих контрактов
- Общие структуры в `ConversationIpcPayloads.cs` (namespace `urn:solidpilot:ipc`, `[DataContract]`/`[DataMember]`): `ConversationSummaryDto` (`ConversationId`, `Title`, `CreatedUtc`, `UpdatedUtc`, `LastMessageUtc`, `LastModel`, `MessageCount`) и `ConversationMessageDto` (все поля таблицы сообщений: `MessageId`, `ConversationId`, `Sequence`, `Role`, `Content`, `ReasoningContent`, `Status`, `Model`, `FinishReason`, `ErrorCategory`, `ErrorMessage`, `PromptTokens?`, `CompletionTokens?`, `TotalTokens?`, `CreatedUtc`, `UpdatedUtc`, `RequestId`). `ConversationHistoryPayload` объединяет `Conversation`, `Messages`, `TotalMessages`, `Offset`, `HasMore`. Все даты в DTO — строки ISO-8601 UTC, никаких объектов SQLite/транзакций/`DateTime` платформенной специфики через провод не передаётся.
- В существующий `ChatCompletionRequestPayload` добавлены опциональные `[DataMember(Order=7, EmitDefaultValue=false)] bool PersistToHistory` и `[DataMember(Order=8, EmitDefaultValue=false)] string UserMessage`.
- Новый тип уведомления Host → UI **`PersistenceWarning`** (DTO `PersistenceWarningPayload`: `ConversationId`, `RequestId` связанного чата, `Message`, `ErrorCategory`) — служит для явного уведомления UI о проблеме записи в SQLite во время/после генерации (не маскируется под успешное сохранение). Поле `Envelope.RequestId` у этого кадра генерируется новым GUID (чтобы не конфликтовать с ожидающими запросами клиента), а `RequestId` чата лежит внутри DTO.
- Для ошибок CRUD используется существующий `OperationFailed` с коррелированным `RequestId` и кодами в `ErrorCode`: `InvalidId`, `ConversationNotFound`, `InvalidTitle`, `ConversationBusy`, `StorageUnavailable`, `StorageError`. Существующий `IpcClient` уже преобразует такой ответ в понятное исключение вызвавшему обработчику.
- Streaming и завершения чата идут через существующие `ChatStreamChunk`, `ChatCompletionCompleted` (`Outcome=Completed` или `Outcome=Cancelled`), `ChatCompletionFailed` с прежней корреляцией по `Envelope.RequestId` и `Envelope.ConversationId` (равному ID диалога в БД).

## 8. Изменения в ApplicationHost [Реализовано и проверено]

- **`Program.cs`:** создание `SqliteConnectionManager` (путь из `DatabasePaths.ResolveDatabasePath`), репозиториев, `SchemaMigrator`, `DatabaseInitializer` и `ConversationPersistenceService`; вызов `SQLitePCL.Batteries_V2.Init()` и `InitializeAsync` **до** старта `IpcServer` (схема + `RecoverInterruptedMessagesAsync` выполнены до принятия UI). При ошибке инициализации — `persistenceService = null`, Host продолжает работу в деградированном режиме с контролируемыми `StorageUnavailable` (без падения и без вызова платного API).
- **`IpcServer.cs`:** проброс `ConversationPersistenceService` в `IpcClientSession` (аналогично `KimiProvider`). Логика одного активного клиента и accept-цикла не менялась.
- **`IpcClientSession.cs`:**
  - В начале `DispatchAsync` вызывается `ConversationIpcHandler.TryHandleAsync` — обработка CRUD-запросов идёт асинхронно и не блокирует чат; при недоступной персистентности для CRUD типов возвращается контролируемый `StorageUnavailable`.
  - Переданы `ConversationPersistenceService` в `ChatCommandProcessor`.
  - В `CancelRequest` добавлена отметка `RequestId` в `_explicitCancelRequests` (только для чат-операций), снимаемая атомарно через `TryRemove` (`TryConsumeUserCancellation`) при обработке отмены или очистке в `finally`. Это позволяет различать нажатие «Остановить» (`Cancelled`) и разрыв pipe/остановку Host (`Interrupted`).
  - Регистрация операций чата `TryRegisterOperation`/`RemoveOperation` поддерживает словарь активных чат-`RequestId` без утечек служебных отметок. Чтение управляющих сообщений (`CancelRequest`, `Ping`) во время потока остаётся в отдельном цикле чтения — не блокируется ни HTTP, ни чекпоинтами БД.
- **`ChatCommandProcessor.cs` (`RunChatAsync`):**
  - Персистентный путь (`PersistToHistory=true`): вызывает только сервис персистентности (`_persistence`), без SQL. Сначала регистрирует активный CTS в словаре операций, затем через `BeginTurnAsync` в **одной транзакции** сохраняет пользовательское сообщение (`Completed`) и заготовку AI-сообщения (`Pending`), вычисляя `Sequence` и автозаголовок.
  - Контекст модели Host формирует **сам из SQLite** (`GetModelContextAsync`) с **единым настраиваемым лимитом `MaxContextMessages` (по умолчанию 24 user/assistant сообщения на Host; UI-лимит 20 больше не применяется и массив `Messages` от UI при персистентном запросе игнорируется)**. В контекст включаются только реплики со `Status='Completed'` и ролями `user`/`assistant` в порядке `Sequence ASC`, а `SystemPrompt` добавляется первым `system`-сообщением. Как следствие, само новое сохранённое пользовательское сообщение уже входит в выборку из БД последним.
  - После `[DONE]`/ответа/отмены/ошибки Host **сначала фиксирует финальный статус в SQLite** («persist-then-notify»), а затем отправляет терминальное IPC-сообщение UI (поэтому при немедленном закрытии окна ответ уже сохранён). Запись в БД выполняется в защищённом помощнике `SafePersistDbAsync` с собственным коротким таймаутом (2.5–3 с), перехватом исключений и записью в диагностику только числового кода `SQLiteException` и типа исключения (без текста ответа и промптов).
- **Прочие компоненты Host:**
  - `Conversations/ConversationIpcHandler.cs` (новый): маппинг IPC DTO ↔ вызовы сервиса, обработка `ConversationPersistenceException` и `SqliteException` в безопасные ответы (`OperationFailed` / `StorageError`) без SQL, логирования содержимого диалогов или stack traces; бюджетная защита от размера кадра.
  - `AI/KimiProvider.cs` и `Core/AI/LlmModels.cs`: добавлено событие `LlmStreamEventType.ReasoningDelta` — провайдер выдаёт фрагменты `delta.reasoning_content` отдельно от `delta.content`, а итоговый `Completed.ReasoningContent` сохранён. В чатовый текст (`ChatStreamChunk`) эти фрагменты не уходят.

## 9. Изменения в WPF UI [Реализовано и проверено]

Изменения сделаны переработкой текущего `MainWindow` без замены всего интерфейса и без нового транспорта:

- **`MainWindow.xaml`:** в главную сетку добавлена первая левая колонка боковой панели (`265 px`), центральная колонка осталась чатом, правая (`330 px`) — техническим журналом без секретов и промптов. На сайдбаре добавлены `NewConversationButton` («Новый диалог»), `DeleteConversationButton` («Удалить»), `RenameTitleTextBox` + `RenameConversationButton` («Переимен.») и `ConversationsListBox` (шаблон элемента — заголовок и подпись с локальной датой/числом сообщений/моделью). Существующие контролы сохранены со всеми прежними `x:Name` (включая `NewChatButton` в шапке чата, которая теперь тоже вызывает создание нового диалога в истории Host).
- **`ConversationListItem.cs`** (новый UI-класс, добавлен в классический `SolidPilot.UI.csproj`): `ConversationId`, `Title` и `Subtitle` с `INotifyPropertyChanged` (обновление заголовка без пересоздания панели).
- **`Ipc/IpcClient.cs`:** типизированные методы CRUD (`CreateConversationAsync`, `ListConversationsAsync`, `GetConversationAsync`, `RenameConversationAsync`, `DeleteConversationAsync`) поверх существующего `SendRequestAsync` с корреляцией по `RequestId`, плюс соответствующие ветки в `CreateTypedEnvelope`. Одна реализация Named Pipes.
- **`MainWindow.xaml.cs`:**
  - При установке нового IPC-подключения (`EnsureHostAndConnectionAsync`) после проверки ключа вызывается `LoadConversationsAndOpenInitialAsync`: список запрашивается у Host, при наличии сохранённых диалогов открывается самый свежий (или текущий при переподключении), при пустой БД создаётся начальный диалог. Это обеспечивает **восстановление истории после перезапуска UI и переподключения к перезапущенному Host** (включая сразу обновлённый статус `Interrupted` после аварии).
  - Открытие диалога (`OpenConversationByIdAsync`) запрашивает `GetConversation` и заполняет локальную коллекцию отображения `_chatItems` **только текущим открытым диалогом**. Роли, статус (текст заголовка с категорией/состоянием) и локальное время (`HH:mm`) отображаются в заголовке каждого пузырька (`Вы · 13:05`, `KIMI.AI · 13:05`, `KIMI.AI — генерация отменена · ...`, `KIMI.AI — поток прерван (частичный ответ) · ...`, `KIMI.AI — ошибка (ServerError) · ...`). В `ChatMessageItem` добавлены поля `TimeDisplay`, а `StatusKind` приведён к тем же значениям, что в БД (`Completed`, `Streaming`, `Cancelled`, `Failed`, `Interrupted`).
  - Отправка сообщения передаёт `PersistToHistory=true`, `UserMessage` и пустой массив `Messages` — **вся история модели больше не передаётся из UI при каждом запросе**. В `_uiConversationId` лежит реальный `ConversationId` БД. Для мгновенного отклика на экране появляются локальный пузырёк пользователя и пузырёк генерации, которые обновляются прежними `ChatStreamChunk` / `ChatCompletionCompleted` / `ChatCompletionFailed` по `RequestId`.
  - Переключение диалогов через `ConversationsListBox` во время активной генерации **блокируется**: выбор возвращается на текущий диалог, статус объясняет необходимость дождаться завершения или нажать «Остановить». Создание и удаление диалога во время генерации также временно блокируются. Программное выделение защищено флагом `_suppressConversationSelection` (никаких рекурсивных перезагрузок при обновлении списка).
  - После первого потокового чанка и терминальных событий список диалогов в сайдбаре тихо обновляется через `ListConversations` (появляется авто-заголовок, `MessageCount`, `UpdatedUtc`), выбранный диалог не сбрасывается.
  - Переименование идёт через `RenameConversation`. Удаление — с системным подтверждением `MessageBoxButton.YesNo` (`«Удалить выбранный диалог...»`); при «Нет» ничего не меняется, при «Да» выполняется `DeleteConversation`, список перечитывается и открывается другой существующий диалог либо создаётся новый.
  - При получении `PersistenceWarning` отображается понятное предупреждение в плашке ошибок и строка в техническом журнале (без секретов и текста промптов). При успешном терминальном `Completed` транзитное предупреждение чекпоинта снимается, а незакрытая ошибка финального сохранения остаётся видимой.
  - Полностью сохранены: настройка/удаление/проверка API-ключа через Credential Manager на Host (секрет не возвращается в UI), выбор модели из подтверждённого списка, потоковый вывод, отмена, отображение ошибок, технический журнал без секретов и промптов, Job Object завершения Host и авто-восстановление IPC.

## 10. Механизм streaming persistence [Реализовано и проверено]

Реализован накопительный периодический сброс **в задаче-продюсере потока** (не отдельным потоком/таймером — это исключает гонки между фоновой записью, отменой и завершением, поскольку операции идут строго последовательно):

1. **До HTTP-запроса** `BeginTurnAsync` в одной транзакции `BEGIN IMMEDIATE` проверяет существование диалога, отсутствие дубликата `RequestId` (проверка в БД + уникальный частичный индекс для AI-строки) и отсутствие активной генерации в этом же диалоге (`ConversationBusy`); затем вставляет пользовательскую строку (`Completed`) и AI-строку (`Pending`, `Content=''`) с последовательными `Sequence` и обновляет `Conversations` (`UpdatedUtc`, `LastMessageUtc`, `LastModel`). Автозаголовок вычисляется там же при первом пользовательском сообщении, если `TitleManuallySet=0`. **Транзакция закрывается до обращения к модели.**
2. Во время SSE цикл в `RunChatAsync`:
   - Накапливает `ContentDelta` в `StringBuilder` ответа и сразу шлёт `ChatStreamChunk` в pipe UI (без ожидания записи в БД для каждого токена).
   - Отдельно накапливает `ReasoningDelta` в собственный `StringBuilder` рассуждений (в текст чата UI не передаётся).
   - После каждого дельта-события проверяет порог сброса: прошло **≥ 500 мс** с прошлого чекпоинта **И** текст изменился, **ИЛИ** накоплено **≥ 4096 новых символов** (~4 КБ+ нового текста). Условия объединены через «ИЛИ» (срабатывает любое из двух), поэтому одно условие не может заблокировать другое. Ограничение пишется накопительным `UPDATE` **полного накопленного `Content` и полного `ReasoningContent`** одной командой (это эквивалентно `AppendAssistantContent` — накопительный срез хранится без риска потерять часть дельт при перезаписи), и переводит `Pending` → `Streaming`. После чекпоинта запоминаются время и объём сброшенного текста. **Ни одной транзакции на токен.**
   - Если чекпоинт падает (например `SQLITE_BUSY` после 5 с ожидания внешней блокировки) — генерация **не прерывается**; ошибка записывается в диагностику (`sqlite_stream_persist_failed`, числовой код `5`), повторные чекпоинты пробуют снова в следующие интервалы, а UI один раз получает `PersistenceWarning` (`ErrorCategory='CheckpointError'`) о том, что промежуточное сохранение не выполнено и идёт повтор.
3. При терминале фиксация в БД идёт **до** отправки терминального кадра UI (через защищённый вызов с таймаутом записи 3 с, чтобы зависшая БД не мешала завершить UI):
   - `Completed`: полный `Content`, `ReasoningContent`, фактическая `Model`, `FinishReason`, `usage` (`PromptTokens`, `CompletionTokens`, `TotalTokens`) и `UpdatedUtc` (+ `LastModel`/`LastMessageUtc` диалога) одной транзакцией с обновлением диалога.
   - `Cancelled` (только по явному `CancelRequest` пользователя): частичные `Content` и `ReasoningContent`, `FinishReason='cancelled'`; UI всё равно получает подтверждение отмены даже при ошибке БД (с дополнительным `PersistenceWarning`, если запись не удалась).
   - `Failed`: частичные `Content`/`ReasoningContent`, `ErrorCategory`, безопасное `ErrorMessage` (до 500 символов), `FinishReason='error'`. Если финальное сохранение в БД упало — UI перед терминальным событием получает `PersistenceWarning`, а не ложное впечатление успешного сохранения.
   - `Interrupted` (при разрыве сессии/закрытии pipe без `CancelRequest`, остановке Host или ошибке отправки кадра в разорванный pipe): сохраняет все накопленные в задаче к этому моменту `Content` и `ReasoningContent` (в случае отмены сессии — через штатный `catch (OperationCanceledException)` ветки не-явной отмены; при разрыве pipe при отправке кадра — в ветке перехвата `IOException`). Никакие строки не остаются «вечно `Streaming`» при штатной остановке процесса.

Различие понятий `Sequence`: `ChatStreamChunkPayload.Sequence` (1..N) — порядковый номер текстовых дельт потока ответа для контроля отсутствия пропусков; колонка `[Sequence]` в БД — порядковый номер сообщения (реплики) внутри диалога. Они не конфликтуют и используются каждый в своём назначении.

## 11. Механизм восстановления после аварийного завершения [Реализовано и проверено]

Восстановление работает на трёх уровнях:

1. **Сохранность уже записанных чекпоинтов в WAL:**
   - `journal_mode = WAL` хранит закоммиченные транзакции в файле `solidpilot.db-wal`. При аварийном завершении процесса Host (`TerminateProcess`/`Stop-Process -Force` — тот же эффект при срабатывании Job Object `KILL_ON_JOB_CLOSE` после гибели UI) SQLite не откатывает уже закоммиченные записи; ручного удаления `-wal` в коде нет. При следующем открытии SQLite сам восстанавливает чтение данных из WAL (проверено тестами: частичный `Content`, записанный чекпоинтом до убийства, побайтово сохранился после падения и перезапуска Host).
2. **Штатные и полуштатные пути остановки (обработка в коде задачи чата):**
   - Явная отмена пользователя → статус `Cancelled` + последний полный накопленный срез текста.
   - Разрыв IPC с UI или отмена токена сессии (штатное закрытие UI → `HostShutdownRequest` → остановка активных операций) → статус `Interrupted` с последним полным накопленным срезом текста в БД. При этом существующий `finally` сессии ожидает завершения `runningTasks` до 3 с (транзакции в локальной SQLite занимают миллисекунды — времени с запасом хватает).
3. **Реконсиляция при следующем запуске Host (для жёсткого `TerminateProcess` или отключения питания):**
   - Перед приёмом IPC-подключений выполняется SQL-операция `RecoverInterruptedMessagesAsync`: все строки со статусом `Pending` или `Streaming` переводятся в `Status='Interrupted'`, `FinishReason` дополняется до `'interrupted'`, проставляются `ErrorCategory` и понятное короткое сообщение «Генерация была прервана завершением процесса Application Host» и `UpdatedUtc`.
   - **Никакой повторной генерации автоматически не запускается** — проверено счётчиком HTTP-запросов на mock-сервере (после перезапуска Host число обращений к модели не выросло до нового запроса пользователя).
   - После переподключения UI к перезапущенному Host UI заново загружает список диалогов и открывает текущий диалог из SQLite — вместо бесконечного спиннера «генерация...» пользователь видит частичный текст с заголовком «KIMI.AI — поток прерван (частичный ответ)» (проверено на реальном окне в `SqliteUiTests`).

## 12. Список изменённых и новых файлов и версии NuGet-пакетов

Все изменения находятся внутри существующих 4 проектов. Пятый проект не создавался, Target Framework не менялись.

### Изменённые существующие файлы (15 файлов, ` M` в `git status`)
1. `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` — `PackageReference Microsoft.Data.Sqlite 10.0.16`.
2. `src/SolidPilot.ApplicationHost/Program.cs` — инициализация SQLite провайдера, БД, миграций и реконсиляции до старта `IpcServer`; передача хранилища в сервер; деградация без падения при ошибке БД.
3. `src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs` — ветка персистентного чата, контекст из БД, периодические чекпоинты, накопление/сохранение `ReasoningContent`, финальные статусы, уведомления `PersistenceWarning`.
4. `src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs` — маршрутизация CRUD и `StorageUnavailable`, проброс персистентности, различение явной отмены и разрыва сессии.
5. `src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs` — проброс `ConversationPersistenceService` в сессии.
6. `src/SolidPilot.ApplicationHost/AI/KimiProvider.cs` — выдача события `ReasoningDelta` для фрагментов `reasoning_content` (без переноса логики провайдера и без изменения терминального условия `[DONE]`).
7. `src/SolidPilot.Core/AI/LlmModels.cs` — член `ReasoningDelta` в `LlmStreamEventType` и свойство `LlmStreamEvent.ReasoningDelta`.
8. `src/SolidPilot.Contracts/Ipc/ChatIpcPayloads.cs` — два опциональных поля `PersistToHistory` и `UserMessage` в `ChatCompletionRequestPayload`.
9. `src/SolidPilot.Contracts/Ipc/IpcMessageTypes.cs` — новые строковые константы `MessageType` и их включение в белый список `IsKnown`.
10. `src/SolidPilot.Contracts/Ipc/IpcMessageCodec.cs` — новые записи `MessageType → Type` в таблице DTO (код сериализации не менялся).
11. `src/SolidPilot.UI/Ipc/IpcClient.cs` — CRUD-методы и ветки DTO для них поверх существующего клиента.
12. `src/SolidPilot.UI/MainWindow.xaml` — колонка сайдбара диалогов, кнопки и поле переименования, ширина окна, тексты подписей про хранение в SQLite.
13. `src/SolidPilot.UI/MainWindow.xaml.cs` — управление диалогами через IPC, загрузка истории из БД, время сообщений, режим отправки `PersistToHistory`, блокировка переключения/удаления во время генерации, обработка `PersistenceWarning`.
14. `src/SolidPilot.UI/ChatMessageItem.cs` — свойство `TimeDisplay` для отображения времени сообщения.
15. `src/SolidPilot.UI/SolidPilot.UI.csproj` — добавлен `<Compile Include="ConversationListItem.cs" />`.

### Новые файлы в исходниках (14 новых `.cs` файлов, untracked `??`)
- `src/SolidPilot.Core/Conversations/ConversationModels.cs`
- `src/SolidPilot.Core/Conversations/IConversationRepository.cs`
- `src/SolidPilot.Core/Conversations/IMessageRepository.cs`
- `src/SolidPilot.ApplicationHost/Persistence/DatabasePaths.cs`
- `src/SolidPilot.ApplicationHost/Persistence/SqliteConnectionManager.cs`
- `src/SolidPilot.ApplicationHost/Persistence/SchemaMigrator.cs`
- `src/SolidPilot.ApplicationHost/Persistence/DatabaseInitializer.cs`
- `src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceException.cs`
- `src/SolidPilot.ApplicationHost/Persistence/SqliteConversationRepository.cs`
- `src/SolidPilot.ApplicationHost/Persistence/SqliteMessageRepository.cs`
- `src/SolidPilot.ApplicationHost/Persistence/ConversationPersistenceService.cs`
- `src/SolidPilot.ApplicationHost/Conversations/ConversationIpcHandler.cs`
- `src/SolidPilot.Contracts/Ipc/ConversationIpcPayloads.cs`
- `src/SolidPilot.UI/ConversationListItem.cs`

Новый отчёт в корне: `SQLite Persistence Implementation Report.md` (этот файл). Пользовательский untracked файл `Plan_SQLitePersistenceLayer_ConversationManagement.md` оставлен нетронутым. Новых файлов в индексе Git нет (staged пуст).

### Версии NuGet-пакетов [Проверено по project.assets.json]
- Прямая зависимость: **`Microsoft.Data.Sqlite` `10.0.16`** (только в `SolidPilot.ApplicationHost`). MIT.
- Транзитивные (разрешены NuGet автоматически, версии не переопределялись вручную):
  - `Microsoft.Data.Sqlite.Core` `10.0.16`;
  - `SQLitePCLRaw.bundle_e_sqlite3` `2.1.14`;
  - `SQLitePCLRaw.core` `2.1.14`;
  - `SQLitePCLRaw.lib.e_sqlite3` `2.1.14` (поставляет native `e_sqlite3.dll` для `win-x64`/`win-x86`/`win-arm64`);
  - `SQLitePCLRaw.provider.e_sqlite3` `2.1.14` (управляемый провайдер; сборка `SQLitePCLRaw.batteries_v2.dll` входит в bundle).
- Никаких сторонних пакетов UI или SQLite Server не устанавливалось.

## 13. Команды сборки и тестирования

### Сборка (Visual Studio MSBuild)
`$MSBUILD = "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe"`

- Восстановление пакета:
  `& $MSBUILD src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -t:Restore -v:m -nologo`
  (использовался NuGet.org, не GitHub).
- Индивидуальная пересборка каждого из четырёх проектов:
  `& $MSBUILD <путь к .csproj> -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary`
  для `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj`, `src/SolidPilot.Core/SolidPilot.Core.csproj`, `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj`, `src/SolidPilot.UI/SolidPilot.UI.csproj`.
- Полная сборка Solution:
  `& $MSBUILD SolidPilot.sln -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary`

### Тестирование
Тестовые скрипты запускались **вне Git-репозитория** в `C:\Users\v.belov\AppData\Local\Temp\solidpilot-verify\` штатно через `powershell.exe -NoProfile -File <script>` (без обхода Execution Policy). Для тестов БД и новых наборов скрипты лежат в подпапке `sqlite\`:
- `SqliteWireTests.ps1` — новый wire/БД/персистентность/аварии набор (PowerShell 5.1 `.NET Framework 4.8` клиент Named Pipe ↔ Host `.NET 10` ↔ Python mock HTTP/SSE и независимые чтения БД через Python `sqlite3`). Скрипты проверок исходного кода тестовые файлы прежних этапов не меняли — новые сценарии вынесены в новые файлы и копию mock-сервера `mock_kimi_server_sqlite.py`.
- `SqliteUiTests.ps1` — новые сквозные тесты реального окна `SolidPilot.UI.exe` через UIAutomation + Win32 `SendMessageTimeout` (измерение отзывчивости потока UI) + Win32 `PostMessage` для кнопок модального `MessageBox`.
- Существующие наборы регрессии запускались **неизменёнными** файлами:
  - `WireTests.ps1`
  - `UiTests.ps1`
  - `kimi\ChatIpcMockTests.ps1`
  - `kimi\ChatUiMockTests.ps1`
- Всем тестовым процессам задавались изолированные `SOLIDPILOT_DB_PATH` (временный файл в `%TEMP%`), `SOLIDPILOT_CRED_TARGET=SolidPilot.Kimi.ApiKey.Tests` (изолированная запись Credential Manager, отдельная от боевой записи ключа пользователя) и `SOLIDPILOT_KIMI_BASE_URL=http://127.0.0.1:<порт mock>/v1`. Отдельно однократно проверялось создание БД именно по дефолтному пути `%LOCALAPPDATA%\SolidPilot\solidpilot.db` без `SOLIDPILOT_DB_PATH`. После тестов все тестовые записи из Credential Manager удалены (`cmdkey /list` — 0 записей `SolidPilot`), а дефолтная БД оставлена штатно инициализированной и **пустой** (0 диалогов, `user_version=1`, `integrity_check=ok`).

### Результаты сборки (фактически выполнены на финальном коде)
| Команда / проект | Результат | Ошибки | Предупреждения |
|---|---|---|---|
| `MSBuild src/SolidPilot.Contracts/SolidPilot.Contracts.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary` | Успешно, EXITCODE=0 | 0 | 0 |
| `MSBuild src/SolidPilot.Core/SolidPilot.Core.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary` | Успешно, EXITCODE=0 | 0 | 0 |
| `MSBuild src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary` | Успешно, EXITCODE=0 | 0 | 0 |
| `MSBuild src/SolidPilot.UI/SolidPilot.UI.csproj -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary` | Успешно, EXITCODE=0 | 0 | 0 |
| `MSBuild SolidPilot.sln -t:Rebuild -p:Configuration=Debug -v:m -nologo -clp:Summary` | «Сборка успешно завершена. Предупреждений: 0. Ошибок: 0.» | **0** | **0** |

## 14. Фактические результаты тестирования

Все тесты ниже реально выполнены против собранных бинарников. Реальный KIMI.AI API **не вызывался** — сетевые ответы модели поступали от локального Python mock HTTP/SSE сервера (настоящий `HttpClient` Host делал реальные HTTP-запросы к `127.0.0.1`). Изолированные выборки в базу выполнялись стандартным модулем Python `sqlite3` без изменения данных (кроме специально обозначенных тестов нарушения ограничений, которые делались при остановленном Host на отдельной временной БД с откатом тестовой строки).

### 14.1 Новый набор wire/БД/персистентности (`SqliteWireTests.ps1`)
Финальный непрерывный прогон: **`Total = 24, Failed = 0` (24/24 PASS, код возврата 0)**. Результат сохранён также в `%TEMP%\solidpilot-verify\sqlite\sqlite-wire-results.csv`.

| Проверка задания | Результат | Фактическое значение из прогона |
|---|---|---|
| **Database 1** Создание БД при первом запуске | **PASS (2/2 подтеста)** | (а) Дефолтный путь: до запуска `solidpilot.db` отсутствовал (`Existed before=False`), после старта Host без `SOLIDPILOT_DB_PATH` файл создан в `%LOCALAPPDATA%\SolidPilot\solidpilot.db`, `user_version=1`, `journal_mode=wal`, `integrity_check=ok`, таблицы `Conversations,Messages`, 0 диалогов. (б) Вложенный отсутствующий каталог на `SOLIDPILOT_DB_PATH` создан автоматически вместе с БД. |
| **Database 2** Повторный запуск без повторного создания схемы | **PASS** | Штатный перезапуск Host на том же файле: SQL-определения DDL в `sqlite_master` идентичны (`DDL identical=True`), `user_version=1`, число диалогов не изменилось (`3 → 3`), история сообщений сохранена. |
| **Database 3** Миграции | **PASS (3/3 проверки)** | Миграция `0 → 1` отработала атомарно; повторный запуск на `1` идемпотентен. Защитный тест `user_version=99`: Host не понижает версию и не портит файл (`user_version` остался `99`), CRUD отвечает `OperationFailed` / `StorageUnavailable`, при этом `PingResponse` продолжает работать. |
| **Database 4** Создание диалога | **PASS** | 3 вызова `CreateConversation` по IPC → ровно 3 строки в `Conversations` в независимом чтении SQLite, ответ `ConversationCreated` коррелирован по `RequestId`. |
| **Database 5** Получение списка диалогов | **PASS** | `ListConversations` → `TotalCount=3`, сортировка по `UpdatedUtc DESC` (после переименования диалог переместился на первое место — его `ConversationId` первый в ответе). |
| **Database 6** Получение истории | **PASS** | После 3 пар сообщений (6 строк) `GetConversation` с `Limit=3, Offset=null` вернул последние 3 сообщения с `Sequence = [4,5,6]`, роли `[assistant, user, assistant]`, `TotalMessages=6`, `HasMore=True`. |
| **Database 7** Переименование | **PASS** | `RenameConversation` записал новый заголовок, `TitleManuallySet=1`. Пустой заголовок `'   '` отклонён контролируемым `OperationFailed` с `ErrorCode=InvalidTitle`. Автозаголовок сгенерировался на чистом диалоге (первые 50 символов вопроса, `TitleManuallySet` остался `0`) и **не перезаписал** ручной заголовок другого диалога. |
| **Database 8** Удаление с каскадом | **PASS** | `DeleteConversation` вернул `Deleted=true`, диалог исчез из `Conversations`, количество строк в `Messages` для этого `ConversationId` стало **0** (каскад реально сработал), `PRAGMA foreign_key_check` — **0 нарушений**. |
| **Database 9** Порядок сообщений | **PASS** | Внутри диалога `[Sequence]` строго возрастает без дублей и начинается с 1 (проверено на многотуровых диалогах и контексте из БД). |
| **Database 10** Foreign Keys (+ UNIQUE и целостность) | **PASS (4/4 ограничений)** | На остановленной отдельной БД с `PRAGMA foreign_keys=ON` проверено вставками: `FOREIGN KEY constraint` отклонил сообщение с несуществующим `ConversationId` (`True`), `UNIQUE` отклонил дубль `Sequence` внутри диалога (`True`) и дубль `RequestId` у строк ассистента (`True`). Общий `PRAGMA integrity_check = ok`, `user_version=1`. |
| **Chat persistence 1** Сохранение пользовательского сообщения | **PASS** | Во время активного потока, ещё до `[DONE]`, в БД уже присутствовала строка пользователя со `Status='Completed'` и точным текстом. |
| **Chat persistence 2** Создание AI-сообщения | **PASS** | Одновременно с пользовательской строкой создана строка AI со следующим `Sequence` (`user` и `assistant` идут парами подряд), изначально `Pending`. |
| **Chat persistence 3** Сохранение частичных фрагментов | **PASS** | В середине медленного потока (до завершения генерации!) чтение БД показало у AI-строки `Status='Streaming'`, накопленный частичный `Content` (**21 символ**) и уже отдельно сохранённый `ReasoningContent` (**42 символа**, накопленный на этапе размышлений до текстовых дельт!). |
| **Chat persistence 4** Финализация `Completed` | **PASS** | После потока до `[DONE]` в БД `Status='Completed'`, `Content` точно равен полному тексту (`'Потоковый ответ от KIMI-мока (тест №7)!'`), `FinishReason='stop'`, `Model` фактический (`kimi-k3.1-pro-highspeed`). |
| **Chat persistence 5** Финализация `Cancelled` | **PASS** | По `CancelRequest` IPC-итог `Outcome='Cancelled'`, в БД `Status='Cancelled'`, `FinishReason='cancelled'`, `Content` в БД совпадает с частичным текстом `FullContent`, показанным в IPC (`True`, длина 28 символов), частичный `ReasoningContent` тоже сохранён. Пользовательская строка остаётся `Completed`. |
| **Chat persistence 6** Финализация `Failed` | **PASS (2 сценария)** | HTTP 500 → в БД `Status='Failed'`, `ErrorCategory='ServerError'`, безопасное `ErrorMessage` длиной 100 символов. Битый JSON в SSE → в БД `Status='Failed'`, `ErrorCategory='StreamInterrupted'`, и сохранённый до сбоя частичный текст `Content='до-сбоя'`. |
| **Chat persistence 7** Восстановление `Interrupted` (и Integration 8) | **PASS (2 сценария)** | (а) Жёсткое убийство процесса Host во время потока после чекпоинта: до убийства в БД строка была `Streaming` (частичный текст 63 символа); сразу после убийства частичный текст в БД цел; после запуска нового Host стартовая реконсиляция перевела её в `Status='Interrupted'`, текст побайтово совпадает (`Content match=True`), строк `Pending`/`Streaming` не осталось (0), автоматических повторных HTTP-запросов к модели нет (`+0` POST), `GetConversation` вернул этот ответ со статусом `Interrupted`. (б) Разрыв клиентского pipe без `CancelRequest` → Host немедленно записал `Interrupted` (а не `Cancelled`) с частичным текстом (28 символов), Host продолжил работать. |
| **Chat persistence 8** Сохранение `reasoning_content` | **PASS** | Проверено как в ходе потока, так и на финале: колонка `ReasoningContent` в БД содержит точный `Шаг рассуждения`, в `Content` рассуждения не подмешиваются. |
| **Chat persistence 9** Сохранение `usage` | **PASS** | В завершённой строке БД записаны `PromptTokens=42`, `CompletionTokens=18`, `TotalTokens=60` (из служебного чанка `choices: []` до `[DONE]`). |
| **Chat persistence 10** Многотуровый контекст после перезапуска и централизация лимита в Host | **PASS (2/2 подтеста)** | (а) После перезапуска Host при **пустом массиве `Messages` от клиента** Host построил HTTP `messages` из БД с `system` первым, сохранил порядок из БД, включил ровно **1** Completed ассистента (исключив `Failed` и `Cancelled` реплики ассистента из прошлой истории), и `reasoning_content` прошлого Completed ответа передан (`reasoningForwarded=True`). (б) В БД диалога уже **32** Completed реплики, а в HTTP к модели ушло ровно **25** сообщений (`1 system + 24 user/assistant` по единому лимиту Host `MaxContextMessages = 24`), последним стоит свежий вопрос пользователя (`'контекст тест финал'`). UI-лимит 20 больше нигде не влияет. |
| **Integration.12 (идемпотентность и отсутствие дублей)** | **PASS** | Первый `ChatCompletionRequest` с `RequestId='FIXED-REQ-777'` завершился `Completed` и создал ровно 2 строки (`before=0 → after 1st=2`). Повторная отправка с тем же `RequestId` вернула `ChatCompletionFailed` `Category='DuplicateRequestId'`, число строк в БД **осталось 2** (`after 2nd=2`), и второго HTTP-запроса к модели **не было** (суммарный прирост HTTP POST на оба вызова + проверка несуществующего диалога = ровно `1`). Запрос с несуществующим `ConversationId` вернул `ConversationNotFound` без вставки строк и без HTTP. |
| **Integration 10a** Ошибка SQLite (невозможность открыть файл) | **PASS** | `SOLIDPILOT_DB_PATH` указан на существующий **каталог** с расширением `.db` (открыть файл невозможно): Host стартовал и отвечает на `Ping`, `ListConversations` → `OperationFailed`/`StorageUnavailable`, персистентный чат → `ChatCompletionFailed`/`StorageUnavailable`, обращений к провайдеру **0**. |
| **Integration 10b** Ошибка SQLite во время streaming (внешняя write-блокировка `SQLITE_BUSY`) | **PASS** | Во время длинного потока внешний процесс держит `BEGIN IMMEDIATE` на 7 с. Контрольный `Ping` пришёл **во время блокировки** (управление IPC не заблокировано). Чекпоинт ожидал блокировку и упал по таймауту Busy (в журнале `sqlite_stream_persist_failed`, код `5`) — клиент получил **`PersistenceWarning` (`CheckpointError`)** (ошибка не замаскирована под успех). После снятия блокировки поток продолжил поступать, завершился `Completed`, и финальная строка в БД `Status='Completed'` с полным текстом. |
| **Integration 11** Секрет и содержимое промптов в БД/журналах | **PASS** | Синтетический ключ из изолированной записи Credential Manager проверялся побайтово (`UTF-8` и `UTF-16LE`) в файлах `.db` и `-wal` — **не найден** (`False`); в диагностическом журнале `host-diagnostics.log` не найден (`False`). Поиск образца реального текста пользовательского сообщения (`контекст тест 5`) в диагностическом журнале — **не найден** (`False`, содержимое диалогов в диагностику не пишется). |

### 14.2 Новый набор сквозных тестов WPF UI + SQLite (`SqliteUiTests.ps1`)
Финальный непрерывный прогон: **`Total = 12, Failed = 0` (12/12 PASS, код возврата 0)**. Окно `SolidPilot.UI.exe` запускалось и управлялось реально (UIAutomation), отзывчивость потока UI измерялась напрямую через Win32 `SendMessageTimeout`.

| Проверка задания | Результат | Фактическое значение из прогона |
|---|---|---|
| **UI Integration 1** Создание диалога через UI (+ авто-подъём Host и начального диалога) | **PASS (2/2)** | `Start Host` в UI поднял Host, IPC подключился, сайдбар получил 1 начальный диалог. Нажатие «Новый диалог» на сайдбаре увеличило список `1 → 2`, открыло пустой диалог (0 элементов в истории), строка сразу появилась в БД. |
| **UI переименование (CRUD)** | **PASS** | Ввод через `RenameTitleTextBox` и нажатие «Переимен.» записали `Title='Диалог Альфа (ручное имя)'` и `TitleManuallySet=1` в SQLite. |
| **UI Responsive + блокировка переключения во время генерации** | **PASS** | Во время активного потока UI поток отвечает на Win32-сообщения максимум за **6 мс** (`SendMessageTimeout`); попытка выбрать другой диалог в списке не сменила открытый диалог (остался открыт диалог А, `stayed on dialog A=True`). |
| **UI Integration 4** Отправка/отмена во время streaming | **PASS** | Нажатие «Остановить» в UI привело к статусу «Генерация отменена» и `Status='Cancelled'` в SQLite с частичным ответом (63 символа в этом прогоне). |
| **UI Integration 5 & 6** Открытие ранее сохранённого и переключение между диалогами | **PASS** | Создан второй диалог Бета и выполнен завершённый ответ (`Готово`); переключение обратно на Альфу через список загрузило историю из SQLite с вопросом, отменённым статусом и метками времени `· HH:mm` (`time labels present=True`). |
| **UI Delete с подтверждением (No и Yes) + каскад** | **PASS** | Нажатие «Удалить» → в модальном окне выбор **«Нет»** (Win32 `GetDlgCtrlID=7`, `PostMessage BM_CLICK`): диалог остался в БД (`kept=True`). Повторное «Удалить» → **«Да»** (ID 6): диалог удалён из БД (`gone=True`), осиротевших сообщений в `Messages` осталось **0** (`orphan=0`), UI обновил список. |
| **UI Integration 7** Перезапуск UI, восстановление списка и истории + продолжение многотурового контекста | **PASS** | Штатное закрытие UI завершило и его Host (0 оставшихся процессов Host). Новый экземпляр UI после `Start Host` показал сохранённый список диалогов и восстановил диалог «Диалог Альфа (ручное имя)» из SQLite с его прежними сообщениями (`AlphaRestored=True`). Отправка нового сообщения в восстановленном диалоге завершилась `Готово`, а Host в HTTP к mock-модели передал историю **из SQLite** (`roles=[system,user,user]`: прежний завершённый вопрос пользователя восстановлен из БД — `priorUserFromDB=True`, отменённый ранее ответ ассистента исключён по правилу; свежий вопрос стоит последним — `newLastUser=True`). |
| **UI Integration 9** Обрыв соединения с KIMI.AI (SSE до `[DONE]`) | **PASS** | Сценарий `[mock:truncated]` в окне показал статус прерывания `StreamInterrupted` и баннер ошибки, а в БД строка зафиксирована `Status='Failed'`, `ErrorCategory='StreamInterrupted'` и частичным текстом `'Часть1 Часть2 Часть3'`. |
| **UI Integration 8** Падение Host во время генерации и восстановление через `Start Host` | **PASS** | Процесс Host убит принудительно в момент генерации: UI остался жив и отзывчив, зафиксировал потерю IPC. Нажатие `Start Host` в окне подняло новый Host (`PID` сменился с убитого на `27300`), новый Host выполнил стартовую реконсиляцию БД (`Status='Interrupted'`, частичный текст 35 символов сохранён), а UI автоматически перезагрузил диалог из SQLite и показал пузырёк с заголовком «KIMI.AI — поток прерван (частичный ответ) · ...». |
| **UI Integration 11 & Criterion 17** Отсутствие ключа и работа без SOLIDWORKS | **PASS** | Ключа нет в байтах `.db`, журнале UI и диагностическом журнале (`False` по всем трём). Процессов `SLDWORKS` не запущено (`0`) — весь чат и история работали без SOLIDWORKS. |
| **Штатное закрытие UI после всех сценариев** | **PASS** | `CloseMainWindow` → UI завершился штатно, дочерний Host завершён, оставшихся процессов Host = **0**. |

### 14.3 Регрессионный прогон существующих наборов (на финальных бинарниках, исходные файлы скриптов не менялись)

| Существующий набор | Фактический итог последнего прогона на финальных бинарниках | Примечание |
|---|---|---|
| `WireTests.ps1` (IPC v1) | **PASS: 20 из 20 (`WIRE_EXIT=0`)** | Обратная совместимость IPC v1 подтверждена полностью (Ping, 200 КБ, частичные чтения, отклонения длины 0/-5/2 МБ, версии 99, неизвестных типов, отмена тестовой операции, переподключения, авария и штатный Shutdown). |
| `kimi\ChatIpcMockTests.ps1` (KIMI wire IPC + Credential Manager) | **PASS: 28 из 28 (`KIPC_EXIT=0`)** | Все прежние тесты неперсистентного чата (`PersistToHistory=false` по умолчанию), ошибок HTTP, отмен, таймаутов, ключей, лимитов проходят без изменений. |
| `kimi\ChatUiMockTests.ps1` (WPF KIMI UI на финальной сборке) | **PASS: 17 из 17 (`KUI_EXIT=0`, `CHAT UI MOCK SUMMARY: Total=17, Failed=0`)** | В финальном прогоне прошли **все 17**, включая проверку скорости `Invoke`. *(Прозрачность: в одном из промежуточных запусков в этом же сеансе этот набор и `UiTests.ps1` падали только по пункту длительности UIA `Invoke < 1000 мс` — замерялось ~2007 мс при рабочих сценариях.)* |
| `UiTests.ps1` (технические кнопки IPC v1 на финальной сборке) | **8 из 9 (`UI_EXIT=1`)** | **8 функциональных проверок прошли**, включая Ping, успешную отмену тестовой операции, остановку Host, выживание UI при падении Host, перезапуск Host и закрытие без сирот. **1 пункт не прошёл:** замер времени вызова `Invoke()` кнопок: в этом прогоне `start=..., ping=..., cancel=...` около ~2000 мс при проверке `Invoke < 1000 мс` (`Ping succeeded during operation=True` в этом же пункте — сама функция отработала). |

**Объяснение непостоянной задержки UIA `Invoke` (проверено экспериментально, не скрыто):**
В этом сеансе Windows наблюдались периоды, когда синхронный вызов `InvokePattern.Invoke()` возвращается ровно через ~2000–2015 мс даже после того, как обработчик отработал за 3–20 мс, при `GetForegroundWindow() == NULL` и `SetForegroundWindow() == False` в вызывающем процессе. Чтобы доказать, что причина не в коде `SolidPilot`, мы скомпилировали **отдельное минимальное WPF-приложение из 20 строк с одной кнопкой, вообще не связанное с проектом**, и вызвали на нём `Invoke()` — фактический результат также составил **2012, 2010 и 2014 мс** на 3 вызовах подряд. В то же время прямой запрос к оконному потоку `SolidPilot.UI` через Win32 `SendMessageTimeout` во время активной генерации отвечает за **0–6 мс**, а собственные логи выполнения команд показывают выполнение IPC за **3–10 мс**. Поэтому замедление является особенностью текущего состояния рабочего стола/UIAutomation в сеансе, а не блокировкой UI приложения. Файлы `UiTests.ps1` и `ChatUiMockTests.ps1` я **не изменял и не подгонял** — их фактические статусы на финальном прогоне приведены выше как есть (для `UiTests` — 8/9 с явным указанием непрошедшего таймингового пункта).

### 14.4 Сводка критериев завершения (раздел 12 задания)
1. SQLite автоматически создаётся в LocalAppData — **реализовано и проверено** (свежий файл создан Host в `%LOCALAPPDATA%\SolidPilot\solidpilot.db`).
2. Миграции работают — **реализовано и проверено** в объёме схемы v1 (см. ограничение в §15 про переходы >1).
3. Host единственный владелец базы — **реализовано и проверено** (UI и Core не ссылаются на SQLite, открывают и пишут БД только процессы Host; проверка поиском по коду и `UI` без ссылок на `Core`).
4. UI управляет диалогами через IPC — **реализовано и проверено** (12/12 сквозных UI-тестов).
5. История восстанавливается после перезапуска — **реализовано и проверено** (и UI, и Host — отдельными тестами).
6. Сообщения сохраняются в правильном порядке — **реализовано и проверено** (`[Sequence]` в транзакции + `UNIQUE`).
7. Streaming сохраняется по мере поступления — **реализовано и проверено** (промежуточные чтения SQLite до `[DONE]`).
8. `Cancelled`/`Failed`/`Interrupted` обрабатываются корректно — **реализовано и проверено** (включая различение `Cancelled` от разрыва сессии).
9. `ReasoningContent` сохраняется и используется в контексте — **реализовано и проверено** (накапливается и пишется отдельно во время потока, попадает в контекст завершённых ответов).
10. Ограничение контекста централизовано в Host — **реализовано и проверено** (единый `MaxContextMessages = 24` в `ConversationPersistenceService`/`ChatCommandProcessor`; UI передаёт пустой `Messages`).
11. Существующий `KimiProvider` продолжает работать без переноса логики — **реализовано и проверено** (HTTP/SSE остался в провайдере, изменено только добавление события `ReasoningDelta`).
12. IPC v1 обратная совместимость — **реализовано и проверено** (`WireTests` 20/20, `ChatIpcMockTests` 28/28, `ChatUiMockTests` 17/17 без правок).
13. Четыре проекта и Target Framework сохранены — **подтверждено** (`SolidPilot.sln` не менялся, все 4 проекта собраны на своих TFM).
14. Сборка всех проектов проходит — **подтверждено** (0 ошибок, 0 предупреждений у каждого проекта и Solution).
15. Тесты проходят с фактической фиксацией результатов — **подтверждено** с одной явно описанной оговоркой по тайминговому пункту `UiTests.ps1` (8/9) и невыполненными тестами реального API (см. §15).
16. API-ключ не попадает в SQLite, исходники и журналы — **подтверждено** (побайтовый поиск в файлах БД/WAL, логах и скан исходников).
17. Чат работает без запущенного SOLIDWORKS — **подтверждено** (`SLDWORKS` не запускался, процессов `SLDWORKS` = 0).

---

## 15. Тесты, которые не удалось выполнить, и статусы незавершённого покрытия

1. **[Заблокировано] Проверка против реального KIMI.AI API (`api.moonshot.ai`).** Пользовательский ключ Open Platform не предоставлен. По правилам проекта ключи не извлекались из других источников, настройки Claude Code/Kimi Code не использовались. Поэтому **не выполнялись**: реальный `GET /v1/models` на боевом ключе, реальная авторизация, реальный потоковый и обычный ответ боевой модели, реальная отмена HTTP-потока к боевому серверу и проверка реальных `usage`/`reasoning_content` от платформы. Все проверки модели выполнены на mock HTTP/SSE сервере. Раздел «Реализовано, но не проверено» для реального провайдера — **именно эта часть критериев** (при этом код `KimiProvider` не менялся в логике запросов, поэтому регрессии от SQLite в него не вносилось, кроме события `ReasoningDelta`).
2. **[Реализовано, но не проверено напрямую] Миграции между уже выпущенными версиями схемы выше `1` (например `1 → 2`).** Сейчас существует только одна версия схемы (`CurrentSchemaVersion = 1`). Проверены: первая миграция `0 → 1` на пустом файле, идемпотентность повторного запуска на `1` и защита от версии из будущего (`99` без понижения и без повреждения файла). Переходы со старых версий `1 → 2+` будут появляться только при выпуске следующих версий схемы.
3. **[Реализовано, но отдельный публичный вызов не проверен] Прямые одиночные публичные методы `IMessageRepository.SaveUserMessageAsync` и `IMessageRepository.CreateAssistantMessageAsync` вне составной транзакции.** Оба метода полностью реализованы в `SqliteMessageRepository`, а их SQL исполнение находится в общих внутренних методах `InsertUserCoreAsync` и `InsertAssistantCoreAsync`, которые вызываются и проверяются при каждом атомарном `BeginTurnAsync` в потоке персистентного чата (и проверены десятками успешных вставок в тестах). Однако сами внешние одиночные публичные обёртки вне транзакционной пары напрямую тестовым скриптом не вызывались (ни PowerShell 5.1, ни хост .NET 10 не позволял загрузить сборку `net10.0` напрямую без лишних обёрток). Все остальные операции §6 (список из 12 пунктов) проверялись в реальном исполнении через сервис и IPC.
4. **[Не входило в обязательный тест-объём §11 текущего задания — не реализовано отдельно]** Автоматическое резервное копирование БД (`BackupDatabase`), ротация бэкапов и перенос повреждённого файла в карантин с восстановлением из бэкапа (были в рекомендациях плана прошлого этапа). Обработка повреждённого/недоступного файла в этой реализации проверена на **ошибке открытия файла** (`Integration.10a` — Host жив, `Ping` работает, CRUD/чат получают понятный `StorageUnavailable` и не обращаются к модели, а также `quick_check` при инициализации). Сам механизм карантина и бэкапов в код этой поставки не добавлялся, чтобы не расширять объём за пределы задания без запроса.

## 16. Известные ограничения

1. **История открытого диалога в UI загружается последней страницей по умолчанию (50 сообщений).** Контракт `GetConversation` поддерживает пагинацию (`Limit`/`Offset`, `HasMore` проверено), однако в UI нет кнопки «Загрузить более ранние» — если в диалоге больше 50 сообщений, в окне видны последние 50, а полная история хранится в SQLite и передаётся модели из БД (с лимитом контекста 24). Статус окна явно пишет «сообщений X из Y (показаны последние)».
2. **Правило контекста исключает незавершённые/отменённые/ошибочные ответы ассистента.** В контекст модели идут только `Completed` реплики `user` и `assistant` + `reasoning_content` завершённых ответов ассистента (п. 7 задания). Если пользователь отменил ответ и сразу задал следующий вопрос, вопросы `user` могут идти в контексте подряд (схема сообщений KIMI это допускает; проверено mock-проверками). Частичные отменённые ответы при этом видны пользователю в истории и сохраняются в SQLite.
3. **Точное ограничение контекста — по количеству сообщений (24 на Host, настраивается в `kimi-settings.json` через `MaxContextMessages`), а не по точному токенизатору токенов.** Практический лимит по умолчанию сохранён как 24 сообщения `user/assistant` (п. 7 задания). Очень длинные 24 реплики могут суммарно превысить окно модели — тогда KIMI вернёт HTTP 400, который обработается как `Failed`/`InvalidRequest` с сохранением в историю.
4. **Одна генерация на диалог одновременно.** `BeginTurnAsync` отклоняет второй параллельный запрос на тот же `ConversationId` (`ConversationBusy`), а UI дополнительно ограничивает одну активную генерацию на окно и блокирует переключение/создание/удаление диалога на время генерации. Управляющие `Ping`, `CancelRequest` и чтение других служебных сообщений продолжают обрабатываться во время генерации (проверено).
5. **Даты хранятся строками ISO-8601 UTC (`"O"`) в `TEXT`.** Сортировка и чтение однозначны для UTC, но при смене формата вручную сторонними инструментами лексикографический порядок зависит от одинакового формата строк. Пользователь не должен открывать живую БД сторонними редакторами на запись (внешняя запись блокирует чекпоинты — это обрабатывается через `busy_timeout` и `PersistenceWarning`, но лучше не делать).
6. **База и текст переписки не шифруются** (стандартная открытая SQLite в профиле пользователя). Доступ защищён ACL профиля Windows и тем, что читает/пишет её только Host. API-ключи и другие секреты в БД не сохраняются (проверено побайтовым поиском).
7. **Страничный бюджет и предельный размер одного сообщения.** На проводе страница истории ограничена ~400 000 символов (лимит кадра 1 MiB), одиночные сообщения пользователя ограничены 64 000 символами (валидация на Host до транзакции). Одиночный ответ модели длиннее ~400 К символов в `GetConversation` может усечься на передаче DTO (в самой БД полный текст сохраняется).
8. **Публичные `IMessageRepository` / `IConversationRepository` реализованы в `Core` как чистые интерфейсы**, а SQL находится только в `SqliteConversationRepository` и `SqliteMessageRepository` внутри `ApplicationHost` — это сохраняет независимость Core без пятого проекта и без передачи runtime-объектов SQLite в интерфейсах.
9. **Установка NuGet-пакета требовала доступа к `nuget.org`** при первом `Restore`. Теперь пакеты уже в локальном NuGet-кэше (`%USERPROFILE%\.nuget\packages`), повторные сборки Solution проходят без скачивания. GitHub при этом ни разу не использовался.

## 17. Состояние Git после работы, управляющие документы и фоновые процессы

### Локальный `git status --porcelain=v1 -uall` (финальный фактический вывод)
- **Ветка:** `main` (не менялась).
- **Локальный `HEAD`:** `6553e0f5cfd393513a3bc2a76f4e9b4e6951fab0` (`6553e0f KIMI.AI Integration (этап AI Chat v0.1)`) — **не менялся**.
- **Staged файлов:** **нет** (`git diff --cached` пуст).
- **Изменённые отслеживаемые файлы (` M`):**
  ```text
   M src/SolidPilot.ApplicationHost/AI/KimiProvider.cs
   M src/SolidPilot.ApplicationHost/Chat/ChatCommandProcessor.cs
   M src/SolidPilot.ApplicationHost/Ipc/IpcClientSession.cs
   M src/SolidPilot.ApplicationHost/Ipc/IpcServer.cs
   M src/SolidPilot.ApplicationHost/Program.cs
   M src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj
   M src/SolidPilot.Contracts/Ipc/ChatIpcPayloads.cs
   M src/SolidPilot.Contracts/Ipc/IpcMessageCodec.cs
   M src/SolidPilot.Contracts/Ipc/IpcMessageTypes.cs
   M src/SolidPilot.Core/AI/LlmModels.cs
   M src/SolidPilot.UI/ChatMessageItem.cs
   M src/SolidPilot.UI/Ipc/IpcClient.cs
   M src/SolidPilot.UI/MainWindow.xaml
   M src/SolidPilot.UI/MainWindow.xaml.cs
   M src/SolidPilot.UI/SolidPilot.UI.csproj
  ```
- **Untracked (`??`):** 14 новых файлов `.cs` (список в §12), этот отчёт `SQLite Persistence Implementation Report.md` (untracked) и нетронутый пользовательский `Plan_SQLitePersistenceLayer_ConversationManagement.md` (`??`). Файлы сборки (`bin/`, `obj/`, `.vs/`) игнорируются `.gitignore` и в `git status` отсутствуют. Файлы баз данных в рабочем дереве отсутствуют.

### Подтверждение неизменности четырёх управляющих документов
SHA-256 до начала и после завершения идентичны:
- `CLAUDE.md` — `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`
- `SolidPilot — Project Context.md` — `47f8a826ad5363bd172de8dc5ba957156d528ef27fe97228de782645894066cf`
- `SolidPilot AI Integration Specification.md` — `a1a147089d39d235c3870e34c5c990d5fd529f831a8c59e55926852711f58ea6`
- `SolidPilot Technical Architecture Specification v1.md` — `d1e58345f989974b5ec88dd07e2b336db74c90cc27e492093d8527bdde79d79f`

### Локальные коммиты, удалённые операции и оставшиеся процессы
- **Локальный коммит:** **не создавался** (разрешения на коммит не было). История Git не переписывалась.
- **GitHub/remote:** **не обращался**, `fetch/pull/push` не выполнялись, remote-конфигурация не читалась и не менялась. Единственная внешняя сеть, к которой обращались, — `nuget.org` для разрешённого восстановления `Microsoft.Data.Sqlite` и публичные страницы документации ранее.
- **Оставшиеся процессы:** процессов `SolidPilot.ApplicationHost` и `SolidPilot.UI` после тестов **не осталось** (`0`). Все тестовые записи `SolidPilot.Kimi.ApiKey.Tests` удалены из Windows Credential Manager (`cmdkey /list` — 0 записей `SolidPilot`); боевая запись ключа `SolidPilot.Kimi.ApiKey` нашими тестами не создавалась и не читалась. Дефолтная БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db` штатно создана и пуста (0 диалогов).

---

Работа по заданию остановлена здесь. Следующий шаг за вашим решением: проверка на реальном ключе KIMI.AI Open Platform через UI (ввести ключ в `PasswordBox` → «Сохранить ключ» → «Проверить API» → отправить сообщение) и/или отдельное разрешение на коммит изменений.


