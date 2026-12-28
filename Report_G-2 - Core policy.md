# Report G-2 — минимальная политика интеграции в SolidPilot.Core

**Дата:** 28.12.2026.
**Ветка:** `main`.
**Базовый локальный HEAD на старте:** `fdd97781a417bd3267e1e8965ad5cc0e6607ef8b` (принятый и закоммиченный пользователем результат G-1, включая правку п. 909).

## 1. Цель и границы G-2

**Цель:** реализовать подэтап G-2 Foundation V1 — автономную минимальную политику интеграции в `SolidPilot.Core` (классификация команд по закрытому allowlist, авторизация `Default Deny` / `Deny Overrides` и правила терминальности статусов операций в памяти сессии), полностью независимую от SQLite, IPC, `Contracts`, `ApplicationHost`, `UI`, Bridge, AddIn и SOLIDWORKS.

**Главный принцип:** минимальная реализация V1 без преждевременного усложнения архитектуры. Все решения об авторизации принимает Host/Core; внешний признак `IsMutating` не существует в моделях и физически отсутствует в сигнатурах метода классификатора и метода политики.

**Предварительная проверка исходного состояния (§2 задания):**
- Прочитаны `CLAUDE.md` проекта и применимые инструкции (коммитов, `git add`, GitHub/fetch/pull/push, SQL/CM/SOLIDWORKS/COM — не выполнялось).
- Текущая ветка на старте — `main`, локальный `HEAD = fdd97781a417bd3267e1e8965ad5cc0e6607ef8b`.
- `git status --short --untracked-files=all` на старте был **полностью пустым** (предыдущие правки G-1 пользователь уже закоммитил сам). Незавершённых или чужих изменений в рабочем дереве на старте не было — перезаписывать было нечего.
- Изучены `Report_G-1 - Contracts и DTO.md`, фактические `PilProtocol.cs` / `PilPayloads.cs` / `PilMessageCodec.cs` и тесты G-1 (группы 1–10 runner), полный раздел G-2 плана `Этап 0. Подготовка Integration Foundation_V1.md` (строки 930–956), а также C.7 (строки 402–424), C.6 (строки 397–398), E.1 (строка 623 — 4 состояния сессии и отдельный `Status` `Active`/`Revoked`), F.5.1 (строки 717–725 — ровно 5 колонок `PilAdapters`: `AdapterId`, `AdapterKind`, `Status`, `CreatedUtc`, `UpdatedUtc`), карта файлов Core (строки 654–658) и правила `AC-01` (строки 750–755, 1241).
- Существующие конвенции `SolidPilot.Core`: `net10.0`, `LangVersion=latest`, `ImplicitUsings=disable`, `Nullable=disable`, `public sealed class` с авто-свойствами `{ get; set; }` и строковыми константами статусов (`ConversationModels.cs`), репозиторийный интерфейс без SQL-типов на `Task` + `CancellationToken` (`IConversationRepository.cs`).

**Подтверждённые границы (не выходили за них):**
- Все новые файлы созданы только в `src/SolidPilot.Core/Integration/` — ровно 5 запрошенных файлов.
- Изменены только существующий тестовый runner `Program.cs` и его `.csproj` (добавлена только `<ProjectReference>` на `SolidPilot.Core.csproj` — прямо разрешено §3 задания и строкой 935 плана G-2).
- Не тронуты `SolidPilot.Contracts`, `SolidPilot.ApplicationHost`, `SolidPilot.UI`, `SolidPilot.Core.csproj`, любые другие `.csproj` основных проектов, `SolidPilot.sln`, `CLAUDE.md`, управляющий план и архитектурные документы. Новых проектов и NuGet-пакетов не добавлено. Не реализовывались SQLite, восстановление операций после перезапуска, `IOperationAuditRepository`, очереди/FIFO/Aging/Lease/Heartbeat, роли `Basic`/`Trusted`/`Elevated`/`Restricted`, IPC/сеть, Pairing, Bridge/AddIn/SOLIDWORKS. Переход к G-3 не выполнялся.

## 2. Перечень созданных и изменённых файлов

**Созданы (5 новых файлов в `src/SolidPilot.Core/Integration/`):**
1. `src/SolidPilot.Core/Integration/PilIntegrationModels.cs`
2. `src/SolidPilot.Core/Integration/PilCommandClassifier.cs`
3. `src/SolidPilot.Core/Integration/PilPermissionPolicy.cs`
4. `src/SolidPilot.Core/Integration/PilSessionOperationRules.cs`
5. `src/SolidPilot.Core/Integration/IAdapterRegistryRepository.cs`

**Изменены (только тестовый runner вне `SolidPilot.sln`):**
6. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj` — добавлен единственный `<ProjectReference Include="..\..\..\..\src\SolidPilot.Core\SolidPilot.Core.csproj" />` рядом с существующей ссылкой на `Contracts`.
7. `integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs` — добавлены `using` для `Core.Integration`, `System.Linq` и явный алиас `PilOperationStatuses` на версию из `Contracts`; добавлены группы тестов 11, 12, 13. Все прежние тесты G-1 (группы 1–10) не изменялись.

**Создан этот отчёт:**
8. `Report_G-2 - Core policy.md` (в корне рабочей директории, имя без `:` — безопасно для NTFS).

Никакие другие файлы не создавались и не изменялись (сборочные `bin`/`obj` игнорируются `.gitignore`).

## 3. Краткое описание каждого компонента

| Файл / компонент | Назначение и реализованное поведение |
|---|---|
| **`PilIntegrationModels.cs`** | Содержит статические словари констант Core (`PilAdapterStatuses`, `PilOperationStatuses`, `PilCommandClassifications`, `PilSessionStates`) и две минимальные модели в памяти. **`PilAdapterRecord`** — ровно 5 строковых свойств по `PilAdapters` F.5.1: `AdapterId`, `AdapterKind`, `Status`, `CreatedUtc`, `UpdatedUtc` (проверяется рефлексией — других свойств нет). Статусы регистрации/доверия только `Active` и `Revoked`. **`PilActiveOperationState`** — только для памяти текущей сессии Host: `OperationId`, `RequestId`, `CommandKind`, `Classification` (заполняется Host/Core из классификатора), `Status` (`Active`/`CancelRequested` или 4 терминальных), `CancellationToken CancellationToken`. Никаких сохранений в БД или версионирования. |
| **`PilCommandClassifier.cs`** | Закрытый allowlist классификации по точному (`StringComparer.Ordinal`) совпадению ключа команды. Конструктор по умолчанию создаёт production-справочник ровно из `Diagnostic.Ping` и `Diagnostic.GetCadStatus` (`Read-only`). Второй конструктор принимает явный `IDictionary<string, string>` (делает защитную копию, валидирует допустимость значений классов) — используется для тестов пустого справочника и тестового класса `Mutating`, **не расширяя production-allowlist**. `Classify(string commandName)` возвращает `Read-only` / `Mutating` / `Unknown`; принимает ровно 1 строковый аргумент, без какого-либо `bool` или внешнего класса. |
| **`PilPermissionPolicy.cs`** | Содержит константы scope (`PilPermissionScopes`: `session`, `active-document`), эффектов (`Allow`/`Deny`), кодов причин (`PilPermissionReasonCodes`), модели `PilPermissionRule` (`Command`, `Effect`, `Scope` — 3 поля) и `PilPermissionDecision` (`Allowed`, `Effect`, `ReasonCode`, `Classification`), и сам класс `PilPermissionPolicy`. Метод `Evaluate(...)` сам вызывает `_classifier.Classify(command)` и никогда не принимает классификацию от вызывающего. Реализует Default Deny, Deny Overrides, проверку `PilAdapterRecord.Status == Active`, `sessionState == Ready` и точного совпадения scope. |
| **`PilSessionOperationRules.cs`** | Статические чистые правила переходов статусов операции в памяти сессии: `IsTerminal`, `CanTransition`, `TryTransition` (2 перегрузки: простая и с проверкой ожидаемого `operationId` от позднего/чужого ответа) и `IsAutomaticRetryAllowed` (всегда `false`). Терминальный статус неизменяем. Никаких очередей, retry или автоматического перезапуска. |
| **`IAdapterRegistryRepository.cs`** | Только `public interface IAdapterRegistryRepository` (без реализации и SQL/SQLite типов): `Task<PilAdapterRecord> GetAdapterAsync(string adapterId, CancellationToken)`, `Task SaveAdapterAsync(PilAdapterRecord record, CancellationToken)`, `Task<bool> SetAdapterStatusAsync(string adapterId, string status, CancellationToken)`. Документировано, что реализация появится в `ApplicationHost` на G-3, а реальные записи `Active`/`Revoked` создаются и отзываются только утверждённым Pairing. **`IOperationAuditRepository` намеренно не создан.** |

## 4. Реализованные правила классификации и разрешений

### 4.1. Классификация команд (C.7, §4.2 задания)
- Закрытая таблица по умолчанию:
  - `"Diagnostic.Ping"` → `PilCommandClassifications.ReadOnly` (литерал `"Read-only"`);
  - `"Diagnostic.GetCadStatus"` → `ReadOnly` (`"Read-only"`).
- Сравнение строго ординальное, без изменения регистра и без `Trim()`:
  - `null`, `""`, `"   "`, `"\t"` → `Unknown`;
  - произвольное имя (`Unknown.Command`, `Ping`, транспортный `"PilPing"`) → `Unknown`;
  - изменённый регистр (`diagnostic.ping`, `DIAGNOSTIC.PING`) → `Unknown`;
  - завершающий или начальный пробел (`"Diagnostic.Ping "`, `" Diagnostic.GetCadStatus"`) → `Unknown`.
- Пустой справочник (`new PilCommandClassifier(new Dictionary<string,string>())`) классифицирует даже `Diagnostic.Ping` как `Unknown` (тест закрывает риск «пустой allowlist» из плана, стр. 956).
- Класс `Mutating` существует как явный тип классификации (`"Mutating"`), но в production-справочнике изменяющих команд нет. Он проверяется только через отдельный тестовый экземпляр классификатора с тестовой записью `"Test.DeleteFeature" -> Mutating`.
- Признак `isMutating` от вызывающего нигде не принимается и не существует в сигнатурах.

### 4.2. Политика разрешений (`PilPermissionPolicy.Evaluate`)
Сигнатура:
`Evaluate(string command, PilAdapterRecord adapterRecord, string sessionState, string scope, IEnumerable<PilPermissionRule> rules, IDictionary<string, object> extraProperties = null)` → `PilPermissionDecision`.

Порядок проверок (консервативный, любой шаг может только отклонить):
1. **Классификация берётся только из внутреннего `_classifier.Classify(command)`**:
   - `Mutating` → **Deny** (`ReasonCode = MutatingCommandDenied`) — безусловно, даже при наличии Allow-правила;
   - `Unknown` (и любое иное значение, отличное от `Read-only`) → **Deny** (`UnknownCommand`).
2. **Проверка регистрации и доверия Adapter**:
   - `adapterRecord == null` → **Deny** (`AdapterNotRegistered`);
   - `adapterRecord.Status == "Revoked"` → **Deny** (`AdapterRevoked`);
   - `adapterRecord.Status != "Active"` (включая `null`, пробелы, неизвестные статусы) → **Deny** (`AdapterNotActive`).
3. **Проверка состояния сессии**: только точное `"Ready"` пропускается; `Authenticating`, `Registering`, `Disconnected`, `"PreAuth"`, `"ready"`, `null` → **Deny** (`SessionNotReady`).
4. **Проверка области действия (document scope)**: `scope` обязан быть ровно `"session"` или `"active-document"` (по умолчанию из плана V1, строка 940); `"other-document"`, иной регистр, `null`, пустые — **Deny** (`ScopeMismatch`).
5. **Проверка правил (`Default Deny` + `Deny Overrides`)**: правило применимо только при точном (`Ordinal`) совпадении и `rule.Command == command`, и `rule.Scope == scope`:
   - если хотя бы одно применимое правило имеет `Effect == "Deny"` (а также любой не-`Allow` эффект — защита от повреждённого значения) → **Deny** (`DenyOverrides`), независимо от наличия и порядка Allow-правил;
   - иначе, если есть хотя бы одно применимое `Allow`-правило → **Allow** (`Allowed`), `Allowed = true`, `Effect = "Allow"`;
   - иначе (нет правил, `rules == null`, все правила относятся к другим командам/scopes) → **Deny** (`DefaultDeny`).
- **Внешний параметр `extraProperties`** принимается исключительно для проверяемого планом сценария передачи словаря «расширенных свойств» клиента (`{"IsMutating": false}`, `{"Classification": "Read-only"}` и т.п.): **его содержимое физически не читается в теле метода** (подтверждено исходным кодом — идентификатор `extraProperties` встречается в файле только в комментарии и в списке параметров). Результат `Allow`/`Deny` от него никогда не зависит.

## 5. Реализованные правила состояний операций

Терминальные статусы: `Completed`, `Cancelled`, `Interrupted`, `Failed` (строки побуквенно равны `PilOperationStatuses` из `Contracts` — проверено тестом). Нетерминальные состояния в памяти сессии: `Active`, `CancelRequested`.

**Допустимые переходы (`CanTransition == true`, `TryTransition` возвращает `true` и меняет `Status`):**
- `Active` → `Completed`, `Cancelled`, `Interrupted`, `Failed`;
- `Active` → `CancelRequested`;
- `CancelRequested` → `Completed`, `Cancelled`, `Interrupted`, `Failed`.

**Недопустимые переходы (`CanTransition == false`, `TryTransition` возвращает `false` и НЕ меняет `Status`):**
- любой переход ИЗ терминального статуса в любой другой терминальный, в `Active`, в `CancelRequested`, а также повтор в тот же самый терминальный статус (`Completed`→`Completed`, `Interrupted`→`Interrupted` и т.д.) — повторное завершение обрабатывается идемпотентно по эффекту: не применяется и статус остаётся прежним;
- явные проверенные цепочки:
  - `Active → Interrupted → Completed` — второй переход отклонён (`false`), статус остаётся `Interrupted` (также `Interrupted → Cancelled` отклонён);
  - `Active → Cancelled → Completed` — отклонён, статус остаётся `Cancelled`;
  - `Active → Failed → Active` — отклонён, статус остаётся `Failed`;
  - `CancelRequested → Active` — отклонён (возврат в активное состояние запрещён всегда);
- `null`-объект операции, `null`/`""`/неизвестный текущий статус (`"BogusStatus"`) или неизвестный целевой статус — отклоняются без мутации и без исключений;
- перегрузка `TryTransition(operation, operationId, nextStatus)` дополнительно отклоняет переход, если `operationId` не совпадает точно с `operation.OperationId` (защита внутри живой сессии от ответа по другой/старой операции).

**Запрет автоматического повтора:** `IsAutomaticRetryAllowed(...)` возвращает `false` для любого состояния (и `null`); метода `Retry`/перезапуска нет. Принцип `AC-01` и перенос персистентной реконсиляции до первых мутаций этим не ослабляются.

## 6. Перечень тестов и фактические результаты

Все тесты расширены в существующем runner `Pil.G1.Contracts.Tests.exe` и выполняются **только в памяти процесса** (`Dictionary`, `List`, простые объекты моделей и `CancellationTokenSource` в `using`): обращений к `%LOCALAPPDATA%\SolidPilot\solidpilot.db` или любой другой БД, файлам пользователя, COM, SOLIDWORKS, сети, Named Pipes и внешним процессам нет.

Добавлены **группы 11, 12, 13** (проверяют фактическое поведение и рефлексию сигнатур/DLL):
- **Группа 11 — классификатор (`TestG2ClassifierGroup`, 37 проверок, 0 failed):**
  1. Обе разрешённые команды `Diagnostic.Ping`, `Diagnostic.GetCadStatus` → `Read-only`, точность строковых констант и имён команд.
  2. 19 невалидных имён (`null`, `""`, пробелы/табуляция, неизвестные имена, `PilPing`, изменённый регистр в 4 вариантах, ведущий/завершающий пробелы) → `Unknown`.
  3. `Mutating` через тестовую таблицу отдельного экземпляра → `Mutating`; та же тестовая команда в production-экземпляре → `Unknown`; защитная копия таблицы (последующее изменение входного `Dictionary` не меняет классификатор).
  4. Пустой справочник → всё `Unknown` (включая `Diagnostic.Ping` и `Diagnostic.GetCadStatus`).
  5. Рефлексия публичных методов классификатора: ни одного параметра `bool`, ни одного параметра с именем `isMutating`; у `Classify` ровно 1 аргумент `string`.
- **Группа 12 — политика разрешений (`TestG2PermissionPolicyGroup`, 95 проверок, 0 failed):**
  1. `Default Deny`: `rules = null`, пустой список, правила на другую команду, правила на другой scope, `null` в списке правил → `Deny`.
  2. `Allow` для обеих разрешённых диагностических команд при `Active` + `Ready` + точном scope; отказ при несовпадении scope между правилом и запросом.
  3. `Deny Overrides`: явный `Deny` при наличии `Allow` (в обоих порядках следования) → `Deny` (`DenyOverrides`); неприменимый `Deny` (другой scope) не мешает `Allow` в нужном scope; неизвестный эффект правила трактуется как `Deny`.
  4. `Unknown` и `Mutating` при наличии `Allow`-правил → `Deny`; подмена классификации/мутации через словарь `extraProperties` (`IsMutating=false`, `isMutating=false`, `Classification="Read-only"`, `TrustLevel="Full"`, `Allowed=true`) ни для запрещённых, ни для разрешённых команд не меняет решение.
  5. `Revoked` → `Deny`; `adapterRecord = null` → `Deny`; статусы `null`/`""`/`"Revoked "`/`"Pending"` → `Deny`; состояния сессии `Authenticating`/`Registering`/`Disconnected`/`ready`/`PreAuth`/`null`/`""` → `Deny` (`SessionNotReady`).
  6. Scope mismatch: 9 значений (`other-document`, `Other-Document`, `Active-Document`, `ACTIVE-DOCUMENT`, `" document "`, `""`, пробелы, `null`, `project`) → `Deny` (`ScopeMismatch`).
  7. Рефлексия **всех** публичных методов и конструкторов `PilPermissionPolicy` и `PilCommandClassifier`: ни одного параметра типа `bool`, ни параметров `isMutating`, ни параметров с именем/типом внешнего признака классификации или внешнего объекта решения `PilPermissionDecision`.
- **Группа 13 — состояния операций, модели и изоляция зависимостей (`TestG2SessionRulesAndModelsGroup`, 191 проверка, 0 failed):**
  1. Все допустимые переходы (`Active` → 4 терминала, `Active` → `CancelRequested` → `Cancelled`).
  2. Полная матрица запретов: 4 терминальных исходных × 9 целевых значений (другие терминалы, `Active`, `CancelRequested`, сам терминал, `null`, `""`, `Unknown`) — все возвращают `false` и сохраняют исходный `Status` (`CanTransition` и `TryTransition`).
  3. Все явные сценарии §4.4/§5.3 (`Active → Interrupted → Completed`, `Active → Cancelled → Completed`, `Active → Failed → Active`, повторное завершение, чужой `OperationId`, `null` операция, неизвестный текущий статус).
  4. `IsAutomaticRetryAllowed` == `false` для всех 8 вариантов состояний; проверка `CancellationToken` и его отмены в памяти.
  5. Модели и интерфейс: ровно 5 свойств у `PilAdapterRecord`; `Active`/`Revoked` только в `PilAdapterStatuses` (не в `PilSessionStates`); `IOperationAuditRepository` отсутствует в сборке; сигнатуры `IAdapterRegistryRepository` содержат только `Task`/`PilAdapterRecord`/`string`/`bool`/`CancellationToken` без SQL/SQLite типов.
  6. Архитектурные проверки собранной DLL `SolidPilot.Core.dll` и побуквенное совпадение 4 терминальных статусов с `Contracts`.

### Фактические итоги прогона
Команда запуска: `./integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe`
Результат: **Exit code = 0**.

| Группа | Passed | Failed |
|---|---|---|
| 1. Реестр типов и отделение от UI IPC | 100 | 0 |
| 2. PreAuth белый список | 33 | 0 |
| 3. Таблицы направлений | 91 | 0 |
| 4. Статусы и константы | 50 | 0 |
| 5. Структурные инварианты DTO | 320 | 0 |
| 6. Round-trip 14 DTO | 250 | 0 |
| 7. Независимость кодека | 34 | 0 |
| 8. Framing в памяти | 53 | 0 |
| 9. Обязательные поля, GUID и `Capabilities` (с учётом п. 909) | 667 | 0 |
| 10. Необязательность nonce/proof на G-1 | 76 | 0 |
| **Итого регрессия G-1 (группы 1–10)** | **1674** | **0** |
| 11. **G-2: классификатор** | **37** | **0** |
| 12. **G-2: политика разрешений** | **95** | **0** |
| 13. **G-2: состояния операций, модели, архитектура** | **191** | **0** |
| **Итого новые тесты G-2 (группы 11–13)** | **323** | **0** |
| **ОБЩИЙ ИТОГ** | **Passed = 1997** | **Failed = 0** |

- **Passed = 1997, Failed = 0, Total = 1997, Skipped = 0.** В runner реализован счётчик только для выполненных проверок (`_passedCount`/`_failedCount`), механизма пропуска тестов (`Skipped`) в нём нет — все 1997 проверок фактически выполнены, ни одна не пропускалась.

## 7. Результаты сборки

Выполнялись сборки строго по `.csproj` (не по `.sln`), без MSBuild build-servers и без скачивания пакетов:

1. `dotnet build src/SolidPilot.Core/SolidPilot.Core.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - Результат: **Сборка успешно завершена. Предупреждений: 0, Ошибок: 0. Exit code = 0.** Проверяется с неизменным содержимым `.csproj`.
2. `dotnet build integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers`
   - Финальный результат: **Сборка успешно завершена. Предупреждений: 0, Ошибок: 0. Exit code = 0.**

**Честная отметка об одной промежуточной ошибке сборки runner (исправлена до финального прогона):** при первой сборке runner после добавления `using SolidPilot.Core.Integration;` компилятор выдал 25 ошибок `CS0104` («`PilOperationStatuses` является неоднозначной ссылкой» между одноимёнными классами в `SolidPilot.Contracts.Pil` и `SolidPilot.Core.Integration`) и одну производную `CS0030` (не смог вывести тип из-за неоднозначности). Ошибка была исключительно в тестовом коде ссылок имён, не в логике Core или Contracts. Исправлено добавлением двух явных алиасов в `Program.cs` (`using PilOperationStatuses = SolidPilot.Contracts.Pil.PilOperationStatuses;` и `CoreOperationStatuses` для Core) — все существующие тесты G-1 сохранили прежнюю ссылку на `Contracts`, после чего runner собрался с 0 ошибок и 0 предупреждений.

## 8. Проверка архитектурных зависимостей

Проверено и по файлам проектов, и по графу восстановления, и по рефлексии собранной `SolidPilot.Core.dll`:

1. **`SolidPilot.Core.csproj` не редактировался:** SHA-256 `9f9f294b3169d61c9c135ed1802f9af8947a28d4fb41ea6eea3c8f4241c80838` до и после одинаков (`ProjectReference` отсутствуют, `PackageReference` отсутствуют).
2. **Зависимости `Core` от `Contracts` / `ApplicationHost` / `UI` отсутствуют:**
   - В `src/SolidPilot.Core/obj/project.assets.json` список `libraries` **пуст (`[]`)**, список `dependencies` целевой сборки `net10.0` **пуст (`{}`)** — Core не тянет ни один NuGet-пакет и ни один проект.
   - В тесте №13 проверяется `typeof(PilAdapterRecord).Assembly.GetReferencedAssemblies()` у собранной DLL: среди ссылочных сборок нет `SolidPilot.Contracts`, `SolidPilot.ApplicationHost`, `SolidPilot.UI`, `Microsoft.Data.Sqlite`, а также ни одной сборки с именем на `SolidWorks*` — проверки прошли.
   - Grep по новым файлам `src/SolidPilot.Core/Integration/` на `using `: только `System`, `System.Collections.Generic`, `System.Threading`, `System.Threading.Tasks` (единственное вхождение строки `SolidPilot.Contracts` в папке — текст XML-комментария в `PilIntegrationModels.cs`).
3. **В Core отсутствуют ссылки на `Microsoft.Data.Sqlite`, `SolidWorks.Interop`, `SolidPilot.Contracts` и IPC/сеть:** подтверждено grep по коду (0 совпадений в коде, только BCL `using`) и тестом `GetReferencedAssemblies()`.
4. **Новые компоненты не используют внешние сервисы и хранилища:** нет I/O, SQL, файлов, сокетов, Named Pipes, COM; все данные передаются явно параметрами или хранятся в полях модели в памяти. Время для G-2 не читается системно и не используется в правилах (переходы чисто детерминированы переданными статусами).
5. **Политика не доверяет внешней классификации; неизвестное → Deny:** подтверждено поведенческими тестами и рефлексией публичных сигнатур (см. п. 6).
6. **Целостность остального дерева (SHA-256 не изменились):**
   - `SolidPilot.sln` — `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`
   - `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` — `b0eb7f2f0253dcc94b1cf3c073ca94c3705009d53ef1727b7fe77c4cc1d61619`
   - `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` — `b396e593a5e1e39080a66811985a943d3cc7742360a7d595ea41545cafb88ac0`
   - `src/SolidPilot.UI/SolidPilot.UI.csproj` — `bd1aa849a77f6214125f44e3545a3480083c677794463edf76de3e2c3c4b9e92`
   - `CLAUDE.md` — `e202079cf2c227bdff22445623dad525e2b22df78847762baeb9fcd64cc04fef`
   - `Этап 0. Подготовка Integration Foundation_V1.md` — `ff8d0d69c80363834a328460d7e95da50fba96dec519ea7735af5049896862a0`
   - `git diff` не содержит ни одного файла в `src/SolidPilot.Contracts`, `src/SolidPilot.ApplicationHost`, `src/SolidPilot.UI`, `src/SolidPilot.Core` (в `Core` только 5 новых untracked-файлов в разрешённой папке `Integration`).

## 9. Отклонения от плана и задания

**Отклонений по объёму, архитектуре или разрешённым файлам нет.** Все 5 плановых файлов созданы, `Contracts` не изменён, `Core.csproj` не изменён, ссылка на `Contracts` в Core не добавлена, runner вне `.sln` расширен только разрешённой `<ProjectReference>`.

Конкретные проектные детали реализации в рамках допустимой свободы плана (фиксируются явно для ревью):
1. **Литерал классификации `Read-only` при C#-имени константы `ReadOnly`:** в C.7 таблица и задание §4.2 пишут строку `Read-only`, а C# идентификатор с дефисом невозможен, и код плана (стр. 397, 655) обозначает его как `ReadOnly`. Поэтому объявлено `public const string ReadOnly = "Read-only";` — и идентификатор, и строковое значение соответствуют плану. Для `Mutating` и `Unknown` литералы совпадают.
2. **Ключ классификатора — каноническое имя команды:** по C.7 (стр. 406) ключом может быть `MessageType` конверта либо внутреннее имя команды Host; задание §4.2 задаёт явную таблицу с `Diagnostic.Ping` и `Diagnostic.GetCadStatus`. Поэтому production-allowlist содержит строго эти два канонических ключа; сопоставление транспортного `MessageType` (`PilPing` ↔ `Diagnostic.Ping`, `PilGetCadStatus` ↔ `Diagnostic.GetCadStatus`) оставлено будущему координатору Host при интеграции (на G-4+), чтобы сам классификатор не принимал посторонние строки типов.
3. **`CancellationToken` как свойство в `PilActiveOperationState`:** выбран тип `System.Threading.CancellationToken` (значимый тип BCL), а не владение `CancellationTokenSource` — чтобы модель оставалась простой и не накладывала обязанность `Dispose` на DTO. Значение `Status` в новом пустом объекте `new PilActiveOperationState()` остаётся `null` (без скрытого инициализатора); `PilSessionOperationRules` консервативно отклоняет переходы из `null`/неизвестного `Status`, пока вызывающий Host явно не инициализирует `Status` (например `Active`).
4. **Имена методов `IAdapterRegistryRepository`:** план (стр. 398, 658) задаёт назначение методов без точных идентификаторов; выбраны `GetAdapterAsync`, `SaveAdapterAsync` (создание/обновление), `SetAdapterStatusAsync` (установка `Active`/`Revoked` по `PilAdapterStatuses`) в стиле существующих `IConversationRepository`/`IMessageRepository` Core (`Async` + `CancellationToken`).
5. **`extraProperties` в `PilPermissionPolicy.Evaluate`:** добавлен необязательный последний параметр `IDictionary<string, object> extraProperties = null`, который полностью игнорируется — чтобы буквально реализовать критерий плана (стр. 946) о передаче словаря с `IsMutating = false` и доказать тестом его нулевое влияние. Это не `bool`-флаг и не вход классификации; рефлексионный тест отсутствия `bool` проходит.

## 10. Оставшиеся ограничения и вопросы, требующие отдельного решения

- **G-2 автономен и не подключён к Host:** политика принимает уже полученные `PilAdapterRecord` и `sessionState` параметрами. Реальная сверка `Active`/`Revoked` через персистентный реестр (`IAdapterRegistryRepository`, SQLite `PilAdapters`) — задача G-3, интеграция в канал `ApplicationHost` — задача G-4+.
- **Fail-Closed при недоступном хранилище (`OQ-V1-05` / стр. 423, 774):** в будущем Host-координатор обязан вызывать политику только после успешного чтения доверия адаптера из репозитория; при недоступности SQLite доверенные команды (`Diagnostic.GetCadStatus` к модели) запрещаются (политика сама по себе при `adapterRecord == null` уже возвращает `Deny`).
- **`AC-01` и реестр операций до первых мутаций:** текущие правила переходов работают только в памяти сессии. Персистентный реестр операций, защита от дублей `OperationId` и реконсиляция нетерминальных операций остаются обязательными **до реализации и разрешения первой изменяющей CAD-команды** (`OQ-V1-02` — требование не отменено и не ослаблено). Запрет авто-повтора действует безусловно.
- **Области scope:** использованы точные значения по умолчанию из плана `"session"` и `"active-document"` (план стр. 940 допускал «либо уточнённые пользователем строки»). Правило области сейчас требует точного совпадения строки scope правила и запроса (иерархии `session` ⊃ `active-document` нет — консервативная интерпретация минимального scope). Если потребуется, чтобы одно session-правило покрывало и `active-document`, это должно быть отдельным решением.
- **Транспортный контекст команды вне политики G-2:** различия ролей канала (например, `Diagnostic.Ping` на плече Bridge с `ResponderRole = "Bridge"` против сквозного диагностического обмена до AddIn, допустимые направления по C.3, запрет в `PreAuth`) относятся к будущим транспортно-сессионным слоям G-4…G-6 и здесь намеренно не дублируются.
- **Границы последующих подэтапов не сняты:** G-3 в этой задаче не начинался; G-4, G-5, G-6 остаются не разрешёнными до проверки результатов G-1…G-3 и отдельного разрешения пользователя; G-7 запрещён.
- **Предварительный таймаут из G-1:** `DefaultCommandTimeoutSeconds = 30` не использовался в G-2 и по-прежнему остаётся предварительным значением, требующим отдельного подтверждения (само значение в `Contracts` не менялось).

## 11. Итоговый `git status`

- Ветка: `main`. Локальный `HEAD = fdd97781a417bd3267e1e8965ad5cc0e6607ef8b` (коммитов мной не создавалось, индекс не менялся — `git diff --cached` пуст).
- Untracked-файлы ограничены ровно 5 новыми `.cs` в `src/SolidPilot.Core/Integration/` и этим файлом отчёта `Report_G-2 - Core policy.md`. Сборочные каталоги `bin`/`obj` покрываются `.gitignore`.
- Никаких операций с GitHub и remote (`fetch`, `pull`, `push`) не выполнялось.

Фактический вывод `git status --short --untracked-files=all` после записи этого отчёта:

```text
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Pil.G1.Contracts.Tests.csproj
 M integrations/solidworks/tests/Pil.G1.Contracts.Tests/Program.cs
?? "Report_G-2 - Core policy.md"
?? src/SolidPilot.Core/Integration/IAdapterRegistryRepository.cs
?? src/SolidPilot.Core/Integration/PilCommandClassifier.cs
?? src/SolidPilot.Core/Integration/PilIntegrationModels.cs
?? src/SolidPilot.Core/Integration/PilPermissionPolicy.cs
?? src/SolidPilot.Core/Integration/PilSessionOperationRules.cs
```

**Остановка:** задача G-2 завершена, выполнение остановлено. G-3, SQLite persistence, ApplicationHost, Bridge/AddIn, Pairing, реальные CAD-операции и коммиты **не выполняются**. Ожидаю отдельного решения пользователя о проверке и приёмке G-2.
