# Report G-3 — SQLite persistence и fail-closed (в объёме Foundation V1: таблица `PilAdapters`)

**Дата:** 28.12.2026.
**Ветка:** `main`.
**Локальный `HEAD` на старте и на завершение:** `06904ee96ccdcaf3940f011ab2a415ac04e47923` (`06904ee G-2.1` — предыдущие этапы приняты и закоммичены пользователем; новых коммитов не создано).

---

## 0. История конфликта планов, обязательной остановки и решение пользователя (п. 2 и п. 13.12)

При получении задания G-3 обнаружено **прямое противоречие** между текстом задания и согласованным планом **`Этап 0. Подготовка Integration Foundation_V1.md`** (и его блоком «Разрешённая граница начала реализации», зафиксированным решением пользователя):

- Текст задания воспроизводил G-3 **исходного до-V1 плана** `Этап 0. Подготовка Integration Foundation.md` (строка 822 и далее — именно на него ссылался п. 1 задания):
  - 9 колонок `PilAdapters` (с `DisplayName`, `SecretCredTarget`, `PackagePath`, `RevokedUtc`);
  - таблица `PilOperations` + индекс `IX_PilOperations_Status`;
  - `SqliteOperationAuditRepository`, `PilIntegrationException`, `PilOperationCoordinator`, recovery операций и правка `ApplicationHost` / `Program.cs`.
- В согласованной редакции **V1** (`_V1.md`) эти решения были ранее **изменены пользователем**:
  - строка **33** (разрешённая граница G-1…G-3): миграция `1 → 2` **только с одной таблицей `PilAdapters` (5 полей)**; строки **962, 975, 977**: ровно 5 полей, отсутствие `PilOperations` (критерий 1 прямо требует, чтобы `SELECT name FROM sqlite_master WHERE name = 'PilOperations'` вернул пусто); строка **1300** и F.5.1: колонки `DisplayName`, `SecretCredTarget`, `PackagePath`, `RevokedUtc` и лишние индексы **убраны** (`RevokedUtc` не нужна — момент отзыва фиксируется в `UpdatedUtc`);
  - строка **39** (блок решения пользователя): в G-1…G-3 **не разрешена правка `Program.cs`** (это часть будущего G-4), строки **34, 964** — то же самое;
  - решение **`OQ-V1-02`** (`_V1.md` строки 15, 43, 969, 980): таблица `PilOperations`, персистентный аудит операций, `PilOperationCoordinator` с гейтом персистентности перед мутациями и реконсиляция `AC-01` **перенесены на этап перед первыми изменяющими CAD-командами**;
  - `PilAdapterRecord` из G-2 (закоммичен вами в `G-2.1`) имеет ровно 5 полей и проверяется принятым тестом G-2 на 5 свойств.

В соответствии с `CLAUDE.md` §15 и п. 2 задания («при противоречии сначала зафиксировать его в отчёте, не устранять расширением архитектуры») я **остановил работу до любого изменения кода**, зафиксировал конфликт в этом файле отчёта (код, схемы и тесты на тот момент не менялись) и запросил решение пользователя через `AskUserQuestion` с тремя вариантами объёма.

**Решение пользователя (выбранный вариант в ответе на вопрос):** **«Сокращённый G-3 по плану V1 (Рекомендуется)»** — строго миграция `1 → 2` только с 5-колоночной `PilAdapters`, `SqliteAdapterRegistryRepository` под уже созданный на G-2 `IAdapterRegistryRepository`, тесты на изолированных временных БД через внешний runner со ссылкой на `ApplicationHost`, **без `Program.cs` хоста, без `PilOperations`, `SqliteOperationAuditRepository` и `PilOperationCoordinator`**.

После этого явного решения пользователя реализация была выполнена в точности в этих границах.

---

## 1. Краткое описание реализации (§13.1)

Реализован сокращённый этап **G-3 Foundation V1** (`_V1.md` строки 958–987 и F.5.1):

- В существующем `SchemaMigrator.cs` версия схемы поднята с `1` до **`CurrentSchemaVersion = 2`**, шаг `0 → 1` сохранён **без изменений** (текст `ApplyVersion1Async` и его транзакция не тронуты), добавлена отдельная ветка транзакционной миграции **`1 → 2`** (`ApplyVersion2Async` + `PRAGMA user_version = 2;` внутри одной транзакции с `Commit` / `Rollback` в `catch`).
- Новая таблица **`PilAdapters`** создаётся ровно по SQL F.5.1 из **5 колонок**, с `CHECK` ограничениями `AdapterKind = 'solidworks'` и `Status IN ('Active', 'Revoked')`, без дополнительных индексов и без таблицы `PilOperations`.
- Создан `SqliteAdapterRegistryRepository.cs` в `ApplicationHost` — реализует существующий интерфейс Core `IAdapterRegistryRepository` через `SqliteConnectionManager` (`RunReadAsync`/`RunWriteAsync`), с соблюдением нерееентерабельного гейта (внутри callback вызывается только приватный `*CoreAsync` с переданными `conn`/`tx`, без вложенных `Run*`).
- Все проверки миграции и репозитория выполняются **исключительно на новых временных БД в `%TEMP%`** с уникальным GUID в имени каталога и с двойным контролем пути. Реальная пользовательская БД, `Program.cs` хоста, `DatabaseInitializer`, `DatabasePaths`, `SqliteConnectionManager` и существующие репозитории диалогов/сообщений не менялись.

## 2. Перечень изменённых и добавленных файлов + переиспользованные компоненты (§13.2, §3)

### Изменены (tracked)
1. `src/SolidPilot.ApplicationHost/Persistence/SchemaMigrator.cs` — `CurrentSchemaVersion = 2`, ветка `version == 1` с собственной транзакцией `1 → 2` и `PRAGMA user_version = 2`, приватный метод `ApplyVersion2Async` (единственная новая таблица `PilAdapters`). Логика `0 → 1`, проверка `version > CurrentSchemaVersion` и отклонение неподдерживаемых шагов не менялись.
2. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj` — добавлена **одна строка** `<ProjectReference Include="..\..\..\..\src\SolidPilot.ApplicationHost\SolidPilot.ApplicationHost.csproj" />` (прямо предусмотрено строкой **965** `_V1.md`: «добавляется ссылка на `ApplicationHost` для вызова публичных классов Persistence»). Основные 4 `.csproj` и `.sln` не менялись, `<PackageReference>` не добавлялся.
3. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — только тестовый код: добавлены `using` (`Microsoft.Data.Sqlite`, `SolidPilot.ApplicationHost.Persistence`), защитное выставление `SOLIDPILOT_DB_PATH` в `%TEMP%` до любых проверок и восстановление в конце, контроль неизменности пользовательской БД по размеру/mtime, новые группы 15 и 16. Все существующие тесты групп 1–14 не изменялись.

### Добавлены (новые файлы)
4. `src/SolidPilot.ApplicationHost/Persistence/SqliteAdapterRegistryRepository.cs` — репозиторий реестра адаптеров (`Get`/`Save` Upsert/`SetStatus`).
5. `Report_G-3 - SQLite persistence и fail-closed.md` — данный отчёт (первоначально использован для фиксации конфликта по п. 2, после вашего решения переписан как итоговый отчёт с сохранением истории раздела 0).

### Что переиспользовано и почему (§3)
- **`SqliteConnectionManager` (не редактировался, используется напрямую):** инкапсулирует строку подключения (`Mode = ReadWriteCreate`, `Cache = Private`, `Pooling = true`), `PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;`, транзакции `BEGIN IMMEDIATE` (`BeginTransaction(false)`) с `Commit` при успехе и `Rollback`+`Dispose` при ошибке, единый процессный `SemaphoreSlim` гейт и статический хелпер `UtcNowIso()` (формат `"O"`). Принимает в конструкторе **явный путь к файлу**, поэтому тесты передают ему только проверенный путь во временном каталоге `%TEMP%`.
- **`DatabaseInitializer` (не редактировался, вызывается в тестах):** переиспользован как штатный вход инициализации БД — включает WAL (с проверкой `journal_mode == 'wal'`), `synchronous = NORMAL`, вызывает `SchemaMigrator.MigrateAsync` и проверяет `PRAGMA quick_check == 'ok'`.
- **`DatabasePaths` (не редактировался):** использованы константа `TestPathEnvironmentVariable` (`SOLIDPILOT_DB_PATH`), метод `ResolveDatabasePath()` (который читает env-переменную при каждом обращении — это проверено и использовано для защитной сверки пути) и `GetDefaultDatabasePath()` (для проверки, что тестовый путь ей **не равен**).
- **Конвенция репозиториев Host из `SqliteConversationRepository.cs`:** публичный `sealed class` в `SolidPilot.ApplicationHost.Persistence`, реализующий интерфейс из `Core` (поэтому Core по-прежнему не знает о SQLite и не ссылается на `Contracts`), параметризованные команды `$param` и обёртки `RunReadAsync`/`RunWriteAsync` над внутренними методами, принимающими `conn`/`tx`.
- **Модель и контракт Core из G-2 (`IAdapterRegistryRepository`, `PilAdapterRecord`, `PilAdapterStatuses`):** переиспользованы **без каких-либо изменений** в Core. Это сохранило независимость Core от SQLite и зелёный тест G-2 на ровно 5 свойств модели.
- **`Microsoft.Data.Sqlite` версии 10.0.16:** уже объявлен в `ApplicationHost.csproj`. Новых прямых пакетных ссылок нигде не добавлено; во внешний runner транзитивно из `ApplicationHost` пришли те же уже используемые пакеты (`Microsoft.Data.Sqlite` 10.0.16, `Microsoft.Data.Sqlite.Core` 10.0.16, `SQLitePCLRaw.*` 2.1.14 — версии не менялись, скачиваний новых пакетов не требовалось, сборка шла с `--ignore-failed-sources`).

## 3. Описание миграции v1 → v2 (§13.3)

- **Точный DDL новой таблицы (F.5.1 `_V1.md`, без изменений строк):**
  ```sql
  CREATE TABLE PilAdapters (
      AdapterId TEXT NOT NULL PRIMARY KEY,
      AdapterKind TEXT NOT NULL CHECK (AdapterKind = 'solidworks'),
      Status TEXT NOT NULL CHECK (Status IN ('Active', 'Revoked')),
      CreatedUtc TEXT NOT NULL,
      UpdatedUtc TEXT NOT NULL
  );
  ```
  Всего **5 колонок**. Дополнительных колонок (`DisplayName`, `SecretCredTarget`, `PackagePath`, `RevokedUtc`), дополнительных индексов и внешних ключей нет. Таблица `PilOperations` **не создаётся**.
- **Атомарность шага `1 → 2`:** в `MigrateAsync` добавлена ветка `else if (version == 1)` по образцу существующей ветки `0 → 1`. Внутри `using (var tx = conn.BeginTransaction(false))` выполняются `ApplyVersion2Async(conn, tx, cancellationToken)` (с явным `cmd.Transaction = tx`) и `PRAGMA user_version = 2;` (с `pragma.Transaction = tx`), затем `tx.Commit()`. В `catch` вызывается `try { tx.Rollback(); } catch { }` и перебрасывается исходное исключение. `PRAGMA user_version` в SQLite транзакционен — проверено реальным прогоном отката.
- **Сохранение `0 → 1` и идемпотентность:** метод `ApplyVersion1Async` и порядок создания `Conversations`, `Messages` и индексов не менялись ни в одной строке. При `user_version` уже равной `2` цикл `while (version < CurrentSchemaVersion)` не исполняется — `MigrateAsync` сразу возвращает `2` без единой команды записи.
- **Некорректные и будущие версии:** при `version > CurrentSchemaVersion` по-прежнему выбрасывается `InvalidOperationException` с точным текстом `"Database schema version " + version + " is newer than supported 2."` (проверено на `user_version = 3` — данные и `user_version` не меняются). Для отрицательных/неподдерживаемых шагов цикл завершается `else` с `InvalidOperationException("Unsupported schema migration step from version ...")` — поведение не ослаблено.

## 4. Описание репозитория `SqliteAdapterRegistryRepository` (§13.4)

Реализует `SolidPilot.Core.Integration.IAdapterRegistryRepository` (существующий интерфейс G-2, не менялся):

- **`GetAdapterAsync(string adapterId, CancellationToken)`** → `PilAdapterRecord` или `null`:
  - при `null`/пустой/пробельном `adapterId` сразу возвращает `null` без обращения к SQL;
  - иначе выполняет через `RunReadAsync` параметризованный `SELECT AdapterId, AdapterKind, Status, CreatedUtc, UpdatedUtc FROM PilAdapters WHERE AdapterId = $id;` (вызов приватного `GetCoreAsync(conn, tx: null, id, ct)`); при отсутствии строки возвращает `null`.
- **`SaveAdapterAsync(PilAdapterRecord record, CancellationToken)`** — создание или обновление (**Upsert**, как прямо указано в `_V1.md` строке 973: «операции `Get`/`Upsert`/`SetStatus`»):
  - проверяет `record != null` (`ArgumentNullException`) и `!string.IsNullOrWhiteSpace(record.AdapterId)` (`ArgumentException`, чтобы не создавать пустой первичный ключ);
  - `CreatedUtc`/`UpdatedUtc` берутся из переданной записи (если пустые — подставляется текущее время UTC `SqliteConnectionManager.UtcNowIso()` в формате `"O"`);
  - выполняется в одной транзакции `RunWriteAsync`:
    `INSERT INTO PilAdapters (...) VALUES (...) ON CONFLICT(AdapterId) DO UPDATE SET AdapterKind = excluded.AdapterKind, Status = excluded.Status, UpdatedUtc = excluded.UpdatedUtc;`
    При обновлении исходный `CreatedUtc` сохраняется (не затирается), число строк остаётся 1 (дубль строки с тем же PK не создаётся). Это поведение явно зафиксировано и отдельно отмечено как отклонение от текста до-V1 задания в разделе 12.
  - **`AdapterKind` и `Status` намеренно НЕ подменяются и не «исправляются» в коде** — они передаются в параметры SQL как есть, чтобы ограничения `CHECK` в SQLite реально отклоняли чужие `AdapterKind` и `Status` (требование критерия 3 `_V1.md`, строка 977). При нарушении `CHECK` SQLite выбрасывает `SqliteException` (`SqliteErrorCode = 19`, `SQLITE_CONSTRAINT`), а `SqliteConnectionManager` откатывает транзакцию — частичных изменений существующей записи не остаётся.
- **`SetAdapterStatusAsync(string adapterId, string status, CancellationToken)`** → `bool`:
  - меняет только `Status` и `UpdatedUtc` (`SET Status = $status, UpdatedUtc = $updated WHERE AdapterId = $id`) через `RunWriteAsync`; момент отзыва записывается в `UpdatedUtc` (как указано в F.5.1: колонка `RevokedUtc` не вводится);
  - возвращает `true` при обновлении строки и **`false` при отсутствии записи** (при `null`/пустом `adapterId` тоже возвращает `false`); **никогда не вставляет новую строку** и не восстанавливает удалённый или отсутствующий адаптер;
  - неверный `Status` (не `Active`/`Revoked`) отклоняется `CHECK` SQLite с `SqliteException` и откатом прежнего `Status`.
- **Секреты и нерееентерабельный гейт:** ни один SQL-запрос не пишет секреты, `PairingGrant`, nonce или HMAC (схема физически содержит только 5 колонок метаданных). Внутри callback `RunWriteAsync`/`RunReadAsync` не вызываются публичные `Run*Async` — только `conn.CreateCommand()` с `cmd.Transaction = tx` (и приватный `GetCoreAsync`). Все тесты вызывают репозиторий с `CancellationToken` по таймауту 15 с (правило безопасных проверок `_V1.md` строка 987).

## 5. Последовательность Pending → Dispatched → terminal (§13.5)

**В сокращённом объёме V1 G-3 НЕ реализуется — по вашему явному решению после остановки на конфликт (см. раздел 0 и 12).**
- Таблица `PilOperations` и статусы `Pending`/`Dispatched` в схеме V1 отсутствуют (тест группы 15 прямо подтверждает, что записи `PilOperations` в `sqlite_master` нет).
- Жизненный цикл операций в Foundation V1 проверяется только в памяти текущей сессии через уже принятый вами на G-2 класс `PilSessionOperationRules` (его поведение в этой задаче **не менялось** — группа 13 тестов 191/191 зелёная: терминальность `Completed`/`Cancelled`/`Interrupted`/`Failed`, защита `Interrupted` от позднего `Completed`, запрет автоповтора).
- Персистентный учёт операций (`Pending` до отправки в транспорт, `AC-01`) перенесён согласованным решением `OQ-V1-02` на этап **до появления первых изменяющих CAD-команд**. Подменять его «временной» таблицей было прямо запрещено `_V1.md` (строка 980).

## 6. Подтверждение fail-closed (§13.6)

Поскольку `PilOperationCoordinator` с транспортом и гейтом записи `Pending` в сокращённый G-3 по V1 **не входит** (решение пользователя по разделу 0, `_V1.md` строки 978 и 983), проверка `bridgeSendCount == 0` через координатор здесь не заявляется и не подделывается. Что фактически реализовано и доказано тестами на уровне G-3 V1:

1. **Изменяющие и неизвестные команды запрещаются вне зависимости от состояния БД (Fail-Closed на уровне политики Core):**
   - `PilCommandClassifier` и `PilPermissionPolicy` не знают о существовании SQLite (Core не ссылается на `Microsoft.Data.Sqlite`, проверено ранее и подтверждено пустым графом зависимостей Core).
   - Принятые регрессионные группы 11–14 (включая G-2.1) проверили в этом же прогоне: `Mutating` и `Unknown` возвращают `Deny` безусловно; незарегистрированный адаптер, невалидный `AdapterId`, `Revoked` или не-`Ready` сессия возвращают `Deny` — политика не «доверяет по памяти прошлой проверки».
2. **Надёжность транзакционного хранения и отказ при сбое БД (проверено на реальном SQLite во временных файлах):**
   - Ошибка `CREATE TABLE PilAdapters` внутри транзакции миграции выбросила исключение `SqliteException`, откатила транзакцию целиком: `user_version` остался `1`, таблица частично не создана, `Conversations`/`Messages` нетронуты — ошибка **не замаскирована под успех**.
   - Ошибка `CHECK` при записи/обновлении адаптера выбросила `SqliteException` и откатила транзакцию `RunWriteAsync` — прежняя запись осталась в исходном статусе `Active`, лишние строки не вставлены.
3. **Ограничение (по плану V1):** проверка Fail-Closed поведения Host при недоступной тестовой БД на канале сессии (`Revoked` перечитывается из репозитория перед командой, запрет сессии в `Ready` при недоступной SQLite) запланирована на **G-4/G-5** (`_V1.md` строка 978), которые сейчас **не разрешены** и не выполняются.

## 7. Описание recovery при запуске (§13.7)

**В сокращённый G-3 по V1 recovery операций при запуске `ApplicationHost` не входит:**
- `Program.cs` `ApplicationHost` **не изменялся** (запрет строки 39 `_V1.md` — правка `Program.cs` относится к G-4 и требует отдельного разрешения; правило строки 964). Хостовый бинарник `SolidPilot.ApplicationHost.exe` в тестах **не запускался**.
- Таблицы незавершённых операций в БД на Foundation V1 нет, поэтому при старте Host нет персистентных `Pending`/`Dispatched` строк для recovery (состояние активных операций хранится только в памяти текущей сессии и исчезает с процессом — F.5.4, строка 770 `_V1.md`).
- Что проверено тестами в части повторного старта хранения:
  - повторный вызов `DatabaseInitializer.InitializeAsync` и `SchemaMigrator.MigrateAsync` на уже мигрированной v2 БД идемпотентен — существующие записи `PilAdapters`, `Conversations` и `Messages` не меняются и не удаляются;
  - статус `Revoked` записи адаптера переживает закрытие соединений, `SqliteConnection.ClearAllPools()` и повторное открытие нового `SqliteConnectionManager` (имитация перезапуска Host/хранилища на тестовом файле) — отозванная запись **не сбрасывается** в `Active`.

## 8. Перечень тестов, команды запуска и фактические результаты (§13.8, §12)

Все тесты запускались локально. Ни один бинарник `ApplicationHost.exe` в боевом режиме не стартовал.

### Команды сборки (фактически выполнены, по `.csproj` вне `.sln`)
1. `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - **Результат:** успешно, **exit code = 0, Предупреждений: 0, Ошибок: 0**.
2. `dotnet build src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - **Результат:** успешно, **exit code = 0, Предупреждений: 0, Ошибок: 0**.
3. `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - **Финальный результат:** успешно, **exit code = 0, Предупреждений: 0, Ошибок: 0**.
   - *(После последних правок тестового кода сборка `Core` и `ApplicationHost` также повторена отдельно — обе снова exit 0, 0 предупреждений, 0 ошибок.)*

**Честная история промежуточных неудач тестовой обвязки (исправлены, на логику миграции/репозитория не влияли):**
1. Первая сборка runner завершилась с 3 ошибками компиляции только в новом тестовом коде:
   - `CS0176`: обращение к `const SchemaMigrator.CurrentSchemaVersion` через `new SchemaMigrator().CurrentSchemaVersion` (заменено на статическое `SchemaMigrator.CurrentSchemaVersion`);
   - `CS1674` (2 места): `using (var mgr = ...)` для `SqliteConnectionManager`, который не реализует `IDisposable` (проверено исходником: он открывает и закрывает соединения внутри `using` на каждую операцию `Run*`; обёртки `using` вокруг менеджера убраны, очистка пулов делается явным `SqliteConnection.ClearAllPools()`).
2. Первый полный прогон тестов дал **Passed = 2118, Failed = 2, Total = 2120, exit code = 1**: в группе 15 дважды сработало одно ошибочное ожидание в тесте — тест искал строку с `Id = 'msg-1'`, тогда как генератор фикстуры создавал ID форматом `D2` (`'msg-01'`). При этом проверки `user_version = 2`, `PilAdapters` пустая и `COUNT(*)` = 2 диалога / 3 сообщения прошли уже тогда, а все 29 проверок репозитория (группа 16) прошли с первого раза, и все временные папки удалились без ошибки. В тесте исправлено `'msg-1'` → `'msg-01'` (код миграции и репозитория не менялся).
3. Повторный полный прогон после исправления — **2124/2124 passed, 0 failed, exit code = 0**.

### Команда запуска тестов и точные результаты
Команда (выполнялась напрямую исполняемым файлом runner, без запуска `ApplicationHost`):
`./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`
Результат последнего полного прогона: **`SUMMARY: Passed = 2124, Failed = 0, Total = 2124`**, `TESTS_EXIT_CODE = 0`.

| Группа | Passed | Failed | Что проверено |
|---|---|---|---|
| 1–8 (G-1 базовые) | 881 | 0 | Реестр типов, PreAuth, направления, статусы, структура DTO, round-trip, независимость кодека, framing — без регрессий |
| 9. Обязательные поля, GUID, `Capabilities` | 667 | 0 | G-1 валидация на приёме — без регрессий |
| 10. Необязательность nonce/proof (п. 909) | 76 | 0 | G-1.3 — без регрессий |
| **Подытог G-1 (группы 1–10)** | **1674** | **0** | |
| 11–13. G-2 (классификатор, политика, состояния/модели/зависимости Core) | **315** | **0** | Включая неизменность `PilAdapterRecord` из 5 полей и независимость Core от SQLite/Contracts |
| 14. G-2.1 усиление Core policy | **62** | **0** | Все проверки закрытого allowlist, `AdapterId` и диагностики прошли |
| **Подытог G-2 + G-2.1 (группы 11–14)** | **377** | **0** | |
| 15. **G-3: миграция SQLite v1→v2 на временных БД** | **42** | **0** | Свежая БД в v2 (ровно 3 пользовательские таблицы, `PilOperations` отсутствует, ровно 5 колонок `PilAdapters` с `TEXT`/`NOT NULL`/PK `AdapterId`, нет пользовательских `CREATE INDEX` на `PilAdapters`, `quick_check = ok`, `foreign_key_check` пуст); миграция реальной v1 БД с 2 Conversations и 3 Messages в v2 с сохранением всех строк и точного `Content`/`Status`; идемпотентность повторного `MigrateAsync`/`InitializeAsync`; отказ на `user_version = 3` с точным сообщением и без даунгрейда; полный откат при искусственной ошибке внутри транзакции `1 → 2` (конфликт с `VIEW PilAdapters`) — `user_version` остаётся 1, частичной таблицы нет |
| 16. **G-3: `SqliteAdapterRegistryRepository` на временных БД** | **29** | **0** | Save/Get/Upsert/SetStatus; отсутствующий адаптер (`Get` → `null`, `SetStatus` → `false` без создания строки); смена `Active → Revoked` с обновлением `UpdatedUtc` и сохранением `CreatedUtc`; персистентность `Revoked` через закрытие, `ClearAllPools` и открытие нового менеджера соединений (2 последовательных открытия); Upsert не плодит строк; ограничения `CHECK` отклоняют неверный `AdapterKind` (`autocad`, `solidworks2019`, `null` по `NOT NULL`) и `Status` (`Pending`, `Suspended`) с `SQLITE_CONSTRAINT` (`SqliteErrorCode = 19`) и полным откатом прежнего статуса; схема не содержит колонок секретов |
| Контрольный тест вне групп после завершения всех групп | **2** | **0** | `Check` + завершение `RunTest`: пользовательская БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db` не изменялась за время работы runner (проверены размер и `LastWriteTimeUtc` до и после; если файла не было — проверено, что не появился) |
| **ИТОГ** | **Passed = 2124** | **Failed = 0** | **Total = 2124, Skipped = 0 (механизма пропуска в runner нет)** |

## 9. Подтверждение изоляции тестовых БД (§13.9, §10)

Изоляция обеспечена несколькими независимыми слоями, каждый из которых проверен в коде и тестах:

1. **Выставление `SOLIDPILOT_DB_PATH` до любого обращения к БД:** первая строка `Main` после настройки кодировки консоли сохраняет прежнее значение переменной и ставит `Environment.SetEnvironmentVariable("SOLIDPILOT_DB_PATH", guardDbPath)` на файл в новом GUID-каталоге внутри `Path.GetTempPath()`. В конце работы runner прежнее значение env восстанавливается.
2. **Уникальная новая папка на каждый тестовый сценарий (`G3TempDb`):**
   - имя папки — чистый 32-символьный GUID в формате `"N"` (`Guid.NewGuid().ToString("N")`), расположенный **непосредственно внутри `Path.GetTempPath()`**;
   - перед созданием проверяется: полный путь начинается с `Path.GetFullPath(Path.GetTempPath())` и не равен самому корню temp; папка не лежит внутри `%LOCALAPPDATA%\SolidPilot`; имя проходит `Guid.TryParseExact(folderName, "N", ...)`; `Directory.Exists(dir)` и `File.Exists(dbPath)` до создания равны `false`.
3. **Проверка маршрутизации `DatabasePaths.ResolveDatabasePath()`:** каждый `G3TempDb` в конструкторе дополнительно выставляет `SOLIDPILOT_DB_PATH` на свой собственный `test.db`, вызывает `DatabasePaths.ResolveDatabasePath()` и проверяет, что разрешённый полный путь **равен** этому временному файлу и **не равен** `DatabasePaths.GetDefaultDatabasePath()`. Любое отклонение выбрасывает `InvalidOperationException` **до** создания/открытия SQLite-файла. В `Dispose` прежнее значение env каждого `G3TempDb` восстанавливается.
4. **Передача явного пути в `SqliteConnectionManager`:** репозиторий, инициализатор и мигратор в тестах работают только через `new SqliteConnectionManager(temp.DatabasePath)` с уже проверенным путём из п. 2–3. Файл v1-фикстуры создаётся напрямую по этому же проверенному пути через вызов реального производственного `ApplyVersion1Async` (через рефлексию, чтобы не трогать и не дублировать DDL v1).
5. **Удаление временных БД только после проверки пути и `ClearAllPools()`:**
   - `SqliteConnectionManager` не реализует `IDisposable`, но каждое открытое соединение внутри него создаётся и закрывается в `using` на каждую операцию — поэтому после завершения каждого `await`/`.GetAwaiter().GetResult()` открытых соединений из менеджера не остаётся;
   - перед удалением вызывается `SqliteConnection.ClearAllPools()` (и все соединения, созданные напрямую в тестах, обёрнуты в `using` и уже закрыты);
   - метод удаления `DeleteOnlyVerifiedG3TempDir` повторно проверяет: непустой путь, `Path.GetFullPath` начинается с `Path.GetTempPath()`, последняя папка — валидный GUID в формате `N` (защита от удаления корня temp и любых не-GUID папок). Только после этого выполняется `Directory.Delete(fullDir, true)`.
   - **Фактический результат очистки:** все 7 использованных блоков `using (var temp = new G3TempDb())` завершились без единого исключения из `Dispose` (если бы `ClearAllPools`/удаление не справились с заблокированным файлом Windows, `Directory.Delete` выбросил бы исключение — ни одной ошибки удаления в прогоне не возникло). Временные `.db`/`-wal`/`-shm` файлы удаляются вместе со своими папками.

## 10. Подтверждение отсутствия обращения к пользовательской БД, Credential Manager и SOLIDWORKS (§13.10)

- **Пользовательская БД (`%LOCALAPPDATA%\SolidPilot\solidpilot.db`):** ни разу не открывалась на чтение или запись и не мигрировалась. Это гарантируется тем, что:
  - `SOLIDPILOT_DB_PATH` указывает только на временные файлы в `%TEMP%` начиная с первой инструкции `Main`;
  - все объекты `SqliteConnectionManager` и `new SqliteConnection(...)` создаются исключительно с явными путями `temp.DatabasePath` из проверенных GUID-папок `%TEMP%`;
  - исполняемый файл `SolidPilot.ApplicationHost.exe` (который штатно открывал бы пользовательскую БД при обычном запуске) **не запускался** — тесты вызывали только публичные классы `SchemaMigrator`, `DatabaseInitializer`, `SqliteConnectionManager`, `SqliteAdapterRegistryRepository` внутри своего тестового процесса;
  - дополнительно в конце runner выполнен и **прошёл** контрольный тест, сравнивающий размер файла и время `LastWriteTimeUtc` `%LOCALAPPDATA%\SolidPilot\solidpilot.db` (если он существует) или подтверждающий его отсутствие до и после работы runner — файл побайтово по размеру и времени последней записи не тронут.
- **Windows Credential Manager:** не открывался, не вызывался. `WindowsCredentialStore` и `CredRead`/`CredWrite` в тестах и новом коде не используются. Секреты нигде не читались, не создавались и не записывались (в `PilAdapters` нет колонок секретов — проверено `PRAGMA table_info`).
- **SOLIDWORKS, COM, Bridge, AddIn:** не запускались и не вызывались. Named Pipe серверы и IPC серверы не стартовали. Pairing и HMAC не реализовывались и не выполнялись. Реальные записи Pairing в БД не создавались — строки в тестах являются исключительно техническими тестовыми данными для проверки SQL и ограничений `CHECK` на изолированной БД (что прямо разрешено `_V1.md` строкой 977).
- **Git / GitHub:** `commit`, `add`, `push`, `fetch`, `pull`, `merge`, операции с удалёнными репозиториями не выполнялись. Управляющие документы (`CLAUDE.md`, оба плана `.md`, спецификации) и `.sln` и 4 основных `.csproj` побайтово не изменены (SHA-256 сверены, см. ниже).

## 11. Известные ограничения и нерешённые проблемы (§13.11)

- **Несовместимость нового бинарника v2 со старым чтением БД (важно для эксплуатации):** как честно предупреждает сам план (`_V1.md` строка 40), после обновления `CurrentSchemaVersion` до `2` **старое** ранее собранное приложение/Host с `CurrentSchemaVersion = 1`, открыв БД с `user_version = 2`, выбросит ошибку «Database schema version 2 is newer than supported 1.». Поэтому: миграция v2 проверена **только на временных БД**; новый собранный `ApplicationHost` **нельзя запускать на реальной пользовательской БД без вашего отдельного решения** (и с учётом обратной совместимости/бэкапа). В этой задаче этого запуска не было.
- **Подключение к живому Host отложено на G-4 (по V1):** `SqliteAdapterRegistryRepository` реализован и проверен, но пока никем в `ApplicationHost` при старте не инстанцируется (`Program.cs` не менялся — разрешённая граница). Проверка `Status` адаптера перед входом в `Ready` и перед каждой командой по репозиторию, а также Fail-Closed поведение на канале при недоступной БД — задачи G-4 (и G-4/G-5 не разрешены до вашего отдельного указания после приёмки G-3).
- **Персистентный аудит операций и гейт `Pending` до мутаций отложены (`OQ-V1-02`):** они не реализованы намеренно. Перед появлением первых изменяющих CAD-команд их реализация (и `AC-01` реконсиляция) остаётся обязательным отдельным этапом. Требование `AC-01` не отменено.
- **Происхождение реальных записей `PilAdapters`:** репозиторий предоставляет методы хранения (`Save` Upsert / `SetStatus`), но в боевой архитектуре V1 вызывать их для создания или отзыва доверия должны только утверждённые потоки Pairing/отзыва доверия внутри Host (`_V1.md` строки 552, 715) — а не произвольные внешние сообщения. Контроль этого правила относится к будущим этапам Pairing/G-4, в G-3 по плану проверяется только механика SQL и ограничения `CHECK`.
- **Метод `Upsert` vs отзыв доверия:** `SaveAdapterAsync` по контракту строки 973 делает Upsert поля `Status` по переданной записи. Безопасность от «молчаливого сброса `Revoked` через повторный Save» должна обеспечиваться на вызывающем уровне (запрет вызывать `Save` с `Active` в обход процедуры Pairing, используя для проверки доверия `Get` + `Status` перед входом/командой). Если хотите, чтобы сам репозиторий жёстко блокировал переход `Revoked → Active` через `SaveAdapterAsync`, это можно сделать отдельной маленькой корректировкой при следующем указании (сейчас не менялось, чтобы строго следовать «Upsert» строки 973).
- **`SqliteConnectionManager` не закрывается через `Dispose`:** менеджер держит `SemaphoreSlim`, но не реализует `IDisposable` (файл не редактировался по требованию строки 963 `_V1.md`). Это штатная существующая конструкция — соединения освобождаются на каждой операции, а для тестов с пулами использован `SqliteConnection.ClearAllPools()`.

## 12. Отдельный список отклонений от плана и от исходного текста задания (§13.12)

### 12.1. Отклонения от исходного текста задания G-3 — санкционированы вашим выбором при остановке на конфликт
Это отклонения от текста, присланного в задании, но они **совпадают с вашим решением** «Сокращённый G-3 по плану V1» (AskUserQuestion) и с `_V1.md`:
1. `PilAdapters` создана из **5 колонок**, а не из 9 колонок (не введены `DisplayName`, `SecretCredTarget`, `PackagePath`, `RevokedUtc`). Момент отзыва фиксируется в `UpdatedUtc`.
2. Таблица **`PilOperations` и индекс `IX_PilOperations_Status` не создаются** (и тест проверяет их отсутствие — наоборот относительно §11.1 присланного текста).
3. Не созданы файлы `SqliteOperationAuditRepository.cs`, `PilIntegrationException.cs`, `PilOperationCoordinator.cs` и `IOperationAuditRepository`.
4. Не реализованы гейт персистентного `Pending` перед транспортом, `ModelStateUnknown`, тесты `bridgeSendCount == 0` через координатор и recovery операций `Pending/Dispatched → Interrupted` в БД (их заменяет на данном этапе только ранее принятый in-memory `PilSessionOperationRules`, не менявшийся в G-3).
5. **`Program.cs` `ApplicationHost` не подключался и не менялся** (вместо §9 и §8 присланного текста) — репозиторий и инициализатор вызываются напрямую в тестовом коде runner (прямо допускается строкой 964 `_V1.md`).
6. **`SaveAdapterAsync` выполняет Upsert по `AdapterId`**, а не выбрасывает исключение на дубликат — так прямо названо в `_V1.md` строке 973 («Get/Upsert/SetStatus»). Отсутствие дубля строки в БД при повторном `Save` проверено тестом. При отсутствии записи `SetAdapterStatusAsync` возвращает `false` и строку не создаёт.

### 12.2. Отклонения от `Этап 0. Подготовка Integration Foundation_V1.md`
Существенных отклонений по объёму G-3 V1 **нет** — все 4 критерия готовности раздела G-3 V1 (строки 975–978) выполнены в части, относящейся к G-3 (критерий 4 проверяет независимость классификатора от БД, что подтверждено зелёными тестами Core в этом же прогоне, а отложенная на G-4/G-5 проверка на pipe не выполнялась и не заявляется). Фиксируются только следующие нюансы интерпретации текста плана:
1. **Ссылка на `ApplicationHost` в тестовом runner `.csproj` (строка 965 против общей формулировки строки 39):** в блоке строки 39 написано широко «правка … существующих `.csproj` … не разрешены», однако конкретный раздел G-3 (строка 965) и выбранный вами вариант прямо предписывают добавить `<ProjectReference>` на `ApplicationHost` в существующий внешний тестовый runner (другого способа обратиться из runner к `public` классам Persistence не существует, новые проекты запрещены). Применено конкретное указание строки 965 **только к внешнему тестовому `.csproj`**: `.sln` и все 4 `.csproj` четырёх основных проектов побайтово не изменены (SHA-256 ниже).
   - Следствие: в `project.assets.json` runner после `restore` появились транзитивные пакеты из `ApplicationHost` (`Microsoft.Data.Sqlite` `10.0.16` и его существующие транзитивные зависимости `SQLitePCLRaw` `2.1.14`) — **ни одна новая версия или новый `PackageReference` не добавлялся**, использованы только те версии, которые уже объявлены в `ApplicationHost.csproj` и присутствуют в локальном NuGet-кэше.
2. **Проверка количества таблиц в `sqlite_master` (строка 975):** в плане написано «существуют ровно четыре таблицы `Conversations`, `Messages`, `PilAdapters` и `sqlite_sequence`/системные объекты при их наличии». Поскольку схема v1 не использует `AUTOINCREMENT`, системная таблица `sqlite_sequence` фактически не создаётся (и создавать её искусственно было бы неправильно). Тест проверяет точное равенство множества пользовательских таблиц (`type = 'table' AND name NOT LIKE 'sqlite_%'`) ровно трём именам `{Conversations, Messages, PilAdapters}` и отсутствие `PilOperations` — что и является целью критерия.

### 12.3. Контрольные хэши (подтверждение неизменности запрещённых файлов)
- `SolidPilot.sln` — `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4` (не изменился)
- `src/SolidPilot.Core/SolidPilot.Core.csproj` — `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838` (не изменился)
- `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` — `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0` (не изменился)
- `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` — `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619` (не изменился)
- `src/SolidPilot.UI/SolidPilot.UI.csproj` — `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92` (не изменился)
- `src/SolidPilot.ApplicationHost/Program.cs` — `f0bae6fabc27d434e69ffae9311cea08b74d2e9a1a2487a0e2fc04100bb16def` (файл в `git diff` отсутствует — не редактировался)
- `CLAUDE.md` — `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef` (не изменился)
- `Этап 0. Подготовка Integration Foundation_V1.md` — `ff8d0d69c80363834a328460d7e95da50fba96dec519ea7735af5049896862a0` (не изменился)
- `Этап 0. Подготовка Integration Foundation.md` — `9dfd5a0b1f9d8f13572d1016594444e3b4a0e36d50151e30d629b38d42752704` (не изменился)
- Все файлы в `src/SolidPilot.Contracts/`, `src/SolidPilot.Core/` и `src/SolidPilot.UI/` — в `git diff` **отсутствуют** (не изменены). Не редактировались также `SqliteConnectionManager.cs`, `DatabaseInitializer.cs`, `DatabasePaths.cs` и существующие репозитории диалогов/сообщений.

## 13. Итоговый `git status` и состояние Git

- Ветка: `main`. Локальный `HEAD = 06904ee96ccdcaf3940f011ab2a415ac04e47923` (не менялся — коммитов не создавалось, индекс не менялся, `git diff --cached` пуст).
- Untracked-файлы — ровно два: новый `src/SolidPilot.ApplicationHost/Persistence/SqliteAdapterRegistryRepository.cs` и этот отчёт `Report_G-3 - SQLite persistence и fail-closed.md`. Сборочные папки `bin`/`obj` покрываются `.gitignore`.

Фактический вывод `git status --short --untracked-files=all` после записи итогового отчёта:

```text
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
 M src/SolidPilot.ApplicationHost/Persistence/SchemaMigrator.cs
?? "Report_G-3 - SQLite persistence и fail-closed.md"
?? src/SolidPilot.ApplicationHost/Persistence/SqliteAdapterRegistryRepository.cs
```

**Остановка:** задача G-3 в выбранном вами сокращённом объёме V1 выполнена, выполнение остановлено. **Не начинаются** G-4, G-5, G-6 или G-7, реальный Pairing, подключение к SOLIDWORKS, Bridge, Named Pipe server, реальные CAD-операции, миграция реальной пользовательской БД и любые коммиты или push. Ожидаю отдельного решения пользователя о проверке и приёмке G-3.
