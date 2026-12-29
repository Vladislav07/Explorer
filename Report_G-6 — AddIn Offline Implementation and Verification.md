# Report G-6 — AddIn Offline Implementation and Verification

**Дата выполнения:** 29.12.2026 (часть **G-6.2 — Integration Verification & Documentation Closeout** — итоговый сводный отчёт по этапу G-6).
**Статус на момент завершения работы Claude Code:** **реализация и офлайн-верификация G-6 выполнены, все обязательные тесты выполнены фактически и зелёные (20/20 на `net48` в двух прогонах G-6.1 и повторно в G-6.2, регрессия G-1…G-5 — 3011/3011); коммит, приёмка и публикация — за пользователем.** Ассистент останавливается, не выполняет `commit`/`push`/`merge` и не обращается к GitHub.

---

## 1. Цель и границы G-6

**Цель этапа G-6:** создать **реальный исходный код SOLIDWORKS AddIn под .NET Framework 4.8** (`SolidPilot.Pil.SolidWorksAddIn`) вне `SolidPilot.sln` и проверить его внутреннюю логику и взаимодействие с реальным внешним Bridge G-5 в изолированном офлайн-контуре — без SOLIDWORKS, COM-регистрации/`RegAsm`/записи реестра, реального Pairing, Windows Credential Manager и рабочей SQLite.

Этап выполнялся строго в три последовательные части с контрольными точками пользователя:
- **G-6.0 — Document Baseline:** документальная синхронизация результатов G-5, уточнение двухуровневых критериев `F-MIN-01`/`F-MIN-02`, границы `PilLinkEvent`, границ доказательности и критериев G-6 в `_V1.md` (`Report_G-6.0 — Document Baseline.md`). Завершена, принята и закоммичена пользователем в коммит `1e8e1d3 G-6.0`.
- **G-6.1 — AddIn Implementation:** реализация внешнего проекта AddIn `net48` (7 компонентов F.3 + `.csproj`) и внешнего `net48` тестового runner с WinForms STA петлёй и `FakeCadStatusSource`, изолированные и сквозные с внешним Bridge G-5 проверки, отчёт `Report_G-6.1 — AddIn Implementation.md`. Остановлена перед G-6.2 до отдельного подтверждения пользователя.
- **G-6.2 — Integration Verification & Documentation Closeout (настоящая часть):** свежий контрольный прогон тестов `net48`, сверка исходных критериев G-6, уточнений G-6.0, реализации G-6.1 и файлового состояния, синхронизация `PROGRESS.md` и точечно `_V1.md`, подготовка этого итогового отчёта — с последующей остановкой.

**Соблюдённые границы:** 4 проекта `SolidPilot.sln`, их `.csproj` и граф ссылок неизменны; новых NuGet/`PackageReference` нет; `CLAUDE.md`, криптографические параметры D.1.6, формат `PilProtectedFrame`, статусы `AC` и решения `OQ-V1-01…OQ-V1-07` не менялись; G-7 не начинался.

---

## 2. Исходное состояние

- **Базовая точка в основном промте G-6:** `2484ecabf7237ba98478caadd30f321328e5d4d9` (коммит пользователя `G-5`).
- **Фактический `HEAD` перед стартом части G-6.0:** `2484ecabf7237ba98478caadd30f321328e5d4d9` — дерево было чистым.
- **Фактический локальный `HEAD` перед стартом G-6.1 и на всём протяжении G-6.1 и G-6.2 (до коммита пользователя):** **`1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8`** (`1e8e1d3 G-6.0`, автор — пользователь `Vladislav07`). Это прямой потомок `2484ecab G-5` (коммит пользователя содержит ровно `_V1.md` и `Report_G-6.0 — Document Baseline.md`). Ветка — `main` на всех этапах, переключений веток и операций записи в Git со стороны ассистента не было.
- **Состояние рабочего дерева на старте G-6.1:** полностью чистое (`git status` — 0 строк). Перед реализацией G-6.1 был выполнен обязательный preflight CLSID:
  - пользователь передал утверждённый конкретный CLSID `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` с условием предварительной проверки реестра;
  - read-only проверка (`Get-ChildItem`/`Test-Path`, без записи) подтвердила его отсутствие во всех 10 подключах `HKLM\SOFTWARE\SolidWorks\AddIns` и в ветках `Classes\CLSID` (HKLM, WOW6432Node, HKCU) — конфликтов не было;
  - локальные targeting pack `v4.8` и Interop DLL `sldworks`/`swpublished` (`27.5.1.4`) в `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist` присутствовали; сигнатуры `ISwAddin` и `ISldWorks`/`IModelDoc2` были сверены чтением метаданных DLL (`Assembly.Load(byte[])`) без COM и без `SLDWORKS.exe`.
- **Состояние рабочего дерева на момент завершения работы Claude Code в G-6.2:** ветка `main`, `HEAD` остаётся `1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8` (не изменён), **staged = 0**, **отслеживаемые кодовые/проектные файлы не менялись** (`git diff` по коду/тестам/`.csproj`/`.sln` = 0). Незакоммичены: 14 новых исходных файлов G-6.1, `Report_G-6.1 — AddIn Implementation.md` (из G-6.1) и изменения G-6.2 (`_V1.md`, `PROGRESS.md`, этот новый отчёт). Это запланированное условие — коммит делает только пользователь.

---

## 3. Результаты G-6.0

- **Документальная база:** выполнена и закоммичена пользователем в `1e8e1d3` (SHA-256 `_V1.md` после G-6.0 и до G-6.2 — `c5df35110866b885815886be9c16fdb4822ab8c9bbbc22bc76bbd40418f76c66`). Отчёт `Report_G-6.0 — Document Baseline.md` (11 разделов).
- **Что зафиксировано в G-6.0 и на что опиралась G-6.1/G-6.2:**
  - факт G-5: внешний Bridge отдельным процессом (`SolidPilot.Pil.Bridge.exe`, только `Contracts`), содержит тестовый симулятор AddIn и **не содержит production AddIn**, контур проверялся с симулятором;
  - двухуровневая модель `F-MIN-01`/`F-MIN-02` (уровень 1 симулятор — подтверждён в G-5; уровень 2 production AddIn — обязателен к проверке в G-6);
  - граница двух видов `PilLinkEvent` (защищённый session-level внутри `PilProtectedFrame` против открытого best-effort транспортного уведомления самого Bridge перед закрытием pipe — без рабочих данных/команд/разрешений/результатов) — внесена в B.2/C.3; реализация Bridge G-5 не менялась;
  - обязательная сквозная проверка production AddIn с внешним Bridge G-5 (`FakeCadStatusSource` заменяет только источник CAD-данных, `G5AddInSimulator` в сквозных тестах не используется) и новые пункты 7–10 критериев G-6;
  - границы доказательности G-5/G-6/G-7 и сохранение трёх условий G-7 (D.1.6, H.4 и раздел G-7 в G-6.0 оставались побайтово неизменными — проверено сравнением с `HEAD`).

---

## 4. Реализованные компоненты AddIn

Все 7 компонентов внешнего `net48` проекта `SolidPilot.Pil.SolidWorksAddIn` реализованы (имена и пути — по F.3 и разделу 6.3 задания):

| Компонент (путь относительно `integrations/solidworks/addin/`) | Реализованная роль и проверенные свойства |
|---|---|
| `SwAddinEntry.cs` | `[ComVisible(true)]`, `[Guid("C44D1D03-1DD1-4D2B-9C12-495F3E768E68")]` (CLSID выдан и утверждён пользователем, не сгенерирован), `[ProgId("SolidPilot.SolidWorks.AddIn")]`, `[ClassInterface(ClassInterfaceType.None)]`, реализует embedded `ISwAddin` (`bool ConnectToSW(object, int)` и `bool DisconnectFromSW()` по метаданным `27.5.1.4`). Явный `[assembly: ComVisible(false)]` на сборке. Методы делегируют через `AssemblyResolve` + `[MethodImpl(NoInlining)]` (`ConnectCore`/`DisconnectCore`) в `AddInRuntimeController` — без бизнес-логики. **Нет ни одного `[ComRegisterFunction]`/`[ComUnregisterFunction]`** — код записи реестра отсутствует физически |
| `AddInRuntimeController.cs` | Жизненный цикл (`Uninitialized → Idle` в `StartOnCurrentStaThread(source)` с проверкой вызова на STA, иначе исключение), владение `AddInSessionState`, `AddInStaDispatcher` (создаётся на STA вызывающего), `AddInPipeServer` и `ICadStatusSource`. Фоновые воркеры команд делают один вызов `GetStatusSnapshot` через STA-диспетчер и решают по итогу и проверке живости поколения сессии: либо отправить защищённый `Completed`/`Cancelled`/`Failed`, либо **подавить любые post-actions** (`NotePostLossActionSuppressed`) при потере сессии — без повтора Source и без записи в старую сессию. `Stop()` идемпотентен, ставит `Stopping` и останавливает pipe за ~0–4 мс. Никаких обращений к CM/SQLite/реестру |
| `AddInStaDispatcher.cs` | Привязан к потоку-инициатору STA (бросает `InvalidOperationException` при создании не на STA), запоминает `ManagedThreadId`, создаёт скрытый `System.Windows.Forms.Control` с принудительным `Handle` на этом STA. `InvokeAsync` использует неблокирующий `BeginInvoke` + `TaskCompletionSource` (`RunContinuationsAsynchronously`) и проверку токена до исполнения; `Dispose` неблокирующий |
| `AddInPipeServer.cs` | T2 Named Pipe **сервер** (`maxNumberOfServerInstances = 1`, `IpcFraming` 4-byte LE до 1 MiB, `IpcFraming` из `Contracts`), серийный приём с пересозданием pipe-сервера для следующего подключения. На `net48` (где в BCL нет `PipeOptions.CurrentUserOnly`) применяется эквивалентный ACL `PipeSecurity` — только SID текущего Windows-пользователя с `Allow FullControl`, защищённый DACL без наследования. На фазе `PreAuth` — открытые `Pil IpcEnvelope` (`PilHello`/`PilChallenge`/`PilAuthResponse`/`PilAuthResult`); после handshake рабочие кадры только `PilProtectedFrame` с проверкой `VerifyInboundProtected` (MAC/Direction/sequence до dispatch). Открытый пост-handshake кадр принимается на транспорте только как сигнал потери связи `PilLinkEvent` от Bridge → `Suspended` (остальные открытые — отказ/закрытие). `Stop` сбрасывает блокировки `net48` закрытием серверного и клиентского потоков |
| `AddInSessionState.cs` | Автомат E.2 (`Uninitialized`/`Idle`/`Ready`/`Suspended`/`Stopping`), флаги `IsAuthenticated`/`HasSessionKeys`/`EverEnteredAuthenticated`, `HostSessionId`, `_generation`, single-flight активной операции и подсчёт реальных событий в production-коде. Реализует F-MIN-01 с общими `PilCryptoPrimitives` (canonical Base64URL + `FixedTimeEquals` + внутренний замок `_serverProofOk` на вычисление `ClientProof` и HKDF только после верного `ServerProof`) и E.2/F-MIN-02 (`EnterSuspended` идемпотентно очищает ключи, `IsAuthenticated` и `HostSessionId`, увеличивает поколение и вызывает отмену CTS активной операции) |
| `ICadStatusSource.cs` | Интерфейс шва `GetStatusSnapshot(CancellationToken, bool includeActiveDocument)` и отдельная сверка `VerifyStateForNewSession(out string failureReason)` + read-only модель `CadStatusSnapshot` |
| `SwCadStatusSource.cs` | Реальный адаптер `ISldWorks` через embedded Interop `27.5.1.4` без `swconst` (локальные константы типов документов `0/1/2/3`), вызывает только read-only `RevisionNumber()`, `GetProcessID()`, `StartupProcessCompleted`, `CommandInProgress` и `IActiveDoc2` (`GetTitle()`, `GetType()`, `GetSaveFlag()`; `null` → `"none"`), без `OpenDoc`/`Save`/`CloseDoc`/`ExitApp`. На G-6 проверен **только компиляцией и рефлексией сигнатур** — против живого COM **не исполнялся** |

Дополнительных архитектурных слоёв/координаторов/менеджеров сверх согласованных компонентов F.3 не создавалось.

---

## 5. Состав внешних проектов

Оба внешних проекта находятся **вне `SolidPilot.sln`**, ни один `.csproj` и `.sln` Solution не менялись (проверено SHA-256 в тесте G1 и внешне).

### 5.1. Проект AddIn — `integrations/solidworks/addin/` (8 файлов: 1 `.csproj` + 7 `.cs`)
- **`SolidPilot.Pil.SolidWorksAddIn.csproj`:** `<OutputType>` не задан как Exe (библиотека DLL по умолчанию), `<TargetFramework>net48</TargetFramework>`, `<LangVersion>7.3</LangVersion>`, `<ImplicitUsings>disable</ImplicitUsings>`, `<Nullable>disable</Nullable>`, `<ComVisible>false</ComVisible>` + явный атрибут в коде, `<AssemblyName>SolidPilot.Pil.SolidWorksAddIn</AssemblyName>`, `<RootNamespace>SolidPilot.Pil.SolidWorksAddIn</RootNamespace>`, настраиваемый `<SolidWorks2019InteropDir>` (дефолт `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist`).
  - Ровно **1 `ProjectReference`**: `..\..\..\src\SolidPilot.Contracts\SolidPilot.Contracts.csproj`.
  - BCL `<Reference>`: `System.Runtime.Serialization`, `System.Windows.Forms`.
  - `<Reference>` `SolidWorks.Interop.sldworks` и `SolidWorks.Interop.swpublished` с `<EmbedInteropTypes>true</EmbedInteropTypes>` и `<Private>false</Private>`. **Нет `swconst` и нет ни одного `PackageReference`.**
  - Фактические ссылки скомпилированной DLL (`GetReferencedAssemblies()` — выведено тестом и проверено): `SolidPilot.Contracts` и BCL (`mscorlib`/`System*`/`System.Windows.Forms` и т. п.), **нет** `Microsoft.Data.Sqlite`, `SolidPilot.ApplicationHost`, `SolidPilot.Core`, а также **нет** внешних сборок `SolidWorks.Interop.*` (типы встроены — `ISwAddin` в списке `SwAddinEntry.GetInterfaces()` принадлежит сборке AddIn).
- **Состав `bin/Release/net48/` AddIn:** `SolidPilot.Pil.SolidWorksAddIn.dll` (+`.pdb`) и `SolidPilot.Contracts.dll` (+`.pdb`) — больше ничего, в частности ни одного `SolidWorks.Interop.sldworks.dll`, `swpublished.dll`, `swconst.dll` и `Microsoft.Data.Sqlite.dll`.

### 5.2. Тестовый runner — `integrations/solidworks/tests/Pil.G6.AddIn.Tests/` (6 файлов: 1 `.csproj` + 5 `.cs`)
- **`Pil.G6.AddIn.Tests.csproj`:** `<OutputType>Exe</OutputType>`, `<TargetFramework>net48</TargetFramework>`, `<LangVersion>7.3</LangVersion>`, `<ComVisible>false</ComVisible>`, `ImplicitUsings`/`Nullable` disable. Ровно **2 `ProjectReference`**: на AddIn и на `Contracts`; BCL `<Reference>` `System.Runtime.Serialization`, `System.Windows.Forms`; **0 `PackageReference`**.
- **Файлы runner:** `Program.cs` (точка входа `[STAThread] Main`, базовые read-only снимки реестра/БД/процессов, `RunOnMainSta`, группа 1), `FakeCadStatusSource.cs`, `HostSideE2EPeer.cs` (тестовый узел стороны Host на чистом `Contracts` + хелперы `PipeSecurity`/`IpcFraming`), `G6IsolatedTests.cs` (группы 2–5), `G6BridgeAndSafetyTests.cs` (группы 6–7).
- **Состав папки сборки runner `bin/Release/net48/`:** `Pil.G6.AddIn.Tests.exe` (+`.exe.config`, `.pdb`), `SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll` (+`.pdb`) — без Interop-копий и без Sqlite. У runner DLL в `GetReferencedAssemblies()` нет `Microsoft.Data.Sqlite` и `SolidPilot.ApplicationHost` (проверено тестом J).

---

## 6. Результаты сборок

Все сборки выполнялись офлайн с флагами `-c Release --ignore-failed-sources --disable-build-servers` **напрямую по файлам `.csproj`** из корня репозитория (команда `dotnet sln` не использовалась, NuGet ничего не скачивал — локальные targeting pack `v4.8`, Interop `27.5.1.4` и кэш `netstandard.library 2.0.3` были проверены заранее). Системный SDK — `11.0.101`. Полные логи сохранены в изолированной папке **`%LOCALAPPDATA%\Temp\sp-g6-1-logs\`**.

| Проект / команда | Финальный результат | Путь к финальному логу |
|---|---|---|
| AddIn: `dotnet build integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj -c Release --ignore-failed-sources --disable-build-servers` | **Exit code = 0**, **0 ошибок**, **0 предупреждений** | `…\sp-g6-1-logs\addin-build-3.log` и `build-final.log` |
| Runner: `dotnet build integrations/solidworks/tests/Pil.G6.AddIn.Tests/Pil.G6.AddIn.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers` (собирает вместе AddIn, Contracts и runner) | **Exit code = 0**, **0 ошибок**, **0 предупреждений** | `…\sp-g6-1-logs\build-final.log` (после последних правок `Program.cs` — отдельная пересборка `build-final.log` перед полными прогонами `20/20`, 0/0) |
| Внешний Bridge G-5 (`dotnet publish` уже выполнен в G-5; код Bridge в G-6.1/G-6.2 **не менялся**) | SHA-256 исходников Bridge побайтово совпадает с закоммиченным в `2484ecab` G-5; сквозные тесты использовали уже опубликованный `…\bridge\bin\Release\net10.0\publish\SolidPilot.Pil.Bridge.exe` | — (переписывание/пересборка не потребовались) |

**Проверка решения и структуры:** `SolidPilot.sln` и все 4 `.csproj` Solution побайтово равны базовым SHA-256 (`d348da01…`, `b0eb7f2f…`, `9f9f294b…`, `b396e593…`, `bd1aa849…`) — проверено тестом G1 в каждом прогоне и отсутствием их в `git diff`. Из существующих проектов Solution `Contracts` пересобирался транзитивно (`ProjectReference`) без предупреждений/ошибок; `Core`, `ApplicationHost`, `UI` кодом не менялись (`git diff` tracked = 0). Существующий `net10` runner в регрессионном прогоне G-6.1 использовался в ранее собранном Release виде (его исходники и зависимости кода не менялись с G-5).

Честная история промежуточных ошибок компиляции (исправлены до финальных сборок с 0/0, тесты после упавших сборок не запускались — подробно и со ссылками на логи в `Report_G-6.1` раздел 5):
- `addin-build-1.log`: пропущен `using System.Threading.Tasks;` в `AddInStaDispatcher.cs` (CS0246) — исправлен.
- `addin-build-2.log`: `PipeOptions` не содержит `CurrentUserOnly` на `net48` (CS0117) — реализован эквивалент `CurrentUserOnly` через `PipeSecurity` текущего SID после проверки сигнатур конструкторов в reference-сборке `System.Core.dll` v4.8 (без ослабления ACL) — `addin-build-3.log` дал `BUILD OK` (0/0).
- `runner-build-1.log`: недостающие `using` (`Collections.Generic`, `Reflection`, `Contracts.Pil.E2E`) и неоднозначность `Timer` + мелкая опечатка типа тестового секрета — исправлены; `runner-build-2.log` и все последующие сборки — **0 предупреждений, 0 ошибок**.

---

## 7. Результаты изолированных тестов

Исполняемый файл: `integrations/solidworks/tests/Pil.G6.AddIn.Tests/bin/Release/net48/Pil.G6.AddIn.Tests.exe` — реальный процесс **.NET Framework 4.8** (`net48`), запущен со `[STAThread]`. Имена всех тестовых pipe — уникальные `SolidPilot.Test.<role>.G6.<guid>` (не производственные константы). Источник CAD-данных — только `FakeCadStatusSource` (в памяти). Тестовый runner сам файлов на диске не создаёт (полные stdout-логи пишет внешний скрипт запуска в `%LOCALAPPDATA%\Temp\sp-g6-1-logs\`). Подсчёт честный по сценариям `RunTest` (внутреннее падение любого `Check` выбрасывает исключение и помечает сценарий failed → `Passed + Failed == Total`, без двойного счёта `Check`).

### Таблица изолированных групп 1–5 и группы 7 (финальные целевые прогоны с `--group-prefix` и полные прогоны без фильтра)

| Группа | Содержание (критерии задания §6.6) | Тестов | Passed / Failed / Skipped | Exit code целевого прогона | Лог целевого прогона |
|---|---|---|---|---|---|
| **Группа 1** | Метаданные (`ComVisible(false)` сборки, `ComVisible(true)` класса, CLSID `C44D1D03-…`, `Guid`/`ProgId`/`ClassInterface`, embedded `ISwAddin` `da306a0d-…`, сигнатуры `ConnectToSW`/`DisconnectFromSW`, 0 `ComRegisterFunction`), отсутствие NuGet/`swconst`/Sqlite/Host/Core, состав папок `net48`, хэши `.sln`/4 `.csproj`, CLSID не занят в реестре read-only | **4** | **4 / 0 / 0** | **0** | `group-1.-v3.log` |
| **Группа 2 (A, B)** | Жизненный цикл `Uninitialized → Idle → Ready → Suspended → Stopping`; STA-диспетчеризация (`ManagedThreadId`/`ApartmentState` источника, не поток pipe, вызов не на STA запрещён) | **2** | **2 / 0 / 0** | **0** | `group-2.-v3.log` |
| **Группа 3 (C, G)** | Защита в `Idle` и `Suspended` (гейт + провод без вызова Fake), F-MIN-01 на production AddIn (`G1` неверный HMAC proof, `G2` неканонический Base64URL с `=`) | **4** | **4 / 0 / 0** | **0** | `group-3.-v3.log` |
| **Группа 4 (D, E, H)** | Отмена `PilCancelOperation` → `Cancelled` (`D1`), непрерываемый шаг и потеря связи (`D2+H`), новая сессия с новым `HostSessionId` и 1 сверкой Source и отказом при сбое сверки (`E`), открытое транспортное `PilLinkEvent` → `Suspended` без вызова команды | **4** | **4 / 0 / 0** | **0** | `group-4.-v3.log` |
| **Группа 5 (F)** | Остановка `Stop()` ≤ 3 с без клиента (`F1`) и при молчащем открытом клиенте (`F2`, 2 итерации) | **2** | **2 / 0 / 0** | **0** | `group-5.-v3.log` |
| **Группа 7 (J)** | Побочные эффекты: снимки реестра до/после одинаковы, CLSID не зарегистрирован, PID `SLDWORKS` те же, `RegAsm` = 0, метаданные пользовательской БД неизменны, 0 утечек Bridge PID, ссылки runner без Sqlite/Host | **1** | **1 / 0 / 0** | **0** | `group-7.-v3.log` |

### Полные нефильтрованные прогоны (без `--group-prefix` — выполняются все 7 групп подряд в одном процессе)

| Прогон | Точная команда запуска | Exit code | Passed / Failed / Skipped / Total | Полный лог |
|---|---|---|---|---|
| Полный №1 (в G-6.1) | `integrations/solidworks/tests/Pil.G6.AddIn.Tests/bin/Release/net48/Pil.G6.AddIn.Tests.exe` (под страховкой `timeout --kill-after=5 180`) | **0** | **20 / 0 / 0 / 20** | `…\sp-g6-1-logs\full-run-1.log` |
| Полный №2 (в G-6.1) | та же команда без аргументов | **0** | **20 / 0 / 0 / 20** | `…\sp-g6-1-logs\full-run-2.log` |
| **Контрольный полный прогон в G-6.2 (свежая сверка результатов)** | та же команда без аргументов, в начале задачи G-6.2 на неизменной сборке | **0** | **20 / 0 / 0 / 20** (группы: 4, 2, 4, 4, 2, 3, 1 — сумма 20) | `…\sp-g6-1-logs\g62-verification-run.log` |

Измеренное фактическое время остановки: `Stop(no-client)` — **0–4 мс**, `Stop(silent-client)` — **0 мс** (на фоне целевого предела ≤ 3000 мс).

Предупреждения и ошибки среды: **не зафиксированы** в финальных прогонах (ни одного `[FAIL]`, ни одного исключения на уровне группы; все итоговые сборки 0 warnings/0 errors). Промежуточные неудачные прогоны групп 1, 3 и 6 (до исправления атрибута `ComVisible` и доработки тестовой последовательности/разбора Bridge `PilLinkEvent`/пересоздания имени T1 pipe) зафиксированы и объяснены в разделах 5–6 `Report_G-6.1` — ни один из них не засчитывался как успешный до полных зелёных прогонов.

---

## 8. Результаты STA

- **Механизм production AddIn:** `StartOnCurrentStaThread(ICadStatusSource source)` (вызван через `Program.RunOnMainSta` — `BeginInvoke` на главный STA, ожидание только на фоновом MTA потоке теста с таймаутом, при прямом вызове `RunOnMainSta` на STA стоит программный запрет) создаёт `AddInStaDispatcher` на **главном STA потоке** runner (ID потока выведен в лог как `MAIN_STA_THREAD_ID`). Диспетчер создаёт на нём скрытый WinForms `Control` и передаёт работу через `BeginInvoke`, которая исполняется внутри настоящей петли `Application.Run` на главном STA. Все обращения к `ICadStatusSource` (и `GetStatusSnapshot`, и `VerifyStateForNewSession`) идут только через этот диспетчер — из фоновых воркеров `Task`.
- **Фактические проверки (тест `B` группы 2, плюс проверки в `E` и сквозной `I1` через внешний Bridge):**
  - вызов `StartOnCurrentStaThread` с фонового MTA-потока выбросил `InvalidOperationException` (`threwOnMta == true`) — граница STA в production-коде соблюдена;
  - на запрос `PilGetCadStatus` в состоянии `Ready` ответ `Status = Completed`, `OperationId` и `RequestId` сопоставлены, значения `SwRevision`, `ActiveDocumentTitle` и `SwProcessId` точно из `FakeCadStatusSource`;
  - `fake.GetStatusCallCount == 1` (источник не вызывался раньше времени и ровно один раз на команду);
  - `fake.LastManagedThreadId == MAIN_STA_THREAD_ID`, `fake.LastApartmentState == ApartmentState.STA`, `fake.DistinctStatusThreadCount() == 1` и `AllCallsOnExpectedSta == true` — ни одного вызова статуса на фоновом потоке чтения pipe или рабочем пуле потоков;
  - `fake.LastManagedThreadId != ManagedThreadId` тестового/рабочего потока — исполнение идёт именно на главном STA, а не на фоновом потоке;
  - `fake.LastStateSyncManagedThreadId == MAIN_STA_THREAD_ID` — явная сверка Source перед `Ready` также исполняется на STA;
  - сквозной тест **`I1`** подтвердил то же самое при пути команды **через реальный внешний процесс Bridge G-5** (ответ через Bridge прошёл MAC-проверку, `fake.LastManagedThreadId == _mainStaThreadId`).

Это подтверждает корректность STA-диспетчеризации в WinForms петле `net48` runner. Поведение в живой оконной очереди SOLIDWORKS — отдельная предметная проверка G-7 (раздел 15).

---

## 9. Результаты F-MIN-01

Сводим оба уровня доказательности раздельно (по правилу G-6.0). **Статус уровня 2 (production AddIn в офлайн-контуре G-6) — ПОДТВЕРЖДЁН фактически выполненными проверками.**

### Уровень 1 — тестовый симулятор G-5 (подтверждён в G-5)
- Подтверждён в G-5 на классе `AddInSimulatorNode` в `net10` runner (`Report_G-5 — External Bridge Transport Integration.md` раздел 8.1 — тесты `G5.7` неверный секрет и `G5.9b` подмена символа/добавление `=` с правильным секретом через реальный внешний Bridge G-5). Симулятор не выдаётся за production AddIn.
- Дополнительно в G-6.1 регрессия `net10` runner (включающая эти группы) прошла целиком: `3011/3011`, exit 0.

### Уровень 2 — production AddIn `net48` G-6.1 (подтверждён офлайн, проверено повторно в G-6.2)
Проверки выполнялись на коде собранной **`SolidPilot.Pil.SolidWorksAddIn.dll`** (`AddInPipeServer` + `AddInRuntimeController` + `AddInSessionState`), а не на симуляторе; протокол и параметры D.1.6 не менялись (использованы общие `PilCryptoPrimitives` из `Contracts`).

| Требование критерия G-6 п. 7 / задания §6.6.G | Тест и путь | Фактический результат |
|---|---|---|
| Неверный `ServerProof` (неверное HMAC-значение в валидном Base64URL) | **G1** — изолированный T2 путь (production AddIn pipe-сервер) | `ServerProofRejectedCount == 1`, `LastServerProof` отвергнут, `State == Suspended` |
| Неканонический `ServerProof` (лишний `=` padding) | **G2** — изолированный T2 путь с верным общим секретом | Отвергнут строгим `DecodeBase64UrlCanonical` (`ServerProofRejectedCount` учитывается), те же нулевые последствия |
| Прекращение handshake и отсутствие `PilAuthResponse`/`ClientProof` на проводе | **G1** (T2 провод) и **I2** (сквозной путь через реальный внешний Bridge G-5, неверный `ServerProof` от Host-пира на T1) | В G1: чтение T2 даёт **EOF без таймаута (`!timedOut`) и `after == null`** — в ответ не ушло **ни одного байта/кадра**, `PilAuthResponseFramesReceived == 0`. В I2: Host пир дочитал до закрытия T1 (`sawEof && !timedOut`) — перед EOF пришло **только** штатное транспортное `PilLinkEvent` от самого Bridge (`I2 frames received on T1 after bad ServerProof before EOF: PilLinkEvent`), **ни одного `PilAuthResponse` и ни одного защищённого кадра** |
| Отсутствие вывода и использования производных ключей | G1, G2, I2 | `KeyDerivationsCount == 0` (HKDF не вызывался), `HasSessionKeys == false` (`PilEndToEndEndpoint` не создан), защищённых кадров не отправлено. В production коде стоит внутренний замок `_serverProofOk`: метод `ComputeVerifiedClientProof` бросает исключение, если вызван до успешной проверки `ServerProof` |
| Отсутствие перехода в аутентифицированную сессию | G1, G2, I2 | `IsAuthenticated == false`, `EverEnteredAuthenticated == false`, `State == Suspended` (никогда не `Authenticated` и не `Ready`), `CanAcceptOperations == false`, `CurrentHostSessionId == null`; `Fake` и его сверка Source не вызывались (`GetStatusCallCount == 0`, `StateSyncCallCount == 0`) |
| Bridge не получает возможность продолжить handshake от имени AddIn | G1 (попытка продолжения по закрытому pipe — ответа/сессии нет) и **I2** (настоящий внешний процесс Bridge G-5) | AddIn закрывает T2 без отправки `PilAuthResponse`; внешний Bridge G-5 получает T2 EOF и закрывает T1 (с best-effort транспортным `PilLinkEvent` — без подделки кадров), сам **завершается с кодом 0** (`bridge.HasExited` в пределах 10 с, `ExitCode == 0`). В G1 проверено также, что pipe-сервер production AddIn выживает после отказа и следующая чистая сессия входит в `Ready` штатно |

**Что по F-MIN-01 НЕ подтверждено G-6:** поведение при вводе секретов реальным Pairing и вход внутри живого `SLDWORKS.exe` (относится к G-7/последующим реальным условиям). В офлайн-критериях G-6 `F-MIN-01` закрыт.

---

## 10. Результаты F-MIN-02

### Уровень 1 — тестовый симулятор G-5 (подтверждён в G-5)
- Подтверждён транспортно на `AddInSimulatorNode` через реальный внешний Bridge G-5 (`Report_G-5` раздел 8.2 — тесты `G5.11`–`G5.16` путей `PilLinkEvent` и EOF, кооперативной и непрерываемой работы, переподключения и отказа старого сессионного ключа). Регрессия `net10` в G-6.1 прошла `3011/3011`.

### Уровень 2 — production AddIn `net48` G-6.1 (подтверждён офлайн, перепроверен прогоном G-6.2)
Проверен на реальных классах production AddIn и изолированно (группа 4 и link notice тест), и сквозным путём через реальный внешний Bridge G-5 (`I1` и `I3`):

| Из 8 требований критерия G-6 п. 8 / §6.6.H | Тесты и фактические измеренные доказательства |
|---|---|
| **1. Обнаружение потери связи → `Suspended`** | Через **EOF/обрыв**: тесты `D2+H` (закрытие T2 клиентом) и `I3` (`Kill` внешнего Bridge без сигнала, `TransportLinkNoticeReceivedCount == 0`) → `State == Suspended` в пределах таймаута. Через **сигнал `PilLinkEvent`**: тест открытого транспортного `PilLinkEvent` группы 4 (`TransportLinkNoticeReceivedCount == 1`, `WhichLink = HostBridge`) и сквозной `I1` (потеря T1 у живого Bridge → Bridge шлёт `PilLinkEvent` с `HostBridge`, получен и обработан) → оба пути дают один и тот же переход `Suspended` |
| **2. Прекращение приёма новых операций** | `CanAcceptOperations == false` во всех состояниях `Suspended`; тест `C2` группы 3 дополнительно проверяет, что производственный гейт `TryStartOperation` в `Suspended` отклоняет команду с `AdapterNotReady`, а `fake.GetStatusCallCount` не растёт; открытый пост-handshake кадр, не являющийся `PilLinkEvent` потери, не диспатчится как команда |
| **3. Сброс `HostSessionId` и привязки к прежней сессии** | `CurrentHostSessionId == null`, `IsAuthenticated == false` (флаг прежней аутентифицированной сессии сброшен — старая сессия не сохраняется как действующая), ссылка на `PilEndToEndEndpoint` очищена, `SessionGeneration` увеличен по сравнению с поколением на `Ready` |
| **4. Попытка безопасной отмены активной операции** | `Session.SafeCancelAttemptCount == 1` при активной команде на момент потери в `D2+H` и `I3`; сигнал токена подтверждён фактическим срабатыванием `CancellationToken.Register` внутри Fake (`fake.TokenCancelledCallbackFired == true`) |
| **5. Отсутствие дальнейших действий, если безопасная отмена невозможна** | Тесты **D2+H** (изолированно) и **I3** (через внешний Bridge): непрерываемый шаг Fake не останавливается от токена и отпускается тестом только **после** перехода в `Suspended`. После выхода из шага сработала production-ветка подавления `Session.PostLossActionSuppressedCount >= 1`, `OperationsCompletedSentCount` не увеличился (`0`), `OperationsCancelledSentCount == 0` — на старую сессию ничего не написано, компенсирующих действий/вызовов Source нет; состояние остаётся `Suspended` (проверено повторно после дополнительной паузы 200 мс) |
| **6. Результат незавершённой операции неопределён** | `Session.OutcomeUnknownCount >= 1` во всех прерываниях активной операции (`D2+H`, `I3`); в сквозном пути Host-часть операций также помечает прерванные операции `Interrupted` |
| **7. Автоматический повтор отсутствует** | `ExecutionCount` (`fake.GetStatusCallCount`) остаётся **ровно `1`** после окончания непрерываемого шага и пауз. В `I3` даже после запуска нового Bridge и входа новой сессии в `Ready` выдержка в 300 мс не дала повторного запуска старой команды (`GetStatusCallCount` остался `1` до отправки новой явной команды) |
| **8. Восстановление только через новую сессию, новый `HostSessionId` и сверку состояния** | Тесты **E** и **I3**: AddIn не возвращается в `Ready` сам по выдержке времени. На новом физическом pipe-соединении в `Suspended` до полной регистрации не становится готовым. При новом полном цикле (в `I3` — через **новый процесс внешнего Bridge** с новым `BridgeInstanceId`): выдан **новый `HostSessionId` != старому**, счётчик `VerifyStateForNewSession` Fake вырос **ровно на 1** перед новым `Ready` (`StateSyncCallCount` delta = 1) и выполнен на главном STA. При `fake.StateSyncResult = false` (тест E) допуск в `Ready` не выдан — AddIn остаётся в `Suspended` без `HostSessionId` и `CanAcceptOperations = false` |

**Осталось неподтверждённым по F-MIN-02 (за пределами G-6):** идентичное поведение в живом процессе `SLDWORKS.exe` при реальном завершении/потере Host Job Object в среде SOLIDWORKS с настоящим COM-стеком — относится к критерию 3 раздела G-7.

---

## 11. Результаты сквозного тестирования с Bridge

Сквозное тестирование использовало одновременно:
- **реальный внешний процесс Bridge G-5** (`…/integrations/solidworks/bridge/bin/Release/net10.0/publish/SolidPilot.Pil.Bridge.exe`) — без переписывания и без правок исходников Bridge (хэши `BridgeRelay.cs`/`Program.cs`/`PipeLink.cs` проверены и равны закоммиченным в G-5);
- **настоящий production AddIn** из `SolidPilot.Pil.SolidWorksAddIn.dll` (`net48`), запущенный на реальном главном STA `net48` runner (не `G5AddInSimulator`);
- `FakeCadStatusSource` **только** как источник CAD-данных;
- тестовый узел стороны Host (`HostSideE2EPeer` на `Contracts`) в качестве T1 сервера, к которому подключается клиентом внешний Bridge (проверено совпадением PID клиента на T1 и PID клиента на T2 с PID процесса внешнего Bridge — посредником был именно внешний процесс, а не прямой pipe).

| Сквозной тест (группа 6) | Что фактически прошло по проводной цепочке Host peer (T1) ↔ Bridge G-5 ↔ production AddIn (T2) | Итог |
|---|---|---|
| **I1** — полный цикл + STA + отмена + потеря T1 | T1/T2 pipe-соединения установлены через внешний Bridge (PID на обоих плечах = PID Bridge); сквозной E2E handshake с проверкой `ServerProof` AddIn и `ClientProof` Host-пира → `AdapterRegistration` в `PilProtectedFrame` с MAC-проверкой → `AdapterRegistrationResult` с `HostSessionId` → `Ready`; `PilGetCadStatus` через Bridge вернул `Completed` с данными Fake и исполнением на STA; длительная команда + `PilCancelOperation` через Bridge вернули `Cancelled`; закрытие T1 Host-пира при живом Bridge привело к приёму AddIn `PilLinkEvent` с `WhichLink = "HostBridge"` (`TransportLinkNoticeReceivedCount >= 1`), переходу в `Suspended` и самостоятельному завершению процесса Bridge | **PASS** (входит в три прогона `20/20`) |
| **I2** — сквозной `F-MIN-01` через внешний Bridge | Отправка неверного `ServerProof` через Bridge → AddIn закрывает T2 без ответа → Bridge закрывает T1 (только своё транспортное `PilLinkEvent` перед EOF, `0` `PilAuthResponse` и `0` защищённых кадров) и **сам завершается с кодом 0**; AddIn: 0 `ClientProof`/0 отправок/0 ключей, `Suspended` | **PASS** |
| **I3** — сквозной `F-MIN-02` через внешний Bridge и восстановление | При активном непрерываемом шаге внешний Bridge убит (`Kill`) → AddIn получает чистый EOF (`TransportLinkNoticeReceivedCount == 0`) → `Suspended` со сбросом `HostSessionId`, попыткой отмены (`SafeCancelAttemptCount == 1`) и подавлением post-actions после шага; запуск **нового** процесса Bridge → новый handshake/регистрация/сверка Source → новый `Ready` с новым `HostSessionId` и без повтора старой команды (`GetStatusCallCount` остался 1) | **PASS** |

Группа 6 целиком прошла при целевом запуске (`Passed = 3, Failed = 0`, exit 0 — лог `group-6.-v3.log`) и в трёх последовательных полных прогонах runner (`full-run-1`, `full-run-2`, `g62-verification-run`) — каждый раз 3/3 без падений.

---

## 12. Проверка отсутствия побочных эффектов

Все проверки выполнены фактически — и внутри теста `J` (в каждом полном прогоне, 3 раза), и отдельными read-only командами PowerShell после завершения всех прогонов:

| Объект проверки | Способ проверки | Фактический результат |
|---|---|---|
| **Реестр Windows (`HKLM\SOFTWARE\SolidWorks\AddIns`)** | Только read-only чтение подключей (`Registry.LocalMachine.OpenSubKey(path, false).GetSubKeyNames()`), отсортированный список до начала тестов сравнен с послеследним | Списки совпадают один в один (`SequenceEqual == true`, **10 ключей** до и после). Реестр на запись не открывался нигде — ни вручную, ни в коде AddIn/runner |
| **CLSID `C44D1D03-…` в реестре** | Read-only `Test-Path`/`OpenSubKey(..., false)` на `HKLM\SOFTWARE\Classes\CLSID\{…}` (до записи кода также проверялись WOW6432Node и HKCU) | Как было **не зарегистрирован** до, так и остался **не зарегистрирован** после (`False`). В AddIn нет `[ComRegisterFunction]`/`[ComUnregisterFunction]` |
| **`RegAsm` / `regsvr32`** | Не запускались ассистентом; тест J проверяет `Process.GetProcessesByName("RegAsm")` и внешний CIM-запрос | `RegAsm.exe` процессов — **0** (включая `/regfile` — не использовался вообще). В .csproj и коде нет вызовов `Process.Start` внешних инструментов регистрации |
| **`SLDWORKS.exe` / подключение к SOLIDWORKS / COM** | Снимок списка PID `Process.GetProcessesByName("SLDWORKS")` до и после тестов внутри runner и отдельно через PowerShell | PID-списки идентичны; пользовательский **`SLDWORKS.exe` с PID 13500 продолжал работать и не трогался** (не запускался, не закрывался, не вызывался через COM, `Marshal.GetActiveObject` не вызывался). Сигнатуры Interop читались только как байты метаданных DLL |
| **Изменяющие CAD-документы и команды AddIn** | В проекте AddIn нет вызовов `OpenDoc`/`CloseDoc`/`Save`/`ExitApp`/изменяющих методов; единственный команда-allowlist на транспорте — read-only `PilGetCadStatus` и `PilPing`/отмена | Подтверждено чтением кода и тестами на попытку команд вне `Ready` (`C1`/`C2` — источник не вызывается) |
| **Windows Credential Manager и секреты KIMI/Adapter** | Отсутствие кода CM/креденшалов в AddIn и runner (0 ссылок на Host/Security); использование только свежих случайных тестовых байт в RAM | К CM **не обращались**, боевые ключи `SolidPilot.Kimi.ApiKey` не читались. Тестовые секреты жили только в памяти процесса теста и не записывались |
| **Пользовательская SQLite** (`%LOCALAPPDATA%\SolidPilot\solidpilot.db`) | Метаданные `System.IO.FileInfo` (`Exists`, `Length`, `LastWriteTimeUtc`) снаружи — файл SQLite **не открывался**; отсутствие `Microsoft.Data.Sqlite` в ссылках AddIn и runner | `Length = 36864`, `LastWriteTimeUtc = 2026-12-26T11:08:07.2462756Z` — **идентичны до и после**, `LastWriteTimeUtc` не сдвинулся ни на тик |
| **Файлы за пределами разрешённых папок** | `git status --short --untracked-files=all` и контроль существующих хэшей | В репозитории нет никаких новых файлов вне новых папок `integrations/solidworks/addin/` и `integrations/solidworks/tests/Pil.G6.AddIn.Tests/` (плюс отчёты `.md` и синхронизированные документы G-6.2), за вычетом gitignored папок сборки `bin`/`obj`. Логи запусков лежат только во временной папке вне репозитория (`%LOCALAPPDATA%\Temp\sp-g6-1-logs\`) |
| **Утечки процессов** | Тест J проверяет завершение всех PID запущенных Bridge; внешний CIM-запрос по именам процессов | **0 оставшихся процессов** `SolidPilot.Pil.Bridge.exe`, `Pil.G6.AddIn.Tests.exe`, `Pil.G1.Contracts.Tests.exe`, `ApplicationHost.exe`, `RegAsm.exe`. Чужие процессы не завершались (`Kill` только по конкретному `Process`-объекту запущенного тестом PID) |

---

## 13. Обновления `_V1.md` и `PROGRESS.md`

Оба документа обновлены **только в текущей части G-6.2** после разрешения перехода к G-6.2 пользователем. В G-6.0 обновлялся только `_V1.md` (вошёл в коммит пользователя `1e8e1d3`), в G-6.1 ни `PROGRESS.md`, ни `_V1.md` не менялись.

### 13.1. Обновление `_V1.md` (`Этап 0. Подготовка Integration Foundation_V1.md`)
- **SHA-256 до G-6.2 (после G-6.0):** `c5df35110866b885815886be9c16fdb4822ab8c9bbbc22bc76bbd40418f76c66` (658–707 КБ — точное значение до правки: **707 602 байта**, совпадало с содержимым коммита `1e8e1d3`).
- **SHA-256 после G-6.2:** **`7cc9283b9af202180644e37e38182d133a1fab8b8e2cc5e8b3bd48dc9a52f2c2`** (**716 593 байта**, UTF-8 без BOM, только LF). Указанный SHA также вписан в соответствующие строки синхронизированного `PROGRESS.md`.
- **Точечно внесённые правки:**
  - добавлена строка редакции **G-6.2** в шапку с составом итога и сохранением инвариантов;
  - строка **G-6** таблицы разрешённой границы (введение) и строка **G-6** сводной таблицы **G.8** обновлены с ожидающего процедурного статуса на «реализован и проверен офлайн в G-6.0/G-6.1, G-6.2 завершает сверку и синхронизацию документов, коммит и приёмка — за пользователем» (с фактическими ссылками на `1e8e1d3`, CLSID, `20/20` и ограничение совместимости с SW2019);
  - в начале раздела **G-6** прежний блок «На момент G-6.0 код AddIn ещё не создаётся» заменён на **«Фактический результат и процедурный статус частей G-6»** (все три контрольные точки пройдены в порядке, фактические числа прогонов, незакоммиченность на момент остановки); после критерия п. 10 добавлен итоговый абзац фактического подтверждения пп. 1–10 и уровней 2 `F-MIN-01`/`F-MIN-02` с явным указанием, что совместимость с SW2019 этим не доказывается. Тексты самих критериев 1–10 не переписывались (условия готовности сохранены);
  - обновлены только статусные хвосты/строки: хвост про `F-MIN` в **H.2 п. 5** (параметры D.1.6 внутри H.2 п. 5 не тронуты), буллет **G-6** в **I.1**, три пункта рекомендуемого ближайшего порядка в **I.3** (теперь: остановка после G-6.2 → проверка/коммит/публикация пользователем и внешняя проверка GitHub/сжатие по решению пользователя → G-7 закрыт до трёх условий);
  - в «Перечне оставшихся открытых вопросов» строка статуса `F-MIN` обновлена на «оба уровня подтверждены в своих контурах, живой SW2019 не подтверждён», а пункт 4 (процедурные входы и CLSID перед G-6.1) помечен как выполненный в ходе G-6;
  - журнал правок дополнен **п. 16** (пункты 1–15 сохранены как история предыдущих редакций) и добавлена итоговая курсивная строка G-6.2 в конец (прежние итоговые строки прошлых задач сохранены выше по хронологии).
- **Подтверждённые программно инварианты правки `_V1.md`:**
  - **D.1.6 побайтово идентичен `HEAD`** (`==` → `True`);
  - количество заголовков **80 → 80**, количество таблиц **19 → 19**, повреждённых таблиц **0**; кодировка UTF-8 без BOM, CR = 0.
  - Криптопараметры `OQ-V1-03`, структура `PilProtectedFrame`, формальные статусы `AC`/`OQ-V1-06`, решения `OQ-V1-01…OQ-V1-07`, модель разрешений, топология плеч и ограничения/три условия G-7 не менялись.

### 13.2. Обновление `PROGRESS.md`
- **SHA-256 до G-6.2 (снимок G-4.6):** `3ae1f9a160edba7d0a189ba1da1d55a6de61d40ebb90f1502ec6e942b5d4562f` (**91 256 байт** — файл не обновлялся с задачи G-4.6).
- **SHA-256 после G-6.2:** **`8614bc810a99cd99fb2bae40e7636fb68b3b1e8fbffc0d5e8affe3861abc2b76`** (**97 688 байт**, 307 строк по `\n`, UTF-8 без BOM, только LF).
- **Что синхронизировано (точечно, без переписывания документа и без переписывания истории ранних этапов):**
  - дата снимка и назначение — обновлено **G-6.2**, прежние даты снимков (G-4.6, G-4.4, `67950f2`) оставлены как история;
  - раздел 1 (последние этапы G-5 и G-6 по частям; актуальный статус `F-MIN-01`/`F-MIN-02` на обоих уровнях и неподтверждённость живого SW2019);
  - раздел 2 (актуальный локальный `HEAD` = `1e8e1d3` коммита пользователя G-6.0 поверх `2484ecab G-5`, цепочка последних коммитов пользователя дополнена сверху коммитами `1e8e1d3`, `2484ecab`, `2999f3b` с сохранением прежнего хвоста цепочки; точное состояние дерева с перечнем незакоммиченных файлов — с явной пометкой, что незакоммиченность здесь заданное условие);
  - раздел 3 — добавлена компактная сводка `### 3.6` по реализованным внешним компонентам G-5 и G-6 (созданные файлы и назначение), раздел 4 — таблица файлов дополнена строками G-5, G-6 и отчётов G-5/G-6.0/G-6.1/G-6.2;
  - раздел 5.1 (актуальный SHA-256 `_V1.md` и актуальные статусы этапов), раздел 5.2 (вставлен буллет двухуровневого итога `F-MIN-01`/`F-MIN-02`), раздел 6 (в начало раздела вынесены **актуальные фактические результаты сборок и тестов G-5/G-6**, а исторический снимок G-4.3 сохранён ниже неизменным с пояснением), плюс строка контрольного хэша `_V1.md`;
  - раздел 7 (п. 2 и статус `F-MIN` в перечне техдолга), раздел 8 (п. 1 — публикация/проверка за пользователем; п. 3 переписан с «ОТКРЫТЫ» на «подтверждённые уровни 1 и 2 + что не подтверждено для G-7»; п. 4 разделён на закрытые в G-5/G-6 пункты и реально открытые эксплуатационные вопросы `OQ-V1-05`/`OQ-V1-07`/`OQ-V1-04`), раздел 9 (порядок после G-6.2 с остановкой и действиями пользователя и сохранением запрета G-7 до трёх условий).
- **Проверка структуры `PROGRESS.md`:** верхние разделы **`0`–`9` на месте (10 заголовков)**, Markdown-таблица цела (`1` таблица, `0` повреждений числа колонок с учётом `\|`).

---

## 14. Открытые вопросы

Ни один из перечисленных пунктов не препятствует результату офлайн G-6; все они требуют отдельных действий/разрешений владельца и **не** могут быть закрыты автоматически:

1. **Приёмка, коммит и публикация результатов G-6.1 и G-6.2 — только пользователем.** На завершении работы Claude Code они намеренно остаются незакоммиченными (`git status` чист от посторонних изменений, staged = 0). По вашему указанию далее: независимая проверка GitHub (внешне/пользователем — по `CLAUDE.md` §2 ассистент к GitHub/remotes не обращается), затем сжатие контекста `/compact` с сохранением решений и истории контрольных точек. Любые действия ассистента после вашего следующего сообщения выполняются только в явно порученных рамках и с соблюдением GitHub-изоляции.
2. **Отложенные решения `OQ-V1-04` и `OQ-V1-07` (остаются открытыми/отложенными — G-6 их не закрывал):**
   - `OQ-V1-04` — реальный Pairing с явным подтверждением человека, выпуск и безопасная доставка общего секрета `shared` в AddIn без раскрытия Bridge, хранение секрета в Windows Credential Manager и реальный механизм согласия пользователя; без спровижионированного секрета реальный вход AddIn Fail-Closed отклоняется (также на G-4/G-5/G-6 `PairingGrant` на проводе отклоняется).
   - `OQ-V1-07` — штатный источник пути к Bridge вне тестового `--bridge-exe` (и интеграционный вызов метода `PilBridgeSession.CancelOperationAsync` из будущего координатора/UI вне проверок сессии — UI IPC v1 не менялся).
3. **Условия и отдельные согласия G-7 (все три условия обязательны одновременно и неизменны):**
   1) реальный Pairing, реализованный и пройденный с явным подтверждением пользователя при сопряжении;
   2) определённый отдельным решением пользователя штатный источник пути к Bridge (`OQ-V1-07`);
   3) отдельное явное разрешение пользователя на сам **G-7** — плюс отдельные согласования на COM-регистрацию/`RegAsm`/изменения реестра (если не зарегистрировано пользователем ранее) и отдельное решение по файлу БД прогона (рекомендуется временная `SOLIDPILOT_DB_PATH`, либо отдельное согласие на миграцию реальной БД до v2). Сам `SLDWORKS.exe` в G-7 запускает/включает AddIn только пользователь вручную, нашими инструментами он не запускается и не закрывается.
4. **Открытые мелкие эксплуатационные/техдолговые вопросы Foundation (не в объёме G-6):** носитель ограниченной транспортной диагностики T1 при недоступной SQLite (`OQ-V1-05`); предварительный `DefaultCommandTimeoutSeconds = 30`; `Payload` без шифрования; `F-MIN-03` общего кодека (`MessageId` `"N"` и проверка непустоты), семантика `LastDispatchedMessageType`, локальное поведение таймаута операции (`Failed` в `CreatePending`), Upsert интерфейса репозитория (сессия только читает); косметические старые редакционные мелочи в `_V1.md` (латинская `s` в `sериализация:` и пометки «(предлагаемый)»).

---

## 15. Ограничения доказательности

**Обязательное положение задания (дословно):**
> **G-6 не подтверждает реальную совместимость AddIn с SOLIDWORKS 2019. Такая проверка относится к G-7.**

Конкретно чем ограничено доказательство этапов:
- **G-5 (с тестовым симулятором `AddInSimulatorNode`)** доказывает транспортный тестовый контур: внешний процесс Bridge, плечи Named Pipe T1/T2, прозрачную ретрансляцию, фильтрацию внешних типов, прохождение `PilProtectedFrame` и поведение **тестовой модели симулятора** при отказе `ServerProof` и потерях. Он **не проверял production AddIn** и не проверял SOLIDWORKS.
- **G-6 (production `SolidPilot.Pil.SolidWorksAddIn.dll` `net48` + `FakeCadStatusSource`)** доказывает **внутреннюю логику реального production кода AddIn и его взаимодействие с реальным Bridge G-5 на Named Pipes** в офлайн-контуре Windows под .NET Framework 4.8: реализацию 7 компонентов, метаданные COM-атрибутов, автомат состояний, работу STA-диспетчера в WinForms петле тестового процесса, E2E handshake/HMAC/HKDF/MAC/sequence на production коде через `Contracts`, отмену, `Suspended`/потерю/новую сессию и отсутствие повторов и побочных эффектов.
- **Что G-6 принципиально НЕ доказывает и НЕ проверяло:**
  - реальную COM-регистрацию и COM-активацию `SwAddinEntry` из `SLDWORKS.exe` через `mscoree`/CLR 4.0 (в том числе фактическое срабатывание `AssemblyResolve`/`NoInlining` в чужом `AppDomain` SOLIDWORKS при загрузке `Contracts.dll`);
  - поведение STA-диспетчера в настоящей квартире и оконной очереди главного потока живого `ConnectToSW` SOLIDWORKS при модальных диалогах, блокировках и `CommandInProgress = true`;
  - исполнение реального `SwCadStatusSource` против живого `ISldWorks` (он только скомпилирован и проверен по сигнатурам метаданных) и неизменность пользовательских CAD-документов/`GetSaveFlag()` в живом SOLIDWORKS;
  - полный эксплуатационный тракт с реальным Pairing и явным согласием человека;
  - стойкость к реальным событиям SOLIDWORKS (выгрузка AddIn из `DisconnectFromSW`, закрытие пользователем SOLIDWORKS с загруженным AddIn).
- Все эти вопросы относятся **исключительно к G-7** и не могут быть закрыты на основе результатов G-5 или G-6.

---

## 16. Итоговый статус G-6

- **Итоговый статус выполнения работы в G-6.2:** **`COMPLETE WITH NON-BLOCKING NOTES`** в смысле завершения самого объёма G-6.2 (сверка критериев, контрольный прогон, синхронизация `PROGRESS.md` и `_V1.md` и подготовка этого отчёта выполнены, изменения оставлены незакоммиченными для пользователя); при этом **официальный статус этапа G-6 как «принятого/закрытого и опубликованного» не выставляется ассистентом** — приёмка, коммит и публикация G-6 принадлежат пользователю после его проверки (и его планируемой независимой проверки GitHub).
- **Статус проверяемых критериев по двухуровневой матрице:**
  - `F-MIN-01` и `F-MIN-02` **уровень 1 (тестовый симулятор G-5)** — **подтверждены** фактическими тестами G-5;
  - `F-MIN-01` и `F-MIN-02` **уровень 2 (production AddIn `net48` в офлайн-контуре G-6 с `FakeCadStatusSource` и внешним Bridge G-5)** — **подтверждены** фактически выполненными изолированными и сквозными тестами на реальном коде AddIn (три полных прогона `20/20, exit 0`: два в G-6.1 и контрольный в G-6.2; никакие непройденные проверки не скрывались и критерии не ослаблялись);
  - компонентные критерии G-6 (сборка/метаданные/ссылки, жизненный цикл, STA, защита вне `Ready`, отмена, новая сессия, остановка ≤ 3 с, сквозной тест с внешним Bridge G-5 и отсутствие побочных эффектов) — **все проверены и пройдены** в утверждённом офлайн-объёме G-6;
  - **живая совместимость с SOLIDWORKS 2019 и реальные эксплуатационные процессы (`OQ-V1-04`, `OQ-V1-07`, `RegAsm`/реестр, живой SOLIDWORKS) — НЕ подтверждены и остаются открытыми за пределами G-6 (G-7 и отдельные решения пользователя).**
- **Повтор обязательного условия (дословно):**
> **G-6 не подтверждает реальную совместимость AddIn с SOLIDWORKS 2019. Такая проверка относится к G-7.**

- **Точка остановки Claude Code:** достигнута здесь. Следующие действия (коммит/публикация пользователем, независимая проверка GitHub, сжатие контекста с сохранением решений и истории контрольных точек) выполняются по вашему следующему распоряжению — автоматически ассистент их не начинает.

---

## 17. Перечень изменённых файлов

### А. Файлы, созданные/изменённые именно в этой задаче G-6.2 (ровно 3 разрешённых пути; изменённые остаются unstaged):
1. **Изменён (` M`):** `Этап 0. Подготовка Integration Foundation_V1.md` — точечные правки по §7.4 (SHA-256 после: `7cc9283b9af202180644e37e38182d133a1fab8b8e2cc5e8b3bd48dc9a52f2c2`).
2. **Изменён (` M`):** `PROGRESS.md` — синхронизация снимка по §7.3 (SHA-256 после: `8614bc810a99cd99fb2bae40e7636fb68b3b1e8fbffc0d5e8affe3861abc2b76`).
3. **Создан (untracked):** `Report_G-6 — AddIn Offline Implementation and Verification.md` — этот итоговый отчёт (хэш и контрольные строки фиксируются финальным `git status` и в финальном ответе).

В G-6.2 **не менялись** ни исходники, ни тесты, ни `.csproj`/`.sln`, ни `CLAUDE.md`, ни отчёты предыдущих задач (`Report_G-6.1` и др.), ни файлы G-5 (Bridge и `PilBridgeSession.cs`). Контрольная сумма 14 исходных файлов G-6.1 до и после правок документов G-6.2 проверена и осталась прежней (`9923cbfd…` — сверено финальным скриптом проверки).

### Б. Все файлы этапа G-6, присутствующие в рабочей копии к моменту завершения Claude Code в G-6.2:
**Закоммиченные пользователем в G-6.0 (`1e8e1d3`):**
- `Этап 0. Подготовка Integration Foundation_V1.md` (входила в коммит G-6.0; затем точечно изменена выше в G-6.2 — текущие правки unstaged);
- `Report_G-6.0 — Document Baseline.md` (закоммичен и не менялся после коммита).

**Созданные в G-6.1 и оставленные незакоммиченными (untracked) для коммита пользователем (14 файлов):**
- `integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj`
- `integrations/solidworks/addin/SwAddinEntry.cs`
- `integrations/solidworks/addin/AddInRuntimeController.cs`
- `integrations/solidworks/addin/AddInStaDispatcher.cs`
- `integrations/solidworks/addin/AddInPipeServer.cs`
- `integrations/solidworks/addin/AddInSessionState.cs`
- `integrations/solidworks/addin/ICadStatusSource.cs`
- `integrations/solidworks/addin/SwCadStatusSource.cs`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/Pil.G6.AddIn.Tests.csproj`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/Program.cs`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/FakeCadStatusSource.cs`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/HostSideE2EPeer.cs`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/G6IsolatedTests.cs`
- `integrations/solidworks/tests/Pil.G6.AddIn.Tests/G6BridgeAndSafetyTests.cs`

**Незакоммиченные отчёты и правки документации к концу работы Claude Code (untracked/ unstaged):**
- `Report_G-6.1 — AddIn Implementation.md` (создан в G-6.1, не менялся в G-6.2 — untracked);
- `Этап 0. Подготовка Integration Foundation_V1.md` (изменён в G-6.2 — unstaged);
- `PROGRESS.md` (изменён в G-6.2 — unstaged);
- `Report_G-6 — AddIn Offline Implementation and Verification.md` (создан в G-6.2 — untracked).

**Итоговые Git-проверки (подтверждаются внешней командой после записи этого отчёта — результаты приведены в финальном ответе):**
- `git diff --check` — **exit 0, пустой вывод**;
- `git diff --cached` — пуст (staged = 0);
- `HEAD` — `1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8`, ветка — `main`, новых коммитов ассистентом не создано;
- коммиты, `git add`, push, merge и любые обращения к GitHub/remote — **не выполнялись**.
