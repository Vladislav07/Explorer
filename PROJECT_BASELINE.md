# SolidPilot — Project Baseline

- **Document Status:** CURRENT
- **Baseline Commit:** `5e8eacec6bddce14690affa7144c4a5b414aae72`
- **Last Updated:** 2026-12-31
- **Scope:** Единый входной контекст актуального состояния SolidPilot и согласованного плана ближайших этапов P-7.1 — P-12 (только локальная копия репозитория, ветка `main`).
- **Related Documents:** `ARCHITECTURE.md`, `DECISIONS.md`, `INTEGRATION_STATUS.md`, `TECHNICAL_DEBT.md`, `WORKSTREAMS.md`, `CLAUDE.md`

**Область действия и правило обновления:**
`PROJECT_BASELINE.md` — основной входной документ проекта (читается первым после `CLAUDE.md`). Он фиксирует базис на указанном `Baseline Commit`, а не заменяет исходный код, `CLAUDE.md` или первичные архитектурные спецификации. Обновляется только по отдельному согласованию с пользователем: при смене базового коммита (`Baseline Commit`), завершении этапа дорожной карты или принятии пользователем нового решения, влияющего на статус/план. Правки кода сами по себе без согласования не обновляют этот документ автоматически; в момент чтения всегда сверять фактический `HEAD` и `git status` с указанным выше `Baseline Commit`.

---

## 1. Назначение SolidPilot

SolidPilot — интеллектуальная инженерная платформа для CAD-моделей, сборок, конструктивных связей, механизмов и инженерной документации. Долгосрочное направление — собственные структурированные инженерные представления с контролируемым доступом к CAD-системе; языковая модель KIMI.AI выполняет языковой интеллект, но не заменяет локальное ядро и не исполняет произвольный код или CAD-команды напрямую (`CLAUDE.md` §§1, 10; `SolidPilot Technical Architecture Specification v1.md` §§1–2).

Утверждённая целевая среда CAD: **SOLIDWORKS 2019** (фактическая машина проверки — **SOLIDWORKS 2019 SP5 x64**, `27.5.1.0004`, Interop `27.5.1.4`).

## 2. Текущее состояние и версия разработки

На момент `Baseline Commit` (`5e8eace`) проект находится в состоянии:
- **AI Chat v0.1 — реализован** (WPF UI `net48`, ApplicationHost `net10.0`, Named Pipe UI IPC v1 с версионными JSON DTO, потоковая передача от KIMI.AI, отмена, локальная история и SQLite persistence, управление ключом через Windows Credential Manager). `SOURCE VERIFIED` по составу файлов и классов `src/SolidPilot.*` (работоспособность чата в живом прогоне P-6.5.1 подтверждена на уровне Host/UI и `Ping` — `REPORTED` по `Report_P-6.5.1`).
- **Integration Foundation и Pairing — реализованы в коде** (G-1…G-6, P-1…P-4.2.1): E2E аутентификация и защищённые кадры (`PilProtectedFrame`), серверная сессия Host, транспортный Bridge и AddIn COM, SQLite таблица доверия `PilAdapters`, UI Pairing с живым discovery кандидатов и одноразовым `PromptToken`, персистентный `AdapterId` AddIn и 4-состоянный статус секрета, скрипт пакетирования.
- **Интеграция с живым SOLIDWORKS — в стадии ранних контролируемых проверок, НЕ завершена:**
  - регистрация AddIn на машине выполнена и строка `SolidPilot` появлялась в `Tools → Add-Ins…` (`REPORTED` — `Report_P-6.2` → `04b34b086ca25d591a6524944b7d826dd6188eb2`, ручной P-6.3 и подтверждения P-6.4);
  - ручная активация и начальная инициализация AddIn (identity bootstrap, `AdapterId` создан в CM, серверный pipe T2 поднимался и закрывался) подтверждены (`REPORTED` — `Report_P-6.4` → `d50c51fcbb3dc41604fd30902e2b1836506dedfb`);
  - живой запуск пакетного UI и Host и дочернего Bridge по штатному пути пакета с ожидаемым завершением Bridge на `PreAuth` (без секрета) и продолжением работы Host/UI/Ping проверен (`REPORTED` по эксплуатационной проверке `Report_P-6.5.1` → `075b57208b93512d24f684f2856c758851c76369`);
  - **Pairing на живом контуре не завершён; D.1.6 с боевым секретом, переходы `Authenticated`/`Ready` и реальные CAD-операции вживую не подтверждены (`NOT VERIFIED`).** Никакого «Integration Ready» как единого статуса нет (детально — в `INTEGRATION_STATUS.md`).

Текущая версия/стадия разработки: **подготовка к первому живому Pairing (переход от этапа Baseline Closeout P-7.1 к этапам P-8…P-12)**. Это документационный этап P-7.1; новый функционал в нём не реализуется.

## 3. Фактическая структура проекта

`SOURCE VERIFIED` на `Baseline Commit` (`SolidPilot.sln` и `.csproj` прочитаны напрямую):

- **`SolidPilot.sln` содержит ровно 4 проекта** — структура неизменна (Q-1, `CLAUDE.md` §11):
  - `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` — `netstandard2.0`, C# `7.3`, 0 `ProjectReference`, 0 NuGet.
  - `src/SolidPilot.Core/SolidPilot.Core.csproj` — `net10.0`, 0 `ProjectReference` (не ссылается даже на `Contracts`), 0 NuGet.
  - `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` — `net10.0` Exe, ссылки на `Contracts` и `Core`, единственный NuGet `Microsoft.Data.Sqlite` `10.0.16`.
  - `src/SolidPilot.UI/SolidPilot.UI.csproj` — WPF `net48` (`WinExe`), **классический non-SDK `.csproj` с явным списком `<Compile>`** (6 `.cs` файлов перечислены явно), ссылка только на `Contracts`, собирается полным VS MSBuild.
- **Интеграционные проекты вне `SolidPilot.sln`** (собираются по прямому пути к `.csproj`, не добавляются в `.sln`):
  - `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj` — `net10.0` Exe, framework-dependent, ссылка только на `Contracts`.
  - `integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj` — `net48`, C# `7.3`, ссылка только на `Contracts`, BCL `System.Runtime.Serialization`/`System.Windows.Forms` и Interop `sldworks`/`swpublished` с `EmbedInteropTypes=true`, `Private=false` (без `swconst`).
- **Тестовые runner-ы вне `SolidPilot.sln`** (консольные exe, не VSTest/xUnit; сборка и запуск — только по явному разрешению этапа):
  - `integrations/solidworks/tests/Pil.G1.Contracts.Tests/` (`net10.0` Exe → `Contracts` + `Core` + `ApplicationHost`; 33 группы `RunGroup`).
  - `integrations/solidworks/tests/Pil.G6.AddIn.Tests/` (`net48` Exe → AddIn + `Contracts`; 10 групп `RunGroup`; группа 7 и стартовый baseline читают реестр — учитывать при любых ограничениях доступа к реестру).
- **Организационная декомпозиция — 6 Workstreams (`WS-A`…`WS-F`)** по согласованному решению Q-1 (`DECISIONS.md` `Q-1`, `WORKSTREAMS.md`): это деление ответственности и каталогов, **не** новые `.csproj`. `WS-A` и `WS-B` делят один существующий проект `ApplicationHost` по папкам.

Подробная карта проектов и ссылок — в `ARCHITECTURE.md` (разделы 1–6); ответственность направлений — в `WORKSTREAMS.md`.

## 4. Основные компоненты и их назначения

| Компонент / процесс | Назначение | Основная точка входа / владелец |
|---|---|---|
| **SolidPilot.UI** (WPF `net48`) | Окно AI Chat, управление запуском и остановкой своего дочернего Host (Job Object), ручной UI Pairing и показ статусов. Не общается напрямую с Bridge или AddIn, не владеет секретами интеграции. | `App.xaml` / `MainWindow` (`src/SolidPilot.UI/MainWindow.xaml.cs`); процессный менеджер `HostProcessManager` |
| **ApplicationHost** (`net10.0`) | Локальный серверный процесс: чат/KIMI и SQLite история; UI Named Pipe сервер; сервер T1 для Bridge; владелец дочернего процесса Bridge; сервер Pairing candidate pipe и provisioning (`PilProvisioningCoordinator`), проверка `PairingGrant`, запись секретов Host в CM и доверия `Active` в `PilAdapters`; проверка разрешений. | `Program.Main` (`src/SolidPilot.ApplicationHost/Program.cs:26`) — **WS-B** (чат-оркестрация — **WS-A**) |
| **Bridge** (`net10.0`) | Отдельный процесс-ретранслятор между T1 (клиентом к серверу Host) и T2 (клиентом к серверу AddIn). Не знает секретов/ключей, не расшифровывает `Payload` и не принимает решения о разрешениях. | `Program.Main` (`integrations/solidworks/bridge/Program.cs:10`) — **WS-C** |
| **SOLIDWORKS AddIn** (`net48`, COM) | Загружается внутри процесса `SLDWORKS.exe`: identity bootstrap CM, управление контроллером и серверным pipe T2 на STA, E2E handshake D.1.6 клиентом, candidate mode при `NotFound` секрета и клиент provisioning, сохранение своей копии секрета в AddIn CM-запись, выполнение read-only чтения статуса CAD на STA. | `SwAddinEntry : ISwAddin` (`ConnectToSW`, `DisconnectFromSW`; CLSID `C44D1D03-1DD1-4D2B-9C12-495F3E768E68`) — **WS-D** |
| **Contracts** (`netstandard2.0`) | Единый общий слой контрактов, фрейминга, JSON кодеков, криптопримитивов E2E и provisioning-протоколов, используемый Host, Bridge, AddIn и частично UI. Изменение публичного контракта — только по отдельному согласованию пользователя. | `src/SolidPilot.Contracts/` — общий межкомпонентный слой (не частный проект одного направления) |
| **Deployment Package** | Скрипт упаковки Host + UI (плоско в корне пакета) и полного publish Bridge в `<PackageRoot>/integrations/solidworks/bridge/` с SHA-256 manifest и проверками безопасности путей. AddIn в пакет не входит. | `scripts/New-SolidPilotDeploymentPackage.ps1`; инструкция `Deployment Package.md` — **WS-F** |

## 5. Связанные документы Baseline

- **`ARCHITECTURE.md`** — актуальное описание архитектуры по коду: 4 проекта и внешние компоненты, каналы IPC, D.1.6, границы доверия, политики, Fail-Closed и ограничения V1.
- **`DECISIONS.md`** — единый реестр решений (`ACCEPTED`, `PROPOSED`, `SUPERSEDED`, `DEFERRED`) с источниками, коммитами и доказательствами, включая согласованные `Q-1` — `Q-8`.
- **`INTEGRATION_STATUS.md`** — честная пообластная картина интеграции (без общего флага «Integration Ready»), раздельно 8 стадий готовности и последовательность `P-8 → P-9 → P-10`.
- **`TECHNICAL_DEBT.md`** — классифицированный реестр долга, принятых ограничений V1 и открытых вопросов с целевым этапом решения (без искусственного раздувания задач).
- **`WORKSTREAMS.md`** — цели, границы, интерфейсы и правила самостоятельных изменений для `WS-A` — `WS-F`, включая общий статус `Contracts`.

## 6. Краткое описание PIL и взаимодействия компонентов

PIL (Project Integration Layer) в текущем коде — реализованный транспортно-интеграционный фундамент между `ApplicationHost` и SOLIDWORKS через отдельные компоненты (широкая спецификация `SolidPilot — Project Integration Layer Architecture Specification.md` описывает более широкую будущую модель, в коде пока реализовано только это подмножество):

1. **Канал UI ↔ Host** (`SolidPilot.ApplicationHost.ipc.v1`): `IpcEnvelope` (`ProtocolVersion = 1`), `IpcMessageCodec` и `IpcFraming` (4 байта uint32 LE + UTF-8 JSON, максимум 1 MiB). Чат, управление ключом провайдера, `Ping`, `HostShutdown` и 4 согласованных в P-4.1 типа Pairing (`PairingCandidatesRequest`, `PairingCandidatesResponse`, `PairingDecisionRequest`, `PairingStatus`) + существующий `CancelRequest` для отмены Pairing.
2. **Канал Host ↔ Bridge (T1, `SolidPilot.ApplicationHost.bridge.v1`) и Bridge ↔ AddIn (T2, `SolidPilot.Pil.SwAddIn.v1`):** серверы — Host (`PilBridgeServer`, ACL `CurrentUserOnly`, строго серийно `maxNumberOfServerInstances = 1` — `F-MAJ-02`) и AddIn (`AddInPipeServer`, DACL только текущего SID на `net48`); клиентом в обоих плечах является **Bridge**. Bridge сначала подключается к **T2** (ограниченный retry до 10 с), затем к **T1** (до 10 с) и шлёт в T2 локальное открытое приветствие `PilHello` с `BridgeInstanceId`, которое потребляется AddIn локально (`SOURCE VERIFIED`: `BridgeRelay.cs:98–142`, `AddInPipeServer.cs:172–192`).
   - В фазе `PreAuth` (`ProtocolVersion = 1` PIL) проходят только строго ограниченные кадры handshake (`PilHello`/`PilAuthResponse` от клиента; `PilChallenge`/`PilAuthResult`/`PilError` от сервера на соответствующих направлениях).
   - После проверки `ServerProof` → `ClientProof` и вывода ключей HKDF все рабочие сообщения между Host и AddIn передаются как `PilProtectedFrame` (HMAC-SHA256 с доменом, `Direction`, строгий монотонный `Sequence`, `MessageId`, `RequestId`, `OperationId`, `Payload`). Bridge пересылает исходные байты `PilProtectedFrame` без пересериализации Payload, фильтруя только внешние `Direction` и `MessageType` по закрытым белым спискам.
3. **Локальный Pairing/provisioning канал (вне T1/T2 и Bridge):** фиксированный pipe `SolidPilot.Pil.PairingCandidates.v1` (сервер в Host — `PairingCandidateRegistry`, клиент в AddIn — `AddInCandidateClient` при доказанном `NotFound` секрета; проверка OS PID через `GetNamedPipeClientProcessId` и образа `SLDWORKS.exe` до записи первого байта клиенту). На этом удерживаемом открытом сокете выполняются `CandidateHello` и heartbeat каждые 2 с, пока пользователь вручную не подтвердит выбранный кандидат через UI с одноразовым `PromptToken`. Затем на том же сокете без переподключения выполняется протокол `PilProvisioningCodec` (`PairingGrant` одноразово, доставка 32-байтного секрета, сохранение и read-back обеих CM копий, `Active` в `PilAdapters`, `Complete("Paired")`).
4. **Аутентификация (`Ready`) — отдельно от Pairing:** после `Complete` секрет установлен в память AddIn (`SetProvisionedSecret`), но сессия остаётся не-`Ready`; вход в `Authenticated`/`Ready` происходит только последующим D.1.6 обменом через живой Bridge. В согласованной двухфазной модели (`Q-3`) Pairing и достижение `Ready` разнесены по этапам P-8 и P-9 с новым запуском Host и Bridge в P-9.

Подробности и ссылки на классы — `ARCHITECTURE.md` разделы 7–11.

## 7. Текущий статус интеграции (краткое резюме)

Полная матрица статусов и источников — в `INTEGRATION_STATUS.md`. Кратко:
- **Registration:** выполнена на машине (`REPORTED` — `Report_P-6.2` → `04b34b0`, `RegAsm` 64-bit `/codebase` код `0` с предупреждением `RA0000`; ключ `AddIns` с `Default = 0`). Живьём в P-7.1 реестр не читался.
- **AddIn Activation / Initial Identity:** подтверждены (`REPORTED` — `Report_P-6.4` → `d50c51f`: `AdapterIdentity` создана из `NotFound` в 36-байтный GUID в CM; серверный pipe T2 создавался и исчезал; секрет `NotFound`).
- **Candidate Connection:** живой AddIn в кандидатном режиме фактически подключался к кандидат-порту Host — в логе `host-diagnostics.log` зафиксировано штатное `candidate_connected` в ходе прогона P-6.5.1 (`REPORTED` — `Report_P-6.5.1` → `075b572`). Протокол Pairing на живом контуре не завершён.
- **Pairing, Authentication (D.1.6 с боевым секретом), Ready, CAD Read Operations, CAD Mutating Operations вживую:** **не подтверждены (`NOT VERIFIED`)**; Pairing вживую не завершён. Офлайн-механика покрыта изолированными тестами, прохождение которых в прошлых этапах — `REPORTED` по их отчётам (в P-7.1 тесты не запускались).
- **Bridge и Host launch / degradation:** проверены вживую в P-6.5.1 (`REPORTED` — `Report_P-6.5.1`): пакетный Host PID из пакета, Bridge PID с родителем Host по пути пакета, выход Bridge кодом `0` на `PreAuth`, отсутствие автоперезапуска ~36 минут, работоспособность Host и UI `Ping` после выхода Bridge, штатная остановка без остаточных процессов Host/Bridge. Точная диагностическая причина отказа handshake в штатном логе не фиксируется (`NOT VERIFIED`).

## 8. Ключевые архитектурные ограничения

- **Четырёхпроектное решение** неизменно; Bridge и AddIn остаются вне `.sln`; не добавлять новые NuGet/`PackageReference` и не переводить `UI` на другой TFM без прямого решения пользователя (`CLAUDE.md` §§3, 11–12; Q-1).
- **GitHub-изоляция:** Claude Code работает только с локальной копией; запрещены любые операции с GitHub/remote Git; коммиты и публикацию выполняет только пользователь (либо ассистент только при явном разрешении на коммит — по умолчанию коммит делает пользователь) (`CLAUDE.md` §2).
- **Владение жизненным циклом процессов (`L-Bridge-A`):** UI владеет только Host (Job Object), Host владеет только процессом Bridge. **Bridge не имеет автоматического перезапуска** (`RestartCount = 0`, `P-2`, подтверждено в `Q-3`) — не вводить супервизию перезапуска.
- **Fail-Closed и никакого auto-Ready / auto-retry операций:** при неизвестном секрете, сбое CM/БД, отсутствии строки `PilAdapters` со статусом `Active` или отсутствии согласия доступ не выдаётся. `Ready` достигается только D.1.6. Прерванные и неопределённые операции никогда не повторяются автоматически.
- **Разделение секретов и контура `PairingGrant`:** `PairingGrant` действует только внутри локального канала Pairing/provisioning и никогда не погашается на T1/T2 (непустое поле в `PilAuthResponse` отвергается `PairingGrantInvalid`); секрет не передаётся через Bridge и не выводится в логи/UI. Ключ KIMI `SolidPilot.Kimi.ApiKey` отдельный и неприкосновенный.
- **Разделение доверия от процесса:** `PilAdapters` и проверка разрешений (`PilPermissionPolicy` / `PilCommandClassifier`) находятся на Host; AddIn не доверяет Bridge и выполняет команды только при активном `HostSessionId` и состоянии `Ready`.
- **Перед любыми изменяющими CAD-операциями (этап P-11)** обязательны персистентный реестр операций и реконсиляция (`AC-01`/`OQ-V1-02` — сейчас **не реализованы**) и отдельный подготовительный этап `P-10.5` (Q-8).
- **Изолированный доступ к среде по умолчанию:** production SQLite БД (включая метаданные), реестр и CM ассистентом не открываются без прямого разрешения конкретного задания. По решению Q-4 этапы P-8, P-9 и P-10 используют **одну общую изолированную SQLite БД** через `SOLIDPILOT_DB_PATH` (задаётся на этапах), но CM при этом реальное (боевые CM-записи `AdapterSecret` разрешены только в рамках явно согласованного живого задания, без автоматической очистки CM и без удаления изолированной БД автоматически).

Полный список принятых ограничений V1 и долга — в `TECHNICAL_DEBT.md`.

## 9. Текущие приоритеты разработки

1. **Завершить Baseline Closeout (P-7.1)** — закрепить настоящие 6 документов как единый актуальный источник контекста (без изменения кода, `CLAUDE.md`, `PROGRESS.md` и существующих отчётов; старые документы не перемещать).
2. **Перейти к подготовке и выполнению P-8 (Controlled Pairing)** — только по отдельному явному заданию пользователя после его ревью и коммита документов P-7.1 и выбора конкретного пути изолированной тестовой БД `SOLIDPILOT_DB_PATH` на серию P-8 → P-9 → P-10.
3. **Поэтапно улучшать наблюдаемость (Q-2)** без изменения криптографического протокола, D.1.6, T1/T2 и нормативных контрактов в документационных этапах: (1) диагностическое логирование переходов `Authenticated` и `Ready`; (2) фиксация причин завершения Bridge и потери соединения; (3) минимальный пользовательский способ инициировать read-only диагностический запрос и увидеть его результат. Реализация этих улучшений в коде — в отдельном явно согласованном техническом задании до соответствующей приёмки P-9/P-10, не в P-7.1.
4. **Не развивать `WS-A` (AI Core) в этапах P-8…P-12 без отдельной необходимости** и не расширять тестовую инфраструктуру в P-7.1 (`Q-7`). `Pil.G1` и `Pil.G6` признаны существующим интеграционным регрессионным контуром, но **не** полным тестовым покрытием SolidPilot (оценка покрытия AI Chat v0.1 — отдельный вопрос техдолга).
5. **Сохранить правило последовательных живых действий:** каждый этап P-8…P-12 — отдельное задание пользователя с собственной предпроверкой и явными разрешениями; наличие этапа в дорожной карте не означает его автоматическое разрешение к исполнению.

## 10. Дорожная карта P-7.1 — P-12

Фиксированная последовательность по решениям `Q-3` и `Q-8` (согласована пользователем как план; исполнение каждого этапа — только по отдельному явному заданию):

| Stage | Name | Goal |
|---|---|---|
| P-7.1 | Baseline Closeout | Создание и согласование актуального Project Baseline |
| P-8 | Controlled Pairing | Реальное Pairing Host и AddIn |
| P-9 | Authentication & Ready | Проверка D.1.6 и перехода в Ready |
| P-10 | Read-Only CAD Integration | Первые реальные операции чтения CAD-данных |
| P-10.5 | Mutating Operations Safety Foundation | Подготовка безопасности и учёта изменяющих операций |
| P-11 | Controlled CAD Operations | Первые контролируемые изменяющие операции |
| P-12 | V1 Final Acceptance | Итоговая приёмка SolidPilot V1 |

Зависимости и краткие критерии завершения по этапам (статус этапов в текущей дорожной карте — запланированы, а не разрешены к самостоятельному старту):

| Stage | Зависимости (от каких этапов и условий) | Ключевые критерии завершения |
|---|---|---|
| P-7.1 | P-7.0 и решения `Q-1` — `Q-8` пользователя | Созданы ровно 6 согласованных Baseline-документов без противоречий; `CLAUDE.md`, `PROGRESS.md`, исходники и старые отчёты неизменны; подготовлен локальный отчёт P-7.1; commit не выполнялся ассистентом. |
| P-8 | P-7.1; отдельное явное задание с разрешением реального Pairing и реальных CM-записей секретов Host/AddIn; выбран один путь `SOLIDPILOT_DB_PATH` (изолированная БД, не копия production) для серии P-8→P-10; свежая ручная активация AddIn пользователем (в пределах 10-мин окна candidate mode и 60-с `PromptToken`); `SOLIDPILOT_HOST_EXE` на пакетный Host | В UI получен штатный финальный `PairingStatus` `Succeeded` и зафиксировано штатное событие `pairing_completed` в `host-diagnostics.log` (пишется только после проверенного read-back обеих CM копий и записи `PilAdapters.Status = Active` в изолированную БД). Секреты/гранты не появились в логах или UI. Раннее завершение Bridge на `PreAuth` в этом этапе — ожидаемое явление, а не провал P-8 (`Q-3`). Никакого `Ready` в P-8 не требуется. |
| P-9 | Успешный P-8; новый процесс Host и новый процесс Bridge при том же пути `SOLIDPILOT_DB_PATH`, что в P-8 (строка `PilAdapters` ищется в этой БД); активный в SOLIDWORKS AddIn (пользователь включает `Active` вручную при необходимости); согласованный пользователем способ наблюдения `Authenticated`/`Ready` (Q-2) — если решено добавлять лог переходов, отдельное техническое задание на него с пересборкой до старта P-9 | Свежий Bridge устанавливает T2 и T1 и остаётся живым в течение контрольного окна (не выходит на PreAuth); выполнены взаимная проверка `ServerProof`/`ClientProof`, HKDF ключей и protected `AdapterRegistration`, подтверждён переход Host и AddIn в `Ready` выбранным в задании способом (признанным достаточным пользователем); при штатной остановке не остаётся процессов Bridge. При недоказуемости `Ready` отмечается `NOT VERIFIED`, а не `PASS`. |
| P-10 | Успешный P-9 (`Ready`); тот же путь изолированной БД `SOLIDPILOT_DB_PATH`; отдельное явное задание на живое чтение CAD; **согласованный и доступный пользователю способ инициировать `Diagnostic.GetCadStatus` (или `Ping`) и увидеть результат** (Q-2 — если это требует точечного кода UI IPC/UI, то только в отдельно разрешённой задаче до P-10, не самовольно) | По явной инициации получен защищённый ответ `PilGetCadStatusResponse` с `Status = Completed` и совпадающими `RequestId`/`OperationId` (сверка `SwRevision`, `SwProcessId` с PID живого `SLDWORKS.exe`, полями активного документа при включении); доказано, что чтение COM выполнено на STA и **не изменило состояние/флаг изменений документа**; никаких мутирующих команд не вызывалось. |
| P-10.5 | Успешный P-10 (или отдельное решение пользователя на разработку безопасности мутаций после подтверждённого read-only контура); отдельное явное задание на проектирование/реализацию и отдельное согласование scope изменяющих операций | **Документально и тестово (на изолированных тестах)** подтверждена готовность механизмов безопасности и учёта изменяющих операций (`Q-8`): спроектирован и реализован персистентный реестр операций (`PilOperations`, миграция схемы проверена на временных БД) с реконсиляцией исхода после потери связи/перезапуска и запретом автоповтора (`AC-01`/`OQ-V1-02`); согласован малый whitelist разрешённых команд и правила разрешений (`PilPermissionPolicy`) и подтверждения пользователем; зафиксировано согласование пользователя на расширение scope мутаций и (при необходимости) обновление `CLAUDE.md` по его явному решению. В этом этапе реальные мутации на пользовательских моделях не выполняются без отдельного допуска. |
| P-11 | Успешный P-10 и завершённый с принятой готовностью P-10.5; отдельное явное задание на проверку конкретного ограниченного списка мутирующих операций; только специально выделенный тестовый CAD-документ; синхронная сборка и обновление пакета/AddIn при изменении кода | Одобренная пользователем мутирующая операция над тестовым документом выполняется строго один раз, реестр операций и защищённый ответ соответствуют фактическому результату в модели; повтор или потеря связи не вызывают авто-повтора и дают честный статус (`Interrupted` / `ModelStateUnknown` при неопределённости). Пользовательские рабочие документы вне тестового контура не затронуты. |
| P-12 | Завершение всех этапов, входящих в выбранный пользователем состав V1 (P-8, P-9, P-10, а также P-10.5/P-11, если мутирующие операции включены в V1 — состав фиксируется пользователем); зафиксированный код/коммит пользователя; синхронный пакет и AddIn; отдельное разрешение на все требуемые проверки среды | Независимый приёмочный аудит (исполнитель — не автор правок в этом прогоне) с матрицей `PASS`/`FAIL`/`NOT VERIFIED`, подтверждением регрессионного контура (`Pil.G1`/`Pil.G6` — как интеграционный контур, с учётом отдельной оговорки о полноте покрытия, `Q-7`), проверки AI Chat без SOLIDWORKS, отсутствия секретов в файлах/логах и принятым пользователем итоговым списком ограничений (включая явное решение по `RA0000` — `Q-6`). Итоговый вердикт фиксируется пользователем. |

**Главное правило переходов:** завершение предыдущего этапа не включает следующий автоматически. Переход на каждый следующий этап выполняется только после отдельного явного задания и разрешения пользователя на конкретные действия этого этапа.

## 11. Условия перехода между этапами

Сводные правила допуска при переходе (детали критериев в таблице §10 выше):
- **P-7.1 → P-8:** пользователь просмотрел Baseline и подтвердил его (коммит/принятие — пользователь). Определён один конкретный путь изолированной БД `SOLIDPILOT_DB_PATH` на серию P-8 → P-9 → P-10 (по Q-4 один и тот же на всю серию, не копия production, не удаляется автоматически). Выдано явное задание с разрешением реальных CM-записей секретов и штатного использования этой БД самим Host.
- **P-8 → P-9:** получено реальное подтверждение успешного Pairing (не просто появление строки кандидата). Новый Host в P-9 запускается **с тем же `SOLIDPILOT_DB_PATH`**, иначе проверка `PilAdapters` вернёт Fail-Closed отказ. AddIn активирован вручную и имеет `AdapterSecret` в своей CM-записи. Для P-9 заранее согласован способ доказательства `Authenticated`/`Ready` (Q-2 — не опираться только на «Bridge жив»).
- **P-9 → P-10:** `Ready` действительно подтверждён выбранным способом, а не предполагается. Есть работающий и разрешённый пользователем способ инициировать `Diagnostic.GetCadStatus` и увидеть результат (`GetCadStatusAsync` в `PilBridgeSession.cs:728` уже существует в коде — `SOURCE VERIFIED`, но в production UI/Host нигде не вызывается, поэтому наличие инициатора надо обеспечить до живого теста P-10). В UI/журнале SOLIDWORKS нет модальных окон, которые могли бы заблокировать STA выполнение.
- **P-10 → P-10.5 → P-11:** P-11 начинается **только** после этапа P-10.5 (`Q-8`) с документально и тестово подтверждённой готовностью персистентного учёта операций, реконсиляции и правил безопасности (`AC-01`) и после отдельного согласования пользователем конкретного набора мутирующих операций. Сейчас эти механизмы в коде отсутствуют (`PilBridgeSession` хранит операции только в памяти сессии, `SchemaMigrator` имеет схему v2 без таблицы операций — `SOURCE VERIFIED`).
- **→ P-12:** ни одна живая интеграционная функция, входящая в scope V1, не считается готовой, если её критерии имели `NOT VERIFIED` без явного принятия этого ограничения пользователем в `DECISIONS.md` и `INTEGRATION_STATUS.md`. В P-12 вынесено окончательное решение по `RA0000` (`Q-6`).

## 12. Ссылки на исторические отчёты и основные архитектурные документы

### 12.1. Основные управляющие и архитектурные документы (не переписываются этим Baseline)

- `CLAUDE.md` — обязательные локальные инструкции Claude Code (GitHub-изоляция §2, стек §3, scope §5, безопасность §10, структура §11, тестирование §13, управляющие документы §15). Действует всегда; часть ограничений scope AI Chat v0.1 по CAD дополнялась отдельными явными этапными разрешениями пользователя (см. `DECISIONS.md` `C-01`).
- `SolidPilot — Project Context.md` (v1.1, `847f241`), `SolidPilot AI Integration Specification.md` (v0.1, `3802140`), `SolidPilot Technical Architecture Specification v1.md` (v1.0, `847f241`) — базовые согласованные концептуальные документы верхнего уровня.
- `SolidPilot — Project Integration Layer Architecture Specification.md` (коммит `a2e7b0f9fb2524a0664c4cbaac5c87f0265d542d`) — концептуальная спецификация PIL с обязательной маркировкой категорий знаний `[A]` (согласовано), `[B]` (предложение, не утверждено), `[C]` (допущения). Нормативна для `[A]`-решений, но не подменяет код.
- `Этап 0. Подготовка Integration Foundation_V1.md` (управляющий план V1 Integration Foundation, последний коммит изменения `d9d4ab90dda06e300e519b25a90cb017629c85ba` — P-3.1): нормативен по `D.1.6`, `F-MAJ-*`, `F-MIN-*`, `AC-01` и согласованным решениям, где не заменён более поздними принятыми решениями P-2/P-4.1 (расхождение порядка T1→T2 в D.2 разрешено в пользу P-2 — см. `DECISIONS.md`).
- `Deployment Package.md` (коммит `3b87e3380ed64fa0806d81fd59202b856a29f830`) — действующая операционная инструкция пакета и обязательного `SOLIDPILOT_HOST_EXE`.
- `PROGRESS.md` — **не изменён в P-7.1** по `Q-5`; его последний коммит — `1ce2813` (этап P-4). Считать историческим срезом до P-4 (не источником текущего статуса).
- `SolidPilot Technical Architecture Specification v0.md`, `F_1.txt` — исторические документы (прямо названы так в `CLAUDE.md` §15).
- Предложения, **не** утверждённые автоматически: `SolidPilot — PIL Architectural Clarification Report.md` (`PROPOSED` в шапке), `Questions P-4.1` (вопросник с вариантами), `Foundation V1.md` (текст старого задания с частично заменёнными решениями), файлы в `_reports/` (предложения по анализу референса).

### 12.2. Исторические отчёты по цепочке этапов (проверенные SHA в локальной ветке `main`)

Формат по правилу прослеживаемости: `Report → Commit SHA → Decision / Evidence`.

- `Report_G-1` — `Report_G-6.3` серия (этапы G-1…G-6): ключевые коммиты `b1a52f9900d0ccde8b834ee573150d95ff7e48f7` (G-1), `8ec98b14a64773e1929726ee51622377d9642979` (G-2), `6402364590cdc3376f228599ed12c23a02b080d0` (G-3), `542e0f50c01756d9672c094817e95a58c10be4ed` и `b8c388295a133c1b8f8c953b28d9572e433b00ac` (G-4 и F-MAJ-01…03), `2484ecabf7237ba98478caadd30f321328e5d4d9` (G-5 Bridge), `83808520eb61b622d16f7c9150af123bedf5dcab` (G-6 отчёт), `15414785cc03cbc95951ae7c8b08218bce788e61` (G-6.3 решения OQ-V1-04/OQ-V1-07) → дизайн и офлайн-проверки фундамента (`REPORTED` по прогонам тестов в их отчётах).
- P-1 Pairing baseline — отдельного файла отчёта нет; зафиксирован в `Report_P-3 — Pairing and Bridge Lifecycle Documentation Closeout.md` → `86c42d3363d1929b8b03f57aae38b04c392b3149` и `Этап 0. Подготовка Integration Foundation_V1.md` (P-3 дополнение) → согласованный baseline P-1.
- `Report_P-2 — Bridge Lifecycle and Launch Design.md` → `cb38f2e9b7ddfe419c505229802eade02817c611` → проектный дизайн Bridge lifecycle (реализован позже в P-4).
- `Report_P-3.1 — PairingGrant Documentation Consistency Correction.md` → норма в `Этап 0. Подготовка Integration Foundation_V1.md` в коммите `d9d4ab90dda06e300e519b25a90cb017629c85ba`, сам файл отчёта впервые в Git в `1ce2813d7fd8f0431fffa2fecfdb704ce61a9365` → правило исключения `PairingGrant` из T1/T2 и нормы.
- `Report_P-4 — Pairing and Bridge Lifecycle Implementation.md` → `1ce2813d7fd8f0431fffa2fecfdb704ce61a9365` → офлайн-реализация P-1/P-2 в коде (с последующими уточнениями P-4.1).
- `Questions P-4.1` (файл вопросов, коммит `66d545d55399adc91442ecf0956ee500d1dd44db`) — предшествующий preflight-вопросник; согласование Variant A — в постановке P-4.1.
- `Report_P-4.1 — Pairing UI Activation.md` → `09946d519957f695f28ca39b99aa86dc08a5ec20` → Variant A: candidate pipe, `PromptToken`, `UIConfirmedPairingConsent`, UI IPC Pairing типы, candidate mode AddIn.
- `Report_P-4.1.1 — AddIn Identity Persistence and Candidate Mode Reliability Correction.md` → `e6cce46d17dd61e83c018ede9b4210159ec1ca90` → персистентная CM-запись `AdapterIdentity`, 4 статуса секрета, остановка heartbeat до provisioning.
- `Report_P-4.2 — Bridge Deployment Packaging.md` → `2d467f7c8f5c5678bfa7e1875e5fb04f9249071c` и `Report_P-4.2.1 — Deployment Documentation and Package Path Safety.md` → `3b87e3380ed64fa0806d81fd59202b856a29f830` → скрипт пакетирования, reparse-защита и инструкция `Deployment Package.md`.
- `Report_P-5 — Independent Acceptance.md` → `aafad22d05fa652278ff8425ebe623f85616821e` → независимая офлайн-приёмка `ACCEPTED WITH LIMITATIONS` (2 `NOT VERIFIED` живых сценария, 9 принятых ограничений V1).
- `Report_P-6.0 — Read-Only SOLIDWORKS AddIn Registration Inspection.md` → `64e54f7455655920f2747b86b8f1a60ebc30b1d9` и `Report_P-6.1 — Read-Only SOLIDWORKS AddIn Registry Verification.md` → `1675249f5605fcf969438f09dfeb0b90c8452c04` → причина отсутствия в списке AddIns и статус реестра на тот момент (исторически).
- `Report_P-6.2 — Controlled SOLIDWORKS AddIn Registration.md` → `04b34b086ca25d591a6524944b7d826dd6188eb2` → фактическая установка и регистрация AddIn на машине (`RegAsm` с `RA0000`).
- P-6.3 — ручной пользовательский шаг (перезапуск SW, видимость строки, снятые галочки) — **файла отчёта и коммита нет**; сведения взяты из премиссы задания/отчёта P-6.4 (`REPORTED`).
- `Report_P-6.4 — Controlled SOLIDWORKS AddIn Activation.md` → `d50c51fcbb3dc41604fd30902e2b1836506dedfb` → первая живая ручная активация AddIn, создание `AdapterIdentity`, отсутствие секрета, жизненный цикл pipe T2.
- `Report_P-6.5.0 — Read-Only ApplicationHost–Bridge–AddIn Integration Readiness Inspection.md` → `2c6ce18c3a6a2d6db704c43c06736e0d1afb383b` → статическая готовность `READY WITH CONDITIONS` и findings `F-01`…`F-06`.
- `Report_P-6.5.1 — Controlled ApplicationHost–Bridge Launch and Lifecycle Verification.md` → `075b57208b93512d24f684f2856c758851c76369` → живой запуск пакетного UI/Host/Bridge, изолированная БД, выход Bridge на `PreAuth`, непрерывность Host/UI, штатная остановка (`PASS WITH LIMITATIONS`).
- `Report_P-7.0 — Read-Only Project Decomposition and Development Baseline.md` → `5e8eacec6bddce14690affa7144c4a5b414aae72` → инвентаризация, предложения по Workstreams и документации и предложения по решениям `Q-1` — `Q-8`, на которых пользователь основал обязательные решения текущего P-7.1.
EOF
