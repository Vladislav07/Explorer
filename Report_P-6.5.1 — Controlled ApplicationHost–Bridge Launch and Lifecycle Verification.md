# P-6.5.1 — Controlled ApplicationHost–Bridge Launch and Lifecycle Verification

## 1. Executive Summary

**Финальная оценка: `PASS WITH LIMITATIONS`.**

Этап проведён вживую на машине пользователя (дата прогона — **2026-12-31, UTC+3**), с использованием только существующего deployment package `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` и новой изолированной SQLite БД по пути `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated\solidpilot-p651.db`.

Кратко по результатам живого прогона:

- **UI и Host запущены строго из пакета и в правильной иерархии владения.** UI PID **`21932`** (`...\artifacts\package\SolidPilot\SolidPilot.UI.exe`) запущен с заданными процессными `SOLIDPILOT_HOST_EXE` и `SOLIDPILOT_DB_PATH`. Кнопкой «Start Host» (нажал пользователь) Host запущен с PID **`21292`** из `...\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`, `ParentProcessId = 21932`, без `--bridge-exe`. Процессов Host ровно `1`.
- **Изолированная SQLite БД фактически использована, production БД не тронута.** В ранее пустом изолированном каталоге `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated` ровно в момент старта этого Host (временные метки согласованы в пределах ~30 мс с событием `db_initialized`) появился новый файл БД со специально выбранным для теста уникальным именем `solidpilot-p651.db` и сопутствующие `-wal`/`-shm`. Статика кода доказывает, что при заданной `SOLIDPILOT_DB_PATH` default-путь не вычисляется. В логе `host-diagnostics.log` зафиксировано `db_initialized cat=Ok schema=2, recoveredInterrupted=0`, ошибок `sqlite_init_failed` — `0`. Каталог **не удалён** (оставлен пользователю для осмотра по §3.2).
- **Bridge запущен только Host'ом по ожидаемому пути.** PID **`14956`**, `ParentProcessId = 21292` (Host), `CommandLine` указывает ровно на `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe --host-pipe SolidPilot.ApplicationHost.bridge.v1 --addin-pipe SolidPilot.Pil.SwAddIn.v1`. Bridge создан в `04:12:07.319Z` (UTC) и завершился к `04:12:07.4688Z` (время жизни ~**0,15–0,20 с**). Код выхода Bridge, захваченный наблюдателем из удерживаемого дескриптора процесса: **`ExitCode = 0`**. В `host-diagnostics.log` записано событие:
  `2026-12-31T04:12:07.5188759Z  bridge_process_exited  cat=Bridge  status=0  unexpected=True; ipc=PreAuth; gracefulStop=False`.
- **Ограничение доказательства (`NOT VERIFIED`):** факт PreAuth-сессии (T1 подключён, сессия `PilBridgeSession` создана и была в `PreAuth`, `Authenticated/Ready` не достигнуты) и факт Fail-Closed завершения Bridge доказаны; **точная диагностическая причина отказа handshake по штатным логам не записывается** (в `host-diagnostics.log` нет текста ошибки отказа или `ServerProofRejected`/`AuthFailed`). Поэтому по правилу §14 («Если какой-либо критерий нельзя подтвердить, не присваивать PASS») критерий 4 присваивается **`NOT VERIFIED`** в части диагностической причины, а не предположением подменяется фактом.
- **Независимое штатное свидетельство непарного AddIn без чтения CM:** в `host-diagnostics.log` в `04:12:07.3327Z` записано `candidate_connected cat=Pairing status=- Alive` — AddIn внутри `SLDWORKS.exe` (PID `46428`) сам подключился к candidate pipe Host, прошёл проверку OS PID и образа `SLDWORKS.exe` и вошёл в candidate mode, что по коду возможно только при секретном статусе `NotFound`. Прямой доступ к CM ассистент не выполнял (по запрету).
- **Отсутствие автоперезапуска Bridge подтверждено длительным окном.** С момента выхода Bridge (`04:12:07Z`) до среза после проверки Ping (`04:47:52Z`, ~**35,7 минуты** реального времени) в `host-diagnostics.log` не добавлено **ни одного нового байта**, процессов Bridge в системе — `0`.
- **Host, UI и AI Chat Ping продолжили работу.** После выхода Bridge Host PID `21292` и UI PID `21932` оставались живы (`Responding = True`). Пользователь нажал кнопку «Ping» в UI — получил штатный успешный ответ («Ping успешен за … мс»), интерфейс не завис (`PASS`).
- **Штатная остановка и чистота процессов.** Пользователь нажал «Shutdown Host» и подтвердил получение `HostShutdownResponse` и завершение Host без строки принудительной остановки. На конечном срезе (`04:52:58Z`, перепроверка `04:53:27Z`): процессов `ApplicationHost` — **`0`**, процессов `Bridge` — **`0`**, исчез и системный `conhost.exe` процесса Host (PID `43764` — `PID43764_GONE`). В изолированной папке остался только консолидированный `solidpilot-p651.db` (`45 056` байт), временные `-wal`/`-shm` исчезли при штатном закрытии. Окно UI оставлено открытым в предусмотренном состоянии (Host «Остановлен», IPC «Отключено») согласно п. 8.6 — ассистент его не закрывал и никакие процессы принудительно не завершал. SOLIDWORKS (PID `46428`) и AddIn оставлены в прежнем активном состоянии.

Сводная таблица статусов по ключевым пунктам приведена в §§ 6–11 и в разделе 15.

---

## 2. Scope and Restrictions

Выполнена контролируемая live-проверка только запуска, путей исполняемых файлов, жизненного цикла процессов и деградации Host при выходе Bridge, строго по сценарию 1 задания (AddIn активен, `AdapterSecret` по сведениям P-6.4 отсутствует, Pairing не выполнялся).

Что выполнялось и с какими разрешениями:

- Запуск `SolidPilot.UI.exe` из пакета через `Start-Process` с процессными переменными `SOLIDPILOT_HOST_EXE` и `SOLIDPILOT_DB_PATH` — выполнен ассистентом технически (чтобы гарантированно передать env только этому процессу UI и наследуемому им Host; детали и объяснение отличия от п. 6 шага 1 — в §14 Deviations).
- Все UI-действия внутри окна WPF (`Start Host`, `Ping`, `Shutdown Host`) и ручная активация `Active` AddIn в `Tools → Add-Ins…` SOLIDWORKS выполнялись **только самим пользователем вручную** по пошаговым запросам ассистента. Ассистент не нажимал кнопки UI программно и не симулировал ввод.

Соблюдение запретов §3.3:

| Ограничение | Соблюдение (подтверждённый факт поведения ассистента) | Статус |
|---|---|---|
| Производственная SQLite БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db` не открывается, не читается, не проверяется, включая метаданные | Ни одного обращения (`Get-Item`/`FileInfo`/SQLite open/`Test-Path` по этому файлу и т.п.) не выполнялось ни на подготовке, ни во время, ни после теста. Путь проверялся только по исходникам (`DatabasePaths.cs`, `Program.cs`). | PASS (по соблюдению запрета) |
| Изолированная БД через `SOLIDPILOT_DB_PATH` вне production пути; копирование production БД запрещено | Новый пустой каталог `%LOCALAPPDATA%\Temp\SolidPilot-P651-Isolated`, новое уникальное имя файла `solidpilot-p651.db`. Никакие файлы пользователя не копировались. После теста каталог не удалялся. | PASS |
| Исходный код, `.csproj`, `.sln`, конфигурация и deployment package не меняются | `git status`/`git diff` чисты, `HEAD` неизменен (`2c6ce18`). Манифест пакета `sha256sum -c` проверен до запуска и после остановки: `7/7 OK`. | PASS |
| Сборка, publish, NuGet, RegAsm, реестр | Не выполнялись вообще. Обращений к реестру (ни на чтение, ни на запись) ассистент не делал. | PASS (ассистентом не вызывалось) |
| Credential Manager (чтение/запись/удаление/проверка) | Не выполнялся вообще — ни `CredRead`, ни проектные backend-классы, ни PowerShell/C# провайдеры CM. Для проверки отсутствия секрета использованы только сведения P-6.4 (по §4.4) и штатный лог `candidate_connected` (как штатное поведение самого Host). | PASS (ассистентом не вызывалось) |
| Pairing, provisioning, создание/удаление секрета, изменение `AdapterId`, изменение `PilAdapters` | Ассистентом не выполнялись. Кнопки Pairing в UI («Найти AddIn», «Подтвердить Pairing») не нажимались — пользователь нажимал только `Start Host`, `Ping`, `Shutdown Host`. Внутри Host лишь штатно работал сервер кандидатов `PairingCandidateRegistry`, который принял самостоятельный `CandidateHello` от активированного AddIn (пассивная регистрация живого кандидата в памяти Host без записи секретов и без provisioning — штатное поведение Host при старте по коду `Program.cs:145–149`; запись `candidate_connected` — только лог этого штатного события). | PASS |
| COM-команды / CAD-операции / программная активация AddIn / перезапуск SOLIDWORKS | Не выполнялись. Единственное COM-поведение, которое потенциально могло произойти внутри AddIn при попытке handshake, не дошло даже до `Ready`: `GetCadStatus` не вызывался. | PASS |
| Git commit/push/pull/fetch/merge/rebase/reset/checkout и изменения GitHub | Не выполнялись. Только локальный `git branch`, `rev-parse`, `log`, `status`, `diff`. | PASS |
| Открытие Named Pipe интеграции сторонними клиентскими подключениями / имитация сообщений | Ни разу. Проверка pipe выполнялась **только пассивным перечислением имён** `[System.IO.Directory]::GetFiles('\\.\pipe\')` (перечисление директории имён pipe FS без `OpenFile`/`Connect` — не создаёт клиентских подключений и не читает байтов из pipe). | PASS |
| Принудительное завершение процессов (`Stop-Process`, `taskkill`, `Kill`), закрытие SOLIDWORKS | Ни разу не вызывались. Ассистент не завершал ни один процесс принудительно. | PASS |
| Штатные логи не изменяются и не очищаются ассистентом | `host-diagnostics.log` читался только через `FileStream` с `FileAccess.Read` и `FileShare.ReadWrite` с позиции сохранённого byte-offset. Ни записи, ни очистки файла ассистентом не было (все прибавки в файле сделал штатно сам процесс Host). | PASS |

---

## 3. Repository State

Зафиксировано до запуска процессов и перепроверено после окончания живого сценария:

| Параметр | Фактическое значение | Статус |
|---|---|---|
| Локальная ветка | `main` | PASS |
| Локальный `HEAD` до и после теста | `2c6ce18c3a6a2d6db704c43c06736e0d1afb383b` (`2c6ce18 Report_P-6.5.0` — коммит пользователя с отчётом предыдущего этапа) | PASS |
| Наличие отчёта P-6.5.0 | Присутствует в рабочей копии и закоммичен (`Report_P-6.5.0 — Read-Only ApplicationHost–Bridge–AddIn Integration Readiness Inspection.md`) | PASS |
| Tracked изменения (`git diff`, `git diff --cached`) | Пусто (`0` изменений) — до и после живого прогона | PASS |
| Untracked файлы до теста | `0` (`git status --short --untracked-files=all` пуст) | PASS |
| Изменения исходников после P-6.5.0 | Отсутствуют (исходники не менялись с `e6cce46`, последний коммит — только отчёт P-6.5.0; после теста `HEAD` и `git diff` неизменны) | PASS |

Соответствие GitHub/remote по-прежнему не проверялось по абсолютному правилу `CLAUDE.md` §2.

---

## 4. Deployment Package Verification

Путь проверяемого пакета: `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot`. Пакет **не пересобирался и не обновлялся**.

| Проверка (§4.2) | Фактическое состояние (проверено до запуска; манифест повторно после остановки) | Статус |
|---|---|---|
| Каталог пакета существует | Существует, использован как рабочий каталог (`WorkingDirectory`) при запуске UI | PASS |
| `SolidPilot.UI.exe` | Присутствует (106 496 байт, mtime `30.12 10:58:12` — до и после без изменений) | PASS |
| `SolidPilot.ApplicationHost.exe` | Присутствует (162 816 байт, mtime `30.12 10:58:12`) | PASS |
| `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.exe` | Присутствует (162 816 байт, mtime `30.12 10:58`) | PASS |
| 5 обязательных файлов Bridge (`RequiredPublishFiles`) | Все 5 на месте: `SolidPilot.Pil.Bridge.exe` (162 816), `SolidPilot.Pil.Bridge.dll` (28 160), `SolidPilot.Pil.Bridge.runtimeconfig.json` (342), `SolidPilot.Pil.Bridge.deps.json` (876), `SolidPilot.Contracts.dll` (116 224) | PASS |
| Существующий package manifest | `bridge-publish-manifest.sha256` (880 байт, 7 строк относительных путей) присутствует | PASS |
| Контрольные суммы по manifest | `sha256sum -c bridge-publish-manifest.sha256` до запуска: все **7/7 `OK`**; повторно после остановки всех процессов — все **7/7 `OK`** (файлы Bridge не изменялись при запуске) | PASS |
| `runtimeconfig.json` Bridge и требуемый .NET 10 runtime | `"tfm": "net10.0"`, `"framework": { "name": "Microsoft.NETCore.App", "version": "10.0.0" }`. Установленный runtime в `C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.16` присутствует (проверка папки версии) — версия `10.0.16` совместима с требованием `10.0.0`. Во время живого запуска Bridge фактически стартовал под этим runtime (подтверждено живым запуском процесса и дальнейшим подключением, а не падением с отсутствующим runtime) | PASS |

Условия остановки по §4.2 («отсутствуют обязательные файлы или не совпадают контрольные суммы») **не наступили**.

---

## 5. SQLite Isolation Verification

### 5.1. Статическая проверка поддержки `SOLIDPILOT_DB_PATH` (выполнена до запуска, по исходникам)

1. **Поддержка переменной в коде:** `src/SolidPilot.ApplicationHost/Persistence/DatabasePaths.cs:9, 21–31`:
   `TestPathEnvironmentVariable = "SOLIDPILOT_DB_PATH"`. В `ResolveDatabasePath()` выполняется `Environment.GetEnvironmentVariable(TestPathEnvironmentVariable)`; при `!string.IsNullOrWhiteSpace(overridePath)` возвращается `Path.GetFullPath(overridePath.Trim())` (`:24–27`), а `GetDefaultDatabasePath()` вызывается **только в `else`-ветке** (`:30`). Поэтому default-путь `%LOCALAPPDATA%\SolidPilot\solidpilot.db` в коде `ResolveDatabasePath` вообще не вычисляется, когда переменная задана. | Статус проверки: **PASS**.
2. **Момент разрешения пути и отсутствие предварительного обращения к default path:** во всём `src/` есть **единственный** вызов `DatabasePaths.ResolveDatabasePath()` — `Program.cs:88` (`string dbPath = DatabasePaths.ResolveDatabasePath();`), и единственный `new SqliteConnectionManager(...)` — `Program.cs:89` (`new SqliteConnectionManager(dbPath)`). Grep по всему `src/` подтвердил отсутствие других вызовов `ResolveDatabasePath` или `GetDefaultDatabasePath` (кроме внутреннего `else` в `DatabasePaths.cs:30`). До строки `88` в `Program.Main` выполняются только чтение `args` (`:35–58`), загрузка JSON-настроек провайдера `KimiProviderOptions.Load()` (`:60`, файл `kimi-settings.json` — подтверждено строкой лога `settings_loaded path=...\kimi-settings.json`) и настройка `HttpClient` — обращений к SQLite нет. | **PASS**.
3. **Применение пути в подключении и каталоге:** `SqliteConnectionManager` (`SqliteConnectionManager.cs:23–35`) принимает готовую строку `databasePath`, ставит `DatabaseFilePath = databasePath` и `DataSource = databasePath` в `SqliteConnectionStringBuilder` (`Mode = ReadWriteCreate`), не обращаясь к `DatabasePaths` повторно. `DatabaseInitializer.cs:22` вызывает `DatabasePaths.EnsureDirectoryFor(_connections.DatabaseFilePath)` — создаёт каталог ровно для этого же пути. | **PASS**.
4. **Передача переменной дочернему процессу от UI:** UI `HostProcessManager` запускает Host через Win32 `CreateProcess` с параметром `lpEnvironment = IntPtr.Zero` (`HostProcessManager.cs:283–293` — 7-й аргумент `IntPtr.Zero` на строке `:290`), что по контракту Win32 передаёт ребёнку **копию окружения родительского процесса UI без изменений**. | **PASS**.
5. **Не переопределяется ли путь UI или Host:** Grep по всему `src/` по `SOLIDPILOT_DB_PATH` дал совпадение **только** в `DatabasePaths.cs:9` — ни `SolidPilot.UI`, ни другие классы Host эту переменную не читают, не меняют и не затирают. UI запускает Host только с аргументом `--pipe "SolidPilot.ApplicationHost.ipc.v1"` (фактический `CommandLine` процесса `21292` подтвердил это). | **PASS**.

Вывод по условию остановки §3.2: поддержка переменной доказана, неопределённости в механизме разрешения пути нет — основание останавливаться до запуска отсутствовало.

### 5.2. Фактические результаты живого прогона

- Установленные для процесса UI и его потомков переменные окружения (только на время `Start-Process`, после чего удалены из окружения вызывающего PowerShell — проверено `ENV_CLEANED_IN_CALLER=True`):
  - `SOLIDPILOT_HOST_EXE = C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`;
  - `SOLIDPILOT_DB_PATH = C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated\solidpilot-p651.db`.
- Изолированный каталог до запуска UI: создан при предпроверке в `2026-12-31T04:10:49Z` (UTC), был **пустым** (`ISO_DIR_ITEM_COUNT_BEFORE=0`).
- Фактическое состояние изолированного каталога во время работы Host (срез сразу после старта и Bridge exit):
  - `...\solidpilot-p651.db` — `4096` байт, `CreationTimeUtc = 2026-12-31T04:12:07.2751587Z`, `LastWriteTimeUtc = 04:12:07.2891621Z`;
  - `...\solidpilot-p651.db-shm` — `32768` байт, `CreationTimeUtc = 04:12:07.2911627Z`;
  - `...\solidpilot-p651.db-wal` — `32` байта, `CreationTimeUtc = 04:12:07.2911627Z`.
- Временная согласованность: процесс Host PID `21292` создан в `04:12:07.066Z` (WMI `CreationDate`), файл изолированной БД создан в `04:12:07.275Z` (через ~209 мс), запись `db_initialized cat=Ok` в логе сделана в `04:12:07.3036Z` (через ~28 мс после создания файла). В других местах на диске (не касаясь production БД) тестовые файлы не создавались ассистентом.
- **Доказательство того, что использован именно этот путь:** имя файла `solidpilot-p651.db` — произвольное уникальное имя, заданное ассистентом специально для этого теста; в исходниках проекта и в коде Host оно отсутствует, и Host не мог знать это имя файла, если бы `SOLIDPILOT_DB_PATH` не дошла до процесса и не использовалась в `ResolveDatabasePath`. Следовательно, путь, переданный в `SqliteConnectionManager`, был именно наш изолированный путь. Поскольку в `DatabasePaths.ResolveDatabasePath` ветка `overridePath` не вычисляет `GetDefaultDatabasePath`, код возврата default-пути отсутствует. Это подтверждено и динамическим фактом создания файла с этим точным именем.
- Честное методическое ограничение проверки: штатная запись `db_initialized` в `host-diagnostics.log` (`ConversationPersistenceService.cs:48–52`) содержит только `schema=2, recoveredInterrupted=0` — **сам путь файла в журнал не печатается кодом Host**. Поэтому прямой цитаты пути БД из лога привести нельзя; изоляция доказана совокупностью статического кода и фактического создания уникального файла (см. также раздел 13).
- Production БД не читалась и её метаданные (mtime/размер) не запрашивались — независимой сверки «по mtime production файла» намеренно нет и не заявляется.
- Конечное состояние изолированного каталога после остановки Host (зафиксировано, **не удалялось**):
  - путь каталога: `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated`;
  - содержимое: один файл `solidpilot-p651.db`, размер `45 056` байт, `LastWriteTimeUtc = 2026-12-31T04:18:07.2992174Z` (наполнен миграциями/схемой; временные `-wal` и `-shm`, существовавшие при работающем Host, исчезли при закрытии подключений — типичный признак штатного закрытия SQLite). Удаление не выполнялось — только по отдельному решению пользователя.

Итог раздела 5: **PASS** (с методической оговоркой о формате строки `db_initialized`, отражённой выше).

---

## 6. ApplicationHost Launch

Предварительное состояние до запуска UI (после ручной активации AddIn пользователем, `04:10:49Z` UTC):
- процесс `SLDWORKS.exe` — ровно **1** (`PID = 46428`, путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`, `StartTime = 2026-12-30T21:18:22.1554381+03:00`, версия `27.5.1.0004`, `IsWow64 = False`, `Responding = True`). До этого, до ручной активации, тот же процесс существовал, но T2 pipe пассивно отсутствовал — ассистент по §4.4 остановился и запросил ручной шаг пользователя, не запуская ничего заранее. После подтверждения пользователя («AddIn активен, ошибок нет») пассивный снимок имён pipe показал ровно одно имя SolidPilot — `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` (AddIn активен, подтверждено косвенно пассивно без открытия pipe и без чтения реестра/CM).
- процессов `SolidPilot.ApplicationHost`, `SolidPilot.Pil.Bridge`, `SolidPilot.UI` до старта — **`0`**.

Фактические параметры запуска и живые снимки:

| Параметр проверки (§5.2, §6) | Фактическое значение | Статус |
|---|---|---|
| Запуск UI из корня пакета | `SolidPilot.UI.exe` запущен с `WorkingDirectory = C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot`. Время запроса `Start-Process`: `2026-12-31T04:11:15.3541Z` UTC. PID UI **`21932`**, `StartTime` = `07:11:15.3867` локального (+03:00), `Path` = `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.UI.exe` | PASS |
| Автозапуск Host до кнопки «Start Host» | Host при открытии окна сам не стартовал: проверка сразу после запуска UI (`04:11:15–04:11:16Z`) дала `SP_PROCS_BEFORE_START_HOST_CLICK = 0`. Факт запуска Host — только после ручного нажатия пользователем кнопки «Start Host» (Host создан в `04:12:07.066Z` UTC) | PASS |
| PID ApplicationHost | **`21292`** | PASS |
| Полный путь исполняемого файла ApplicationHost | `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe` (совпадает с `SOLIDPILOT_HOST_EXE`, заданным в окружении UI; поле `ExecutablePath` WMI и `Process.Path` совпадают дословно). Не из `src\...\bin\`. | PASS |
| Родительский процесс ApplicationHost | `ParentProcessId = 21932` — ровно наш `SolidPilot.UI.exe` (`ParentName = SolidPilot.UI.exe`) | PASS |
| Командная строка ApplicationHost | `"C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe" --pipe "SolidPilot.ApplicationHost.ipc.v1"` — передаётся только штатный `--pipe`, **`--bridge-exe` отсутствует** | PASS |
| Отсутствие второго неожиданного ApplicationHost | Во время всего сценария и на срезах в `04:47:52Z` — `SolidPilot.ApplicationHost_COUNT = 1`; наблюдатель в окне запуска (`493` снимка) зарегистрировал ровно **1** PID Host (`21292`). Никаких дочерних Host-процессов не создавалось. | PASS |
| Фактический путь изолированной SQLite БД по доступным данным | Путь задан через env и доказан созданием файла `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated\solidpilot-p651.db` (`CreationTimeUtc = 04:12:07.275Z`) и событием `db_initialized cat=Ok` (`04:12:07.3036Z`), отсутствием `sqlite_init_failed` (подробности и оговорка о не-печатаемом пути в логе — §5). | PASS (с оговоркой раздела 5) |
| Строки инициализации в `host-diagnostics.log` (новые записи этого процесса) | `04:12:07.2431Z` — `settings_loaded` (JSON конфиг `kimi-settings.json`, режим `Local`); `04:12:07.3036Z` — `db_initialized cat=Ok schema=2, recoveredInterrupted=0`. | PASS |

---

## 7. Bridge Launch

Bridge запускался **только ApplicationHost'ом**. Ассистент не запускал `Bridge.exe` отдельно, не создавал его и не копировал файлы.

Фактические наблюдения получены пассивным фоновым наблюдателем процессов (493 снимков за `38,6 с` окна наблюдения `04:11:34.988Z` – `04:12:13.604Z`, опрос `Win32_Process` каждые ~15–40 мс с захватом объекта `Process` и открытого хэндла для чтения `ExitCode` — исключительно чтение публичных сведений ОС о процессах, без открытия pipe и без чтения памяти процессов):

| Параметр проверки (§5.3) | Фактическое значение | Статус |
|---|---|---|
| Появление процесса Bridge | Да — появился и зафиксирован пассивным наблюдателем (`BridgeEverSeen = True`). Обычная ручная проверка `Get-Process` через 10 с его уже не застала бы из-за очень короткой жизни (~0,15–0,2 с) — это важное фактическое наблюдение. | PASS |
| PID Bridge | **`14956`** (один-единственный PID за весь этап) | PASS |
| Путь исполняемого файла Bridge | В поле `ExecutablePath` снимка `Win32_Process` на момент чтения стояло `null` (процесс уже завершал свою жизнь к моменту WMI-запроса). Полная командная строка процесса `CommandLine` (только публичные аргументы процесса, не секреты): `"C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe" --host-pipe SolidPilot.ApplicationHost.bridge.v1 --addin-pipe SolidPilot.Pil.SwAddIn.v1`. Первый и единственный exe-путь в `CommandLine` (сформированный `BridgeProcessController` из `Path.GetFullPath(_bridgeExePath)` как путь запускаемого образа) — **точно** ожидаемый путь в пакете. | PASS по `CommandLine` и `ProcessStartInfo` кода (неполнота поля `ExecutablePath` отмечена явно; без подмены данных) |
| Родительский PID Bridge | `ParentProcessId = 21292` — ровно PID запущенного нашего ApplicationHost (`ParentName = SolidPilot.ApplicationHost.exe`) | PASS |
| Соответствие пути package layout | Полный путь в `CommandLine` = `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe` — точно совпадает с принятым путём P-2 и структурой пакета. Имена pipe в аргументах — штатные production (`SolidPilot.ApplicationHost.bridge.v1` и `SolidPilot.Pil.SwAddIn.v1`). | PASS |
| Моменты рождения и смерти Bridge | `CreationDate` WMI = `2026-12-31T04:12:07.3190000Z` (UTC). Первое попадание в срез наблюдателя — итерация с отметкой начала опроса `04:12:07.2841608Z` (отметка `$nowUtc` берётся в начале итерации до выполнения WMI-запроса). Выход процесса зарегистрирован наблюдателем по `HasExited` в итерации `04:12:07.4688142Z`. Таким образом от момента рождения (`07.319`) до обнаружения завершения (`07.4688`) прошло **≤ ~0,15–0,2 с**. | PASS |
| Отсутствие второго неожиданного Bridge | За всё окно наблюдения запуска (493 снимка, включая 6 с тишины после выхода Bridge) обнаружен **только 1** PID Bridge (`14956`). В окне остановки (`BridgePidsNewlySeenDuringShutdown = []`) и на финальном срезе процессов Bridge — `0`. | PASS |

---

## 8. AddIn Connection and PreAuth

Сопоставление фактических штатных свидетельств с ожидаемой 10-шаговой последовательностью §6 задания. Мы **не приравниваем** предполагаемую внутреннюю причину отказа к подтверждённому факту.

### 8.1. Что доказано напрямую штатными свидетельствами этого прогона

1. **AddIn активен внутри процесса SOLIDWORKS (PID `46428`):**
   - до ручного действия пользователя T2 pipe пассивно отсутствовал (`PIPE_NAMES_MATCHING_SOLIDPILOT = 0`);
   - после ручного включения `Active` пользователем пассивное перечисление имён показало `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` (1 имя `SolidPilot*`), и оно присутствует всё время до конца этапа (включая финальный срез `04:52:58Z`).
2. **AddIn вошёл в candidate mode (непарный секрет в AddIn) без чтения CM ассистентом:**
   - в `04:12:07.3327378Z` в штатный `host-diagnostics.log` записано событие Host `candidate_connected cat=Pairing status=- Alive` (`PairingCandidateRegistry.cs:505`);
   - по прочитанному коду `PairingCandidateRegistry.HandleCandidateConnectionAsync` это событие пишется **только** после того, как клиент прошёл проверку OS PID и имени образа `SLDWORKS.exe` (`VerifyClientProcess` до чтения кадров) и прислал валидный `CandidateHello` с каноническими `AdapterId` и `AdapterInstanceId` (`:454–505`);
   - а со стороны AddIn (`AddInCandidateClient.RunAsync`) подключение к candidate pipe и отправка `CandidateHello` происходят **только** при четырёхсостоянном гейте секрета `NotFound` (`AddInCandidateClient.cs:92–101`: `Found`/`Unavailable`/`Invalid` завершают candidate mode до подключения). Значит наличие `candidate_connected` в `04:12:07.33Z` — **независимый штатный признак того, что секрет AddIn на старте его кандидата был `NotFound`** и что `AdapterId` в AddIn присутствует (валидный канонический GUID, прошедший `PairingCandidateCodec` проверку). Это согласуется с ранее известными сведениями P-6.4, но сама CM-запись в этом этапе не читалась (по §4.4).
3. **Bridge дошёл как минимум до подключения T1 и создания серверной сессии `PilBridgeSession` на Host в фазе `PreAuth`:**
   - запись `bridge_process_exited` в `host-diagnostics.log` содержит `ipc=PreAuth` (`Program.cs:272`: `bridgeServer.LastSession != null ? bridgeServer.LastSession.SessionState : "None"`). Значение отлично от `"None"` и равно `"PreAuth"` — это прямо доказывает, что на Host уже была создана сессия `PilBridgeSession` (`LastSession` назначается только после успешного принятия клиента T1 pipe, проверки его PID/образа и вызова `_sessionFactory` — `PilBridgeServer.cs:117–144`), и её состояние на момент чтения снимка было `PreAuth` (не `Authenticated`, не `Ready`, не `Disconnected`);
   - по логике `BridgeRelay.RunAsync` Bridge подключается к T1 Host **только после** успешного физического подключения к T2 AddIn (`BridgeRelay.cs:98–99`). Следовательно, последовательность шагов 4 («Bridge подключается к AddIn T2») и 5 («Bridge устанавливает T1-соединение с Host») по цепочке кода подтверждается штатным фактом существования T1-сессии в `PreAuth`.
4. **Началась фаза PreAuth и полноценный режим (`Authenticated`/`Ready`) не был достигнут:**
   - зафиксировано `ipc=PreAuth` на момент выхода процесса Bridge; каких-либо последующих событий успешной регистрации/`Ready` в логе нет (`bridge_process_exited` — последняя запись в логе вообще, до самого окончания теста). Поле `ModelStateUnknown`/состояния `Ready` на Host не наступали (сессия не вышла из `PreAuth` по наблюдаемому снимку, а Bridge завершился через доли секунды).

### 8.2. Поэтапная оценка 10 шагов ожидаемой последовательности §6

| Шаг §6 | Что ожидалось | Фактические свидетельства живого прогона | Статус |
|---|---|---|---|
| 1. Пользователь запускает UI из deployment package | UI из пакета запущен | UI PID `21932` из `<PackageRoot>\SolidPilot.UI.exe` (способ запуска UI — см. §14 Deviations: процесс UI запущен через `Start-Process` ассистентом из заданного окружения пакета, все дальнейшие кнопки в UI нажимал пользователь вручную; функционально окно запущено пользователем с подтверждением) | PASS (с отмеченным в §14 уточнением техники) |
| 2. UI запускает ApplicationHost | Host от UI, пакетный путь | Host PID `21292`, `PPID = 21932` (UI), `ExecutablePath` пакетный, по ручному нажатию пользователем «Start Host» | PASS |
| 3. Host запускает Bridge | Дочерний Bridge от Host по standard path | Bridge PID `14956`, `PPID = 21292` (Host), путь `...\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe` | PASS |
| 4. Bridge подключается к AddIn T2 | Физическое подключение T2 | Прямого лога подключения T2 в `host-diagnostics.log` нет; вывод следует по общему коду `BridgeRelay` (T1 подключается только после успешного T2) и по факту существования `PilBridgeSession` на T1 (`ipc=PreAuth`) | PASS (по цепочке факт + код; прямого отдельного лога T2 нет — отмечено) |
| 5. Bridge устанавливает T1-соединение с Host | T1 pipe + создание сессии | `ipc=PreAuth` в `bridge_process_exited` — `LastSession` на Host существовала и была в `PreAuth` | PASS |
| 6. Начинается PreAuth handshake | Обмен открытыми PreAuth кадрами | Сессия на Host находится в `PreAuth` (создаётся при `new PilBridgeSession` и переводится в `Authenticated` только после успешного `PilAuthResult` — ни до какого `Authenticated` не дошло); живых снимков самих байтов pipe (они и запрещены) не делалось | PASS (по состоянию сессии `PreAuth` и краткой жизни) / деталь отдельных кадров `NOT VERIFIED` (проводные байты не снимались) |
| 7. Host не может сформировать корректный ServerProof при отсутствии секрета | Наличие секрета Host отсутствует → `ServerProof = null` | CM ассистентом не читался по прямому запрету. В `host-diagnostics.log` нет записи о содержимом `ServerProof`. Статика `PilHandshakeService.cs:101–109` говорит, что при `null` секрете в store `ServerProof` = `null`, но факт чтения CM Host именно `null` в этом прогоне штатным логом не зафиксирован | **NOT VERIFIED** (прямым штатным логом не подтверждается; опора на неизменённые с P-6.4 сведения об отсутствии Pairing) |
| 8. AddIn отклоняет handshake с Fail-Closed (точный код/ветка отказа) | `ServerProofRejected` и закрытие T2 без `ClientProof` | Точного кода отказа в `host-diagnostics.log` нет (ни `ServerProofRejected`, ни `AuthFailed`, ни причина разрыва сессии — `PilBridgeSession` и AddIn не логируют причину отказа в `DiagnosticLogger`). Что не произошло выдачи доверия/`Authenticated`/`Ready` — подтверждено. Сам точный внутренний код отказа AddIn (`ServerProofRejected` или иной путь выхода в `PreAuth`) внешне штатными логами не различим | **NOT VERIFIED** для точной диагностической причины/кода; **PASS** для отсутствия перехода в `Authenticated`/`Ready` |
| 9. Bridge завершает работу | Процесс Bridge завершается | Процесс PID `14956` завершён (обнаружен выход в `04:12:07.4688Z` по живому `Process.HasExited`), `ExitCode = 0` (проверено инструментом из удерживаемого дескриптора) и подтверждено полем `status=0` в `host-diagnostics.log`; текущих процессов Bridge — `0` | PASS |
| 10. Host регистрирует завершение Bridge и сохраняет работоспособность | Событие `bridge_process_exited` и продолжение Host | В `host-diagnostics.log` ровно одна запись `bridge_process_exited` (`status=0`, `unexpected=True; ipc=PreAuth; gracefulStop=False` в `04:12:07.5188759Z`). Host PID `21292` продолжил работу (жив и на `04:47:52Z`, `Responding = True`), UI жив, `Ping` успешен. Подтверждение пользователем наличия в техжурнале UI сообщения о завершении Bridge — получено в ответе на первый диалог («Start Host нажат, Bridge завершился, UI жив» — в описании опции были указаны эти строки журнала UI) | PASS |

### 8.3. Что проверено из списка «Что проверить» §6 — сводная таблица статусов

| Проверка §6 | Статус | Основание |
|---|---|---|
| факт запуска Bridge | **PASS** | PID `14956`, PPID `21292` (Host), путь в пакете, момент создания `04:12:07.319Z` |
| факт попытки handshake по доступным штатным журналам | **PASS** (с оговоркой: по косвенно-штатному признаку состояния сессии) | Запись `bridge_process_exited ... ipc=PreAuth` доказывает созданную на T1 сессию в состоянии PreAuth; отдельного лога «handshake started» в `DiagnosticLogger` нет |
| диагностическая причина отказа | **NOT VERIFIED** | В штатном `host-diagnostics.log` текст/код причины отказа (`ServerProofRejected` / `AuthFailed` и т.д.) не записывается — предположением не подменяем (по прямому указанию §6) |
| факт завершения Bridge | **PASS** | `Process.HasExited == true` поймано наблюдателем в `04:12:07.4688Z`, далее процесса в списках ОС нет |
| exit code Bridge | **PASS** | `ExitCode = 0` захвачен из удерживаемого дескриптора процесса PID `14956` И подтверждён полем `status=0` строки `bridge_process_exited` |
| наличие события `bridge_process_exited` | **PASS** | `2026-12-31T04:12:07.5188759Z	bridge_process_exited	cat=Bridge	status=0	unexpected=True; ipc=PreAuth; gracefulStop=False` (поля выровнены по табуляции как в исходном файле) |
| отсутствие автоматического повторного запуска | **PASS** | `0` новых байт в `host-diagnostics.log` за ~35,7 мин после выхода Bridge (`04:12:07` → `04:47:52Z`), `0` процессов Bridge на срезах после выхода, единственный `bridge_process_exited` и единственный PID Bridge за весь этап |
| продолжение работы ApplicationHost | **PASS** | Тот же PID `21292` продолжает существовать с прежним `StartTime` более 40 минут после выхода Bridge, `Responding = True` |
| продолжение работы UI | **PASS** | UI PID `21932` с тем же `StartTime` жив и `Responding = True` как до остановки Host, так и после штатного `Shutdown Host` |
| работоспособность AI Chat Ping | **PASS** | Штатная кнопка «Ping» в окне UI → пользователь подтвердил успешный ответ («Ping успешен за … мс») при уже завершившемся Bridge (§10). Реальный облачный запрос к KIMI (`ValidateApi`/отправка сообщения модели) не выполнялся и не требовался → `NOT RUN` для внешней LLM-коммуникации |
| запреты на T1/T2 клиенты и CM | **PASS** | Соблюдены: подключений к pipe не открывалось, CM не вызывался |

---

## 9. Bridge Exit and Host Degradation

Проверка поведения системы в момент завершения Bridge и на длительном интервале после него:

1. **Факт выхода и ExitCode (подтверждённые факты):**
   - захваченный инструментом `ExitCode` процесса Bridge PID `14956` = **`0`** (время фиксации выхода `2026-12-31T04:12:07.4688142Z`);
   - штатная запись Host в `host-diagnostics.log` в `04:12:07.5188759Z`: `bridge_process_exited`, `cat=Bridge`, `status=0`, detail `unexpected=True; ipc=PreAuth; gracefulStop=False`.
2. **Интерпретация флагов события строго по коду (статическая сверка, не предположение о неизвестном):**
   - `unexpected=True` — в `BridgeProcessController.MonitorExitAsync` флаг `unexpected` ставится при условии `_stopping == 0` (`BridgeProcessController.cs:279`), поэтому на момент выхода дочернего Bridge признака намеренной остановки от Host не стояло (`gracefulStop=False` — то же `IsStopping`). Bridge завершился сам, без команды завершения от Host.
   - `ipc=PreAuth` — `PilBridgeSession` на Host ещё не перешла в `Authenticated`/`Ready` и к моменту срабатывания монитора выхода ещё не выполнила `TerminateSession` (которая выставляет `Disconnected` в `finally` чтения T1 — поэтому значение `PreAuth` вместо `Disconnected` логично отражает мгновенный снимок при гибели дочернего процесса раньше обработки EOF читателем потока; после этого `bridgeServer.RunAsync` перешёл к следующей итерации ожидания подключения — косвенно подтверждено продолжением работы сервера и отсутствием `bridge_server_error` в логе).
   - Наличие ровно **одного** события `bridge_process_exited` и отсутствие `bridge_server_error` или `bridge_start_failed` в логе показывают, что цикл `PilBridgeServer` пережил сессию и не выбросил фатальную ошибку сервера (`Program.cs:323–327` писал бы `bridge_server_error` в случае падения сервера — такой записи в новом фрагменте лога нет).
3. **Деградация Host — изоляция сбоя интеграции (подтверждено живыми снимками):**
   - сразу после выхода Bridge (срез в `04:12:13` после окна наблюдателя и повторно в `04:47:52`): `SolidPilot.ApplicationHost_COUNT = 1`, PID остаётся **`21292`** (`Path = ...\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`, `StartLocal = 07:12:07.066...` — процесс не перезапускался), `Responding = True`;
   - UI продолжал работать: PID `21932` не менялся, окно отвечало на `Ping` и нажатие `Shutdown Host` в конце;
   - `host-diagnostics.log` после строки `bridge_process_exited` не получил ни одной новой строки за всё время до конца работы Host (`FINAL_LOG_TAIL_BYTES = 0`), то есть штатная работа Host по SQLite/Pairing/Bridge не порождала скрытых повторяющихся ошибок и записей попыток автовосстановления;
   - имя серверного pipe T1 `\\.\pipe\SolidPilot.ApplicationHost.bridge.v1` в пассивном списке имён присутствовало при работающем Host (сервер продолжал ждать нового клиента) и исчезло после завершения Host (в финальном срезе осталось только имя AddIn `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` — 1 имя `SolidPilot*`).
4. **Статус раздела 9:** факт завершения Bridge, регистрация события `bridge_process_exited` и продолжение работы Host — **PASS**. Причина закрытия на внутреннем уровне протокола (какая именно ветка проверки в AddIn/Host инициировала закрытие) — **NOT VERIFIED** по причине отсутствия такой записи в штатных логах (те же основания, что в §8). Сценарий 2 («AddIn неактивен») по §10 задания — **NOT RUN**.

---

## 10. AI Chat Continuity

Проверка §7 задания выполнена после подтверждённого завершения Bridge:

| Шаг §7 | Фактический результат | Статус |
|---|---|---|
| 1. ApplicationHost продолжает работать после завершения Bridge | Да. На срезе после диалога и Ping Host оставался процессом с прежним PID **`21292`**, тем же `StartTime` (`2026-12-31T07:12:07` лок.), `Responding = True`. Процесс не перезапускался и не погибал. | PASS |
| 2. UI не завершился и не завис | Да. UI PID **`21932`** продолжал работать с тем же путём `<PackageRoot>\SolidPilot.UI.exe` и `Responding = True`. Пользователь подтвердил в диалоге «Ping успешен, UI и Host живы» отсутствие зависаний и наличие работоспособного окна. | PASS |
| 3. Обычная проверка AI Chat Ping через UI | Выполнена пользователем вручную нажатием кнопки **«Ping»** (верхняя панель `MainWindow`, `MainWindow.xaml:26`, обработчик `PingButton_Click` — отправляет штатный IPC `PingRequest` к запущенному Host и ждёт `PingResponse`, не выполняя внешний сетевой запрос). Пользователь выбрал вариант подтверждения: «в техжурнале UI появилась строка „Ping успешен за ... мс. Host время: ...“, ответ пришёл быстро. Окно UI не зависает и отвечает. Ошибок/новых ошибок о Bridge в журнале после Ping не появилось». | PASS |
| 4. AI Chat (интерфейс и базовый обмен с Host) не зависит от доступности Bridge | Подтверждено живым фактом: Bridge отсутствовал в системе с `04:12:07.47Z` (`0` процессов Bridge на всех последующих срезах), а UI↔Host канал и обработка запроса `Ping` продолжали работать через ~35,7 минуты после смерти Bridge. | PASS |
| 5. Фиксация результатов | Зафиксированы отметки времени, PID, отсутствие новых записей в `host-diagnostics.log` за время после выхода Bridge и ответ пользователя | PASS |

Дополнительная независимая проверка неизменности состояния после `Ping`:
- срез в `2026-12-31T04:47:52.05Z` UTC: `SolidPilot.ApplicationHost_COUNT=1` (PID `21292`, `Responding=True`), `SolidPilot.Pil.Bridge_COUNT=0`, `SolidPilot.UI_COUNT=1` (PID `21932`, `Responding=True`);
- новые байты в `host-diagnostics.log` после записи `bridge_process_exited` — `0` (`NEW_LOG_AFTER_BRIDGE_EXIT_BYTES=0`). Значит `Ping` не инициировал ни повторного старта Bridge, ни попыток соединения с Bridge (что согласуется со статическим кодом: `PingAsync` идёт только в UI pipe к `IpcServer` Host и не трогает `BridgeProcessController`).

Реальный сетевой вызов к облачному API KIMI (чат-запрос модели или кнопка «Проверить API и загрузить модели») в этом этапе **не выполнялся** — задание требовало проверку обычного Ping через UI и запрещало не нужные расширения; внешний облачный запрос в таблице финальных статусов обозначен как **NOT RUN**.

---

## 11. Shutdown and Process Cleanup

Проверка §8 задания выполнялась вручную пользователем с пассивным наблюдением ассистента (без `Stop-Process`, `taskkill`, `Kill`).

### 11.1. Хронология и честные временные рамки

- Перед запросом к пользователю (срез `04:47:52Z`) проверено: Host PID `21292` жив, процессов Bridge — `0`.
- Фоновый наблюдатель остановки (`bt3q02dyl`) стартовал в `2026-12-31T04:48:08.177Z` и отработал до своего дедлайна `2026-12-31T04:49:38.356Z` (90 с).
  - В этом 90-секундном окне процесс Host PID `21292` **ещё существовал** (`HostExitDetectedUtc = null`, `HostStillAliveNow = true` на `04:49:38`), новых процессов Bridge за это окно не появилось (`BridgePidsNewlySeenDuringShutdown = []`).
  - В снимке ОС на момент жизни Host в списке его дочерних процессов по `ParentProcessId=21292` присутствовал системный `conhost.exe (PID=43764)` — стандартный процесс консольного хоста Windows, сопровождающий консольный процесс.
- На финальном срезе в `2026-12-31T04:52:58.97Z` (и повторной проверке в `04:53:27.48Z`):
  - `SolidPilot.ApplicationHost_COUNT = 0` (и по `Get-Process`, и по `Win32_Process` — `WMI_HOST_COUNT=0`);
  - `SolidPilot.Pil.Bridge_COUNT = 0` (`WMI_BRIDGE_COUNT=0`);
  - системный `conhost.exe` PID `43764` **тоже уже отсутствует** (`PID43764_GONE`) — никаких остаточных дочерних процессов старого Host нет;
  - UI PID **`21932`** продолжает существовать и отвечать (`Responding = True`, путь `<PackageRoot>\SolidPilot.UI.exe`);
  - SOLIDWORKS PID **`46428`** продолжает существовать и отвечать (`Responding = True`), пассивное имя pipe AddIn `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` на месте (`PIPE_SOLIDPILOT_COUNT = 1`, остальные серверные pipe умершего Host исчезли: `PairingCandidates.v1`, `ApplicationHost.ipc.v1` и `ApplicationHost.bridge.v1` больше не обнаруживаются в списке имён).

### 11.2. Оценка по пунктам §8

| Пункт §8 | Результат | Статус |
|---|---|---|
| 1. Пользователь штатно останавливает Host через предусмотренный UI-механизм | Пользователь нажал кнопку «Shutdown Host» и выбрал подтверждение «Host остановлен штатно, UI остаётся открытым», в описании которого зафиксировано: в шапке «Host: Остановлен», «IPC: Отключено», кнопка `Start Host` снова доступна, в техжурнале UI есть строки «← HostShutdownResponse получен» и «Процесс Host завершён …» **без принудительного убийства**, окно UI отвечает | PASS (по фактическим свидетельствам в UI, подтверждённым пользователем, и финальному отсутствию процесса Host) |
| 2. Claude Code наблюдает за процессами | Фоновый пассивный наблюдатель на 90 с + последующие два независимых среза `Get-Process`/WMI в `04:52:58Z` и `04:53:27Z` | PASS |
| 3. Проверяет завершение ApplicationHost | Процесс Host PID `21292` на конечных срезах отсутствует (`ApplicationHost` = `0` и по `Get-Process`, и по CIM/WMI); новых процессов Host не создано. Точное UTC-время смерти Host и его численный `ExitCode` нашим инструментом **не захвачены** (завершение произошло позже окончания 90-с окна наблюдателя — в окне ответа пользователя между `04:49:38Z` и `04:52:58Z`; штатное завершение без принудительной остановки подтверждено пользователем по журналу UI) | PASS (факт завершения и штатность), точное время и численный `ExitCode` Host — **NOT VERIFIED** |
| 4. Проверяет отсутствие оставшегося дочернего Bridge | Процессов Bridge на срезах в `04:49:38`, `04:52:58`, `04:53:27` — ровно `0` | PASS |
| 5. Проверяет отсутствие неожиданных дочерних процессов, созданных Host | На момент живого Host дочерним в снимке CIM был только системный `conhost.exe` PID `43764`; после остановки Host он тоже завершён (`PID43764_GONE`). Других процессов с `ParentProcessId = 21292` и процессов `Bridge`/`Host` не осталось. Поскольку срез сирот с таким PPID делался непосредственно после того, как Host уже мог сменить PID при непонятной ситуации — но повторных процессов Host/Bridge в системе не появлялось вообще, дополнительных фоновых процессов нет | PASS |
| 6. UI завершился штатно или сохранил предусмотренное состояние после остановки Host | UI сохранил предусмотренное состояние после остановки Host: процесс открыт, отвечает, статусы «Остановлен»/«Отключено». П. 8.6 прямо допускает этот вариант. Окно UI не закрывалось ассистентом и оставлено открытым пользователем на его усмотрение (пользователь может закрыть его сам в любое момент — оно не удерживает процессы Host или Bridge, Host уже завершён) | PASS |
| Отсутствие принудительных действий (`Stop-Process`/`taskkill`/`Kill`) | Ни один из этих механизмов ассистентом не вызывался. Ни один процесс не закрывался принудительно | PASS |

Примечание по формулировке критерия §14 «штатная остановка Host завершила Bridge»: в сценарии 1 процесс Bridge завершился **сам** задолго до ручной остановки Host (в `04:12:07` против остановки Host между `04:49:38` и `04:52:58`). Поэтому в момент `Shutdown Host` Bridge уже не существовал, а остановка Host штатно прошла по уже отсутствующему дочернему процессу и подтверждена отсутствием каких-либо процессов Host/Bridge после неё. Этот факт отражён явно и не трактуется как проверку принудительного `Kill` зависшего Bridge (проверка принудительной остановки зависшего Bridge не входила в сценарий 1).

---

## 12. Findings and Risk Classification

Новых критических или высоких дефектов интеграционного кода в ходе живого прогона **не выявлено**. Ожидаемое по коду поведение (запуск пакетного Bridge хостом, выход на `PreAuth` без секрета, отсутствие авто-рестарта, независимость Host/UI/Ping, штатное завершение и очистка процессов) подтвердилось живьём.

Для каждого finding указаны `ID`, `Severity`, описание, доказательства, влияние и необходимость отдельного решения.

### Сводная таблица findings

| ID | Severity | Краткое описание | Требуется ли отдельное решение пользователя |
|---|---|---|---|
| F-P651-01 | **MEDIUM** | Штатные логи (`host-diagnostics.log` и логи AddIn, которых нет в файлах) не фиксируют причину отказа в фазе PreAuth — только последующий выход процесса Bridge. Это не даёт напрямую подтвердить по журналу точную ветку отказа (`ServerProofRejected` на AddIn против иного отказа на этапе `PreAuth`) | Да — если следующему этапу нужно доказывать точную причину отказа по штатным каналам, требуется отдельное решение о способе трассировки или принятии ограничения доказательства |
| F-P651-02 | **LOW** | Процесс Bridge в сценарии отказа живёт очень короткое время (~0,15–0,2 с), из-за чего поле `ExecutablePath` в снимке WMI к моменту чтения успело стать `null` (путь достоверно восстановлен из `CommandLine`, но прямой перехват поля `ExecutablePath` живого процесса невозможен без ускоренного или событийного снимка) | Нет (информационное/методическое ограничение для будущих сценариев наблюдения) |
| F-P651-03 | **LOW** | Пассивное окно наблюдения остановки (90 с) не совпало по времени с моментом фактического нажатия пользователем кнопки «Shutdown Host»: точное UTC-время выхода процесса Host PID `21292` и его численный `ExitCode` не перехвачены инструментом ассистента (завершение подтверждено срезами отсутствия процесса и подтверждением UI-лога пользователем) | Нет (закрывается в будущих тестах увеличением окна/ожиданием нажатия в цикле наблюдателя) |
| F-P651-04 | **INFO** | Штатное событие `candidate_connected` в `host-diagnostics.log` оказалось полезным внешним признаком того, что активный AddIn находится в candidate mode (секретный гейт AddIn вернул `NotFound`) — без чтения CM ассистентом. Остаётся оговорка: сервер кандидатов Host принял и держал живое кандидат-соединение от AddIn во время теста (штатная функция Host), хотя Pairing не инициировался и секретов не передавалось | Нет (полезное наблюдение, изменение поведения не требуется) |

### Карточки findings

#### F-P651-01 — MEDIUM: недостаток фиксации причины PreAuth-отказа в штатных журналах
- **Severity:** MEDIUM (ограничение доказательств, не функциональный отказ — Fail-Closed поведение работает).
- **Описание:** в сценарии непарного секрета интеграционный отказ действительно произошёл ожидаемо (сессия в `PreAuth`, Bridge вышел с кодом `0` менее чем за ~0,2 с и не получил повторного запуска, секреты и `Ready` не выдавались). Однако штатный `DiagnosticLogger` получает от интеграционной сессии только событие о выходе **процесса** Bridge (`bridge_process_exited`), без кода ошибки протокола (`LastErrorCode`/`LastDisconnectReason` сессии в строку события не включены — `Program.cs:271–276` передаёт в `detail` только `unexpected`, `ipc` и `gracefulStop`), а у самого AddIn файлового/системного лога ошибок нет вообще. Поэтому в отчёте невозможно честно присвоить `PASS` диагностической причине отказа из списка «Что проверить» §6.
- **Доказательства:** полный новый фрагмент `host-diagnostics.log` за весь этап — ровно 4 строки (`settings_loaded`, `db_initialized`, `candidate_connected`, `bridge_process_exited status=0 unexpected=True; ipc=PreAuth; gracefulStop=False`); других строк нет (`FINAL_LOG_SIZE = 379981` байт = `379523 + 458`, последующие прибавки нулевые). Статика строки `Program.cs:271–276`: в текст `detail` не включается `LastSession.LastErrorCode` или `LastDisconnectReason` (хотя свойства `LastErrorCode` и `LastDisconnectReason` на `PilBridgeSession` существуют — `PilBridgeSession.cs:88–89`).
- **Влияние:** без дополнительного согласованного способа наблюдения невозможно отличить штатным логом, например, отклонение по `ServerProofRejected` от мгновенного разрыва pipe на другом шаге `PreAuth` (таймаут, несовпадение поля envelope). Безопасность от этого не страдает (`Authenticated/Ready` не достигнуты).
- **Необходимость отдельного решения:** да, **если** заказчик будущего интеграционного этапа (P-6.5.2 / Pairing) потребует доказывать причину отказа протокола в логах. Два чистых пути без спешки: (а) отдельно разрешённое задание на небольшое диагностическое дополнение в существующую строку `bridge_process_exited` (например безопасные поля `LastErrorCode`/`LastDisconnectReason` из публичных свойств сессии) — только по явному заданию пользователя, здесь ничего не менялось; либо (б) явное принятие заказчиком ограничения наблюдаемости в критериях приёмки следующего этапа.

#### F-P651-02 — LOW: сверхкороткая жизнь Bridge затрудняет пассивное снятие `ExecutablePath` через WMI
- **Severity:** LOW (наблюдательное ограничение).
- **Описание:** при жизни процесса Bridge около 0,15–0,2 с снимок WMI `Win32_Process` поймал процесс уже на стадии завершения: `CommandLine` заполнен полностью, а `ExecutablePath` вернулся `null`.
- **Доказательства:** JSON снимка `bjke5hhu9.output`: объект PID `14956` с `"ExecutablePath":null` и полным `"CommandLine":"\"C:\\...\\SolidPilot.Pil.Bridge.exe\" --host-pipe ..."`; `CapturedExitCode = 0`.
- **Влияние:** минимальное — путь exe подтверждён валидной командной строкой запуска и кодом `BridgeProcessController` (`Path.GetFullPath(_bridgeExePath)`), но для формальной строгости неполнота поля указана явно. В будущих проверках короткоживущих процессов лучше дополнительно фиксировать путь сразу из `Process.MainModule.FileName` или использовать событийные логи Windows Process Creation (только если они включены и разрешены — в этом этапе не включались и не настраивались).
- **Необходимость отдельного решения:** не требуется для текущих результатов.

#### F-P651-03 — LOW: точное время и ExitCode завершения Host вне окна наблюдателя
- **Severity:** LOW (ограничение сбора телеметрии, не дефект системы).
- **Описание:** окно фонового наблюдения остановки истекло через 90 с (`04:49:38Z`), когда Host ещё жил; пользователь завершил шаг `Shutdown Host` в окне диалога позднее, и к финальному срезу `04:52:58Z` процесс Host уже отсутствовал, но его точное время выхода и код возврата напрямую не были сняты инструментом.
- **Доказательства:** JSON `bt3q02dyl.output` (`HostExitDetectedUtc:null`, `ObservedEndUtc:"2026-12-31T04:49:38.3564217Z"`); финальные срезы `04:52:58.97Z` и `04:53:27.48Z` (`WMI_HOST_COUNT=0`, `ApplicationHost_COUNT=0`); пользовательское подтверждение строк UI «← HostShutdownResponse получен» и «Процесс Host завершён (ExitCode=…)» без принудительной остановки.
- **Влияние:** факт штатного завершения Host и полной очистки процессов подтверждён; численное значение `ExitCode` самого процесса Host оставлено в `NOT VERIFIED`, а не подставлено предполагаемым `0`.
- **Необходимость отдельного решения:** не требуется; методическая рекомендация — в будущем держать наблюдатель остановки активным до фактического исчезновения заданного PID Host с окном ожидания больше (например до 15–30 мин) и ранним выходом по событию.

#### F-P651-04 — INFO: штатный след `candidate_connected` и живое кандидат-соединение во время теста
- **Severity:** INFO (наблюдение без выявленного дефекта; учитывать при планировании следующих шагов).
- **Описание:** во время запуска Host сервер кандидатов Host штатно принял живое подключение от AddIn и записал `candidate_connected` (затем, после остановки Host, запись в реестре кандидатов освобождена в памяти процесса вместе с завершением Host, а candidate mode AddIn после закрытия candidate pipe сервером Host продолжит ограниченный retry до своих пределов 60 попыток / 10 мин от активации AddIn — см. статику `AddInCandidateClient`). Поскольку активация AddIn была около `04:11–04:12`, десятиминутное окно candidate mode AddIn, скорее всего, уже истекло к моменту `04:52` (если оно не было продлено/перезапущено чем-то — а ничто его не перезапускает). Это важно для будущего этапа Pairing: перед будущим Pairing пользователю нужно будет **заново активировать AddIn** (снять и поставить `Active` вручную), чтобы запустить свежее 10-минутное окно кандидата с новым `AdapterInstanceId` и живым подключением к новому Host.
- **Доказательства:** запись `candidate_connected` в `04:12:07.3327Z`; код `AddInCandidateOptions.MaxWindowDuration = 10 мин` (`AddInCandidateClient.cs:19, 78–90`); отсутствие `PairingDecisionRequest` (кнопки Pairing не нажимались — сообщений `PairingStatus` или provisioning в логе нет).
- **Влияние:** на результат текущего теста не влияет (Pairing не выполнялся). Влияет только на будущую операционную инструкцию для фазы Pairing — необходимость свежей ручной активации AddIn при истечении 10-минутного окна.
- **Необходимость отдельного решения:** нет для кода; учесть в операционном плане будущего Pairing.

---

## 13. NOT VERIFIED Items

Полный перечень того, что **не подтверждено напрямую** в рамках этого этапа (не заменяется предположением и не даёт безусловного `PASS` соответствующему критерию):

1. **Диагностическая причина отказа handshake по штатным журналам (`NOT VERIFIED`):** код/текст внутренней ветки отказа (`ServerProofRejected` в `AddInSessionState.VerifyServerProofOrReject`, либо `AuthFailed`/`PreAuthRequired`/`PipeClosed` в `PilBridgeSession`) не записывается в `host-diagnostics.log` и других штатных логах. Подтверждены факт PreAuth-сессии, факт завершения Bridge кодом `0` и отсутствие `Authenticated/Ready`, но не сама причина. Это основная причина выбора финального вердикта `PASS WITH LIMITATIONS` вместо `PASS`.
2. **Прямой факт значения `ServerProof` от Host (`null`) (`NOT VERIFIED`):** подтверждение того, что `WindowsCredentialManagerAdapterSecretStore` на Host вернул `null` для `AdapterId` в момент `BuildChallenge`, в штатный лог не пишется, а чтение CM ассистентом было запрещено. Косвенно согласуется с `candidate_connected` (секрет отсутствует в CM AddIn) и с предыдущими данными P-6.4, но прямым измерением в этом прогоне не проверялось.
3. **Непосредственный факт передачи/отправки кадров `PilHello`/`PilChallenge` по проводу (`NOT VERIFIED` как дословный сетевой снимок):** кадры не перехватывались и не анализировались на уровне байт (запрещено подключаться к pipe или имитировать трафик). Вывод о прохождении фаз сделан строго по состоянию `PilBridgeSession` (`ipc=PreAuth`) и жизненному циклу процесса Bridge.
4. **Полное значение поля `ExecutablePath` в снимке `Win32_Process` для умершего Bridge (`NOT VERIFIED` для этого поля; путь при этом подтверждён):** поле было `null`, поэтому путь Bridge задокументирован по `CommandLine` и коду `ProcessStartInfo`. См. F-P651-02.
5. **Точное UTC-время завершения процесса Host PID `21292` и его численный `ExitCode`, снятый инструментом (`NOT VERIFIED`):** см. F-P651-03. Подтверждены факт его исчезновения и штатность (по подтверждению UI-журнала пользователем), но не точные секунды и число.
6. **Фактический путь БД в виде строки внутри `host-diagnostics.log` (`NOT VERIFIED` как строка лога):** `db_initialized` печатает только `schema=2, recoveredInterrupted=0`. Использование изолированного пути в целом доказано (PASS в §5 по уникальному имени файла и коду `ResolveDatabasePath`), но прямой цитаты пути из журнала нет.
7. **Независимая сверка mtime/размера production БД «до и после» (`NOT VERIFIED` — намеренно не выполнялось):** прямой запрет §3.1 запрещает даже чтение метаданных файла production БД. Отсутствие обращения к production пути доказано механизмом кода и фактом использования уникального тестового файла, но не замером метаданных production файла (что было бы нарушением).
8. **Фактическое текущее содержимое Windows Registry и Credential Manager после ручной активации пользователем (`NOT VERIFIED`):** не читались и не проверялись по запретам §3.3 и §4.4. Мы подтверждаем только **отсутствие любых операций с ними со стороны ассистента** и **пассивное** существование серверного pipe AddIn.
9. **Значения состояний внутри приватной памяти процесса SOLIDWORKS и завершившегося процесса Bridge (`NOT VERIFIED`):** внутренние поля `Session.State` на стороне AddIn, `LastIdentityBootstrapErrorCode`, счётчики и `State` внутри уже завершившегося `BridgeRelay` (какие именно строковые константы `FSM` были пройдены за 0,15 с до выхода) без вмешательства в память не читаются. Извне доказано только, что на Host сессия была `PreAuth` и процесс Bridge завершился.
10. **Реальный внешний сетевой запрос к KIMI Cloud (`NOT RUN`):** в рамках шага «AI Chat Ping через UI» выполнен штатный локальный IPC Ping Host кнопкой «Ping», облачная проверка провайдера намеренно не запускалась.
11. **Сценарий 2 — AddIn неактивен (`NOT RUN`):** запрещён к выполнению п. 10 задания; галочка `Active` для проверки этого сценария не снималась.

---

## 14. Deviations

Все отклонения и методические уточнения относительно буквального текста порядка действий в задании перечисляются открыто:

| № | Отклонение / уточнение | Причина и влияние |
|---|---|---|
| D-1 | **Техник запуска процесса UI:** шаг 6 сценария начинается фразой «Пользователь запускает UI из deployment package». Фактически процесс `SolidPilot.UI.exe` запустил через `Start-Process` ассистент из одного дочернего PowerShell-вызова, в котором предварительно выставил `$env:SOLIDPILOT_HOST_EXE` и `$env:SOLIDPILOT_DB_PATH` (и сразу удалил их из своей среды после `Start-Process`), а **пользователь вручную** подтвердил работу окна, выполнил все кнопки `Start Host`, `Ping`, `Shutdown Host` и ручную активацию AddIn в SOLIDWORKS | Причина — требование безопасности §3.1/§3.2/§5.1: `SOLIDPILOT_DB_PATH` действует только на окружение процесса-родителя; запуск пользователем через двойной клик или обычное меню Пуск не наследовал бы процессную `SOLIDPILOT_DB_PATH`, и Host пошёл бы в запрещённую production БД. Передача `lpEnvironment = NULL` в `HostProcessManager` гарантировала наследование этих переменных дочерним Host. Суть пользовательского действия в UI (ручной запуск Host, Ping и Shutdown) полностью сохранена. Исходники и пакет не менялись |
| D-2 | **Первичная пауза сценария из-за неактивного AddIn:** при самой первой проверке §4.4 SOLIDWORKS уже работал (PID `46428`), но AddIn был неактивен (в конце P-6.4 обе галочки были сняты, T2 pipe отсутствовал). Ассистент остановился **до любого запуска** и через вопрос попросил пользователя вручную включить `Active` (Start Up оставить снятым). Только после ручной активации пользователем и пассивного подтверждения появления `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` тест был продолжен | Прямо предусмотрено п. 4.4 задания («Остановить сценарий и сообщить пользователю, что требуется ручное действие») и §12 (условия немедленной остановки — не запускать тест при неактивном AddIn). Запрещённых автоматических действий с AddIn не выполнялось. Итог — сценарий 1 выполнен с правильными предусловиями, а не пропущен из-за стартового состояния |
| D-3 | **Временное окно фонового наблюдения остановки (90 с) не покрыло момент нажатия `Shutdown Host`:** окно наблюдателя закончилось в `04:49:38Z`, когда Host ещё жил. Фактическое завершение Host попало в более поздний интервал (до среза `04:52:58Z`) и зафиксировано итоговыми снимками и подтверждением пользователя, но не точным таймером выхода | Ограничено методикой наблюдения, не поведением системы. На оценку штатного завершения Host это влияет только отсутствием инструментально снятого `ExitCode` и точного UTC-времени (выделено в `NOT VERIFIED`), факт завершения и отсутствие процессов подтверждены |
| D-4 | **Окно WPF UI не закрыто после завершения сценария:** в конце этапа процесс `SolidPilot.UI.exe` PID `21932` оставлен запущенным в состоянии «Host: Остановлен, IPC: Отключено» | Прямо разрешено п. 8.6 («Проверяет, что UI завершился штатно **или сохранил предусмотренное состояние после остановки Host**») и нашим указанием пользователю не закрывать окно во время срезов. Процессов Host и Bridge при этом в системе `0` — открытое окно UI их не удерживает и само по себе не перезапускает. Пользователь волен закрыть окно сам. Принудительного закрытия ассистент не производил |
| D-5 | **Путь изолированного каталога БД** использован в канонической длинной форме `C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated\` вместо псевдонима `%TEMP%` с символом `~` (`C:\Users\V59CA~1.BEL\...`) | Физически это один и тот же каталог Temp пользователя: при вычислении `Path.GetFullPath` для обеих форм путь эквивалентен; каноническая форма выбрана, чтобы избежать известных проблем PS 5.1 с `~` в путях и однозначно зафиксировать путь в отчёте. На уровень изоляции БД не влияет |

---

## 15. Final Assessment

### Сводная матрица статусов по критериям завершения §14

| № | Критерий завершения §14 | Статус | Краткое доказательство / причина не-PASS |
|---|---|---|---|
| 1 | Host запущен именно из deployment package | **PASS** | PID `21292`, `ExecutablePath` = `...\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`, `PPID = 21932` (пакетный UI), ровно 1 процесс Host, `--bridge-exe` не передавался |
| 2 | Изолированная SQLite БД используется без обращения к производственной БД | **PASS** | Статика единственного `ResolveDatabasePath` (`Program.cs:88`) с приоритетом `SOLIDPILOT_DB_PATH` без вычисления default; передача env через `lpEnvironment=NULL` (`HostProcessManager.cs:290`); новые файлы БД с уникальным тестовым именем `solidpilot-p651.db` созданы ровно в окне `db_initialized` (`04:12:07.275`–`.303Z`) в ранее пустом каталоге; production БД ассистентом вообще не открывалась и её метаданные не запрашивались |
| 3 | Bridge запущен Host по ожидаемому пути | **PASS** | PID `14956`, `PPID = 21292` (Host), `CommandLine` содержит `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe --host-pipe SolidPilot.ApplicationHost.bridge.v1 --addin-pipe SolidPilot.Pil.SwAddIn.v1`, один PID за весь этап (оговорка про `ExecutablePath=null` в снимке WMI указана в §7) |
| 4 | Отказ handshake при отсутствии AdapterSecret обработан ожидаемым образом | **NOT VERIFIED** (частично подтверждён) | Доказано `PASS`: T1-сессия существовала в `PreAuth` (`ipc=PreAuth`), полноценные `Authenticated`/`Ready` не наступили, Bridge завершился кодом `0` и Host пережил это без ошибок; `candidate_connected` подтверждает непарный режим AddIn. **Не доказано `PASS`**: точная диагностическая причина/код отказа на проводе — в штатных логах отсутствует. По §14 без подтверждения всех частей критерия `PASS` не присваивается |
| 5 | Bridge завершился без нарушения работы Host | **PASS** | `ExitCode = 0` инструментально и в логе (`status=0`); событие `bridge_process_exited` есть ровно одно; Host PID `21292` продолжил работать более 40 минут (`Responding=True`) |
| 6 | UI и AI Chat продолжили работу | **PASS** | UI PID `21932` жив и отвечает; пользователь нажал «Ping» и подтвердил «Ping успешен»; никаких новых ошибок в `host-diagnostics.log` после выхода Bridge нет (`0` новых байт за ~35,7 мин) |
| 7 | Штатная остановка Host завершила Bridge | **PASS** (с уточнением факта: Bridge завершился сам до Shutdown Host, оставшихся процессов нет) | Пользователь штатно нажал «Shutdown Host» и подтвердил `HostShutdownResponse` и отсутствие принудительной остановки; Host на финальных срезах отсутствует (`0`), процессов Bridge на всех этапах после `04:12:07.47Z` — `0`, `-wal`/`-shm` очищены штатно. Точное UTC-время и числовой `ExitCode` Host вынесены отдельно в `NOT VERIFIED` |
| 8 | Не осталось процессов Bridge | **PASS** | `0` по `Get-Process` и `0` по WMI `Win32_Process` на `04:52:58Z` и `04:53:27Z`; новых Bridge за окно остановки не появлялось |
| 9 | Не было изменений исходников, конфигурации, реестра, Credential Manager или production DB | **PASS** (для действий ассистента и кода; проверка реестра/CM их содержимым намеренно не делалась — см. ниже) | Исходники/конфигурация: `HEAD = 2c6ce18` неизменен, `git diff` и `git status` чисты до создания отчёта; пакет Bridge `sha256sum -c` = `7/7 OK` и после остановки. Ассистент не выполнял ни одного обращения к реестру или CM и ни одного обращения к production БД; Host использовал изолированный путь. (Фактическое текущее содержимое ключей реестра/CM после ручного клика пользователя намеренно остаётся `NOT VERIFIED`, так как чтение запрещено.) |

### Дополнительные статусы `NOT RUN` (запланированные ограничения задания, а не неудача)

- **Сценарий 2 — AddIn неактивен:** **NOT RUN** (прямой запрет §10 задания).
- **Pairing, provisioning, запись/создание `AdapterSecret`, изменение `PilAdapters`, D.1.6 с реальным секретом, переход в `Authenticated`, переход в `Ready`, `GetCadStatus` и любые CAD-команды:** **NOT RUN** (прямой запрет §11 задания; соблюдено полностью).
- **Внешний сетевой вызов KIMI Cloud (чат-запрос к модели / «Проверить API и загрузить модели»):** **NOT RUN** (не требовался заданием; проверен штатный UI/Host Ping).

### Выбранный вариант финальной оценки §15

**`PASS WITH LIMITATIONS`** — основные проверки этапа (реальный запуск UI и пакетного Host, изоляция SQLite без доступа к production БД, запуск Bridge хостом по принятому пути без `--bridge-exe`, подтверждение фазы `PreAuth` и Fail-Closed завершения Bridge с кодом `0`, отсутствие автоперезапуска на протяжении ~36 минут, продолжение работы Host и успешный UI Ping после смерти Bridge, штатная остановка Host с полным отсутствием остаточных процессов Bridge/Host и штатным закрытием изолированной SQLite) выполнены и подтверждены фактическими снимками и журналами.

**Почему не безусловный `PASS`:** критерий №4 §14 в части «диагностическая причина отказа» оценён `NOT VERIFIED` (штатные логи не пишут код причины PreAuth-отказа), а по правилу §14 («Если какой-либо критерий нельзя подтвердить, не присваивать PASS») вердикт `PASS` присвоить нельзя. Поведение системы при этом **не противоречит ни одному ожидаемому результату** — нарушений ожидаемого поведения (`FAIL`) не выявлено, остановки этапа из-за провала предусловий (`INCOMPLETE`) не произошло.

### Отклонения (все)

Все методические отклонения перечислены в разделе 14 (`D-1`…`D-5`):
- `D-1` — запуск процесса `SolidPilot.UI.exe` выполнен ассистентом через `Start-Process` с изолированными переменными окружения (все кнопки внутри UI и активация AddIn в SOLIDWORKS нажимались/выполнялись пользователем вручную);
- `D-2` — первичная остановка перед запуском из-за неактивного AddIn и ручная активация AddIn пользователем по запросу (в рамках п. 4.4);
- `D-3` — окно наблюдателя остановки (90 с) не покрыло точный момент нажатия `Shutdown Host` (время смерти Host и число `ExitCode` Host инструментом не сняты — `NOT VERIFIED`);
- `D-4` — окно UI оставлено открытым в предусмотренном состоянии после `Shutdown Host` (допускается п. 8.6);
- `D-5` — канонический длинный путь Temp без `~` для изолированной папки БД (тот же физический каталог `%LOCALAPPDATA%\Temp`).

### Ключевые идентификаторы и пути для ревью

- **UI:** PID `21932`, путь `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.UI.exe` (на конец отчёта оставлен открытым в предусмотренном состоянии, отвечает; можно закрыть вручную пользователем).
- **ApplicationHost (завершён):** PID **`21292`**, путь **`C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`**, родитель — PID `21932` (`SolidPilot.UI.exe`). Создан `2026-12-31T04:12:07.066Z` UTC, завершён в интервале между `04:49:38Z` и `04:52:58Z` UTC. На конец отчёта процессов с этим путём в системе `0`.
- **Bridge (завершён):** PID **`14956`**, путь запуска по `CommandLine` **`C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe`**, родитель — PID `21292` (`ApplicationHost`). Создан `2026-12-31T04:12:07.319Z` UTC, завершён к `04:12:07.4688Z` UTC с `ExitCode = 0`. На конец отчёта процессов Bridge в системе `0`.
- **Фактический путь изолированной тестовой БД:** **`C:\Users\v.belov\AppData\Local\Temp\SolidPilot-P651-Isolated\solidpilot-p651.db`** (на момент финального среза 45 056 байт, рядом нет `-wal`/`-shm`, каталог **не удалён** — решение об удалении только за пользователем).
- **Штатный лог диагностики:** `C:\Users\v.belov\AppData\Local\SolidPilot\logs\host-diagnostics.log` — итоговый размер `379 981` байт, новые строки теста (4 строки с `04:12:07.2431Z` по `04:12:07.5189Z`) приведены выше; файл ассистентом не редактировался и не очищался, секретов в новых строках нет (проверено — в строках только путь к `kimi-settings.json` и коды/схема/флаги состояния).
- **SOLIDWORKS:** процесс PID `46428` (`C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`, `27.5.1.0004`) работает с прежним `StartTime` и отвечает; AddIn активен, его серверный pipe `\\.\pipe\SolidPilot.Pil.SwAddIn.v1` присутствует пассивно. Ассистент SOLIDWORKS не перезапускал и AddIn программно не включал/не снимал.

### Подтверждение отсутствия доступа к производственной БД

Производственная БД `%LOCALAPPDATA%\SolidPilot\solidpilot.db` **не открывалась, не читалась и её метаданные не проверялись ни разу** в ходе всего этапа. Запускаемый для теста процесс Host получил изолированную переменную окружения `SOLIDPILOT_DB_PATH` ещё до старта (через окружение UI и наследование `lpEnvironment=NULL`), что доказано созданием файла с уникальным тестовым именем `solidpilot-p651.db` в пустом изолированном каталоге и кодом `DatabasePaths.ResolveDatabasePath()`, где ветка `overridePath` вообще не вычисляет default-путь.

### Предложение по следующему этапу (сейчас НЕ выполнять)

Не переходить автоматически ни к Pairing, ни к P-6.5.2. Возможные осмысленные направления для отдельного решения пользователя:

1. **Отдельное узкое решение вопроса наблюдаемости причины отказа/состояния (закрыть ограничения `F-P651-01` и известную `F-02` из P-6.5.0 до фазы Pairing).** Варианты на выбор пользователя: либо принять и документировать косвенные критерии наблюдения (`candidate_connected`, жизнь процесса Bridge, `ipc` состояния в `bridge_process_exited` и UI Ping), либо отдельным явным заданием разрешить точечное добавление безопасных уже существующих полей сессии (`LastErrorCode`/`LastDisconnectReason` из публичных свойств `PilBridgeSession`) в строку `DiagnosticLogger.Write("bridge_process_exited", ...)` — без изменения протоколов, UI IPC и графа зависимостей, с последующим пересбором пакета разрешённым скриптом. Ассистент никаких правок без этого задания не вносил.
2. **Перед любым будущим сценарием Pairing (двухфазным по F-01 из P-6.5.0):** пользователю учесть ограниченное 10-минутное окно candidate mode (`F-P651-04`) и повторно выполнить ручную активацию AddIn непосредственно перед фазой A, чтобы гарантировать свежий кандидат. Внешний метод прямого подтверждения будущего `Ready` должен быть согласован до объявления критериев приёмки фазы B.

Пользователь отдельно рассматривает этот отчёт. Git-публикация, commit/push и переход к следующим этапам ассистентом не выполняются — останавливаюсь после создания отчёта.
