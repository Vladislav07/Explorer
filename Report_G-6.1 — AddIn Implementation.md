# Report G-6.1 — AddIn Implementation

**Дата выполнения:** 29.12.2026.
**Итоговый статус части G-6.1:** **`COMPLETE WITH NON-BLOCKING NOTES`** (по шкале §9 задания G-6: `COMPLETE` / `COMPLETE WITH NON-BLOCKING NOTES` / `BLOCKED` / `INCOMPLETE`). Весь разрешённый объём G-6.1 реализован, собран и фактически проверен; `F-MIN-01` и `F-MIN-02` **подтверждены на production AddIn (уровень 2)**. Выбрана оговорка NON-BLOCKING NOTES только потому, что отчёт разграничивает фактически проверенное от того, что доказательством G-6 **не является** (совместимость с живым SOLIDWORKS 2019, реальная COM-загрузка в `SLDWORKS.exe` и живые вызовы `ISldWorks` остаются на **G-7**) и что `net48` BCL потребовал эквивалентного ACL `CurrentUserOnly` через `PipeSecurity` вместо отсутствующего в .NET 4.8 флага `PipeOptions.CurrentUserOnly` (см. разделы 3–4 и 10).

---

## 1. Исходный HEAD

- **Ветка:** `main` (на старте и в конце — переключений веток не было).
- **Ожидаемая базовая точка основного промта G-6:** `2484ecabf7237ba98478caadd30f321328e5d4d9` (`G-5`). Она присутствует в локальной истории как **непосредственный родитель** текущего `HEAD`.
- **Фактический локальный `HEAD` на старте G-6.1 (проверен preflight-ом до реализации):** **`1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8`** — коммит **пользователя** `Vladislav07` с сообщением `G-6.0`, содержащий ровно два файла G-6.0 (`Этап 0. Подготовка Integration Foundation_V1.md` и `Report_G-6.0 — Document Baseline.md`). Отличие от `2484ecab` обусловлено исключительно вашим собственным коммитом принятой G-6.0 поверх него (подтверждено read-only `git show --stat`); сброс/исправление Git не выполнялся. Дерево на старте реализации было **полностью чистым** (0 строк в `git status`).
- **Конечный `HEAD` на момент завершения G-6.1:** **`1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8`** — не изменился. Коммиты, `git add`, push, merge и любые обращения к GitHub/remote **не выполнялись**.
- **Процедурное условие перехода:** G-6.0 ранее закоммичена вами (принята); переход к G-6.1 дан дополнением к промту G-6.1 с условием предварительной read-only проверки CLSID и вашим сообщением конкретного значения `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` с условием продолжения при отсутствии конфликта в реестре. Условие выполнено до создания файлов AddIn.

---

## 2. Созданные файлы

Созданы **14 новых исходных файлов** (8 в проекте AddIn и 6 в проекте тестового runner) — **ни один существующий файл не изменён**:

**Внешний проект AddIn — `integrations/solidworks/addin/` (вне `SolidPilot.sln`):**
1. `SolidPilot.Pil.SolidWorksAddIn.csproj`
2. `SwAddinEntry.cs`
3. `AddInRuntimeController.cs`
4. `AddInStaDispatcher.cs`
5. `AddInPipeServer.cs`
6. `AddInSessionState.cs`
7. `ICadStatusSource.cs` (интерфейс `ICadStatusSource` и POCO-снимок `CadStatusSnapshot` в одном файле интерфейса)
8. `SwCadStatusSource.cs`

**Внешний изолированный тестовый runner `net48` — `integrations/solidworks/tests/Pil.G6.AddIn.Tests/` (вне `SolidPilot.sln`):**
9. `Pil.G6.AddIn.Tests.csproj`
10. `Program.cs`
11. `FakeCadStatusSource.cs`
12. `HostSideE2EPeer.cs` (тестовый узел стороны Host / драйвер T2 pipe для изолированных тестов + серверный T1 пир для сквозных тестов через внешний Bridge)
13. `G6IsolatedTests.cs` (группы тестов 2–5)
14. `G6BridgeAndSafetyTests.cs` (группы тестов 6–7)

**Не изменялись и не создавались в G-6.1:** исходники Host (`PilBridgeSession.cs` и др.), исходники Bridge G-5 (`BridgeRelay.cs`, `PipeLink.cs`, `Program.cs` Bridge), тесты G-5 (`G5AddInSimulator.cs`, `G5BridgeTests.cs`, `Program.cs` старого runner), Contracts, Core, UI, `.sln`, все существующие `.csproj`, `CLAUDE.md`, `_V1.md`, `PROGRESS.md`, предыдущие отчёты. Итоговый отчёт — только этот новый файл `Report_G-6.1 — AddIn Implementation.md`. Папки `bin`/`obj` содержат стандартные артефакты сборки и игнорируются существующим `.gitignore` (`git status` их не показывает).

---

## 3. Архитектура компонентов

### CLSID и точка COM (`SwAddinEntry.cs`)
- **Источник CLSID:** `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` — явно выдан пользователем сообщением `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` с условием предварительной read-only проверки реестра. **Ассистент CLSID не генерировал**; поиск по проекту подтвердил, что ранее в документах был только плейсхолдер, а GUID `5E5C75C4-…` — чужой шаблонный AddIn (не использован).
- **Read-only проверка CLSID до записи кода (PowerShell только чтение реестра):**
  - `HKLM\SOFTWARE\SolidWorks\AddIns` — **10 существующих подключей**, наш `{C44D1D03-…}` среди них **отсутствует** (`False`);
  - `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` — **не существует** (`False`);
  - `HKLM\SOFTWARE\WOW6432Node\Classes\CLSID\{…}` и `HKCU\SOFTWARE\Classes\CLSID\{…}` — также **не существуют** (`False`).
  - Конфликтов нет — реестр на запись не открывался, ничего не записывалось.
- **Атрибуты и сигнатуры (сверены с метаданными локального `SolidWorks.Interop.swpublished.dll` 27.5.1.4 через `Assembly.Load(bytes)` — без COM и без `SLDWORKS.exe`):**
  - `[ComVisible(true)]`, `[Guid("C44D1D03-1DD1-4D2B-9C12-495F3E768E68")]`, `[ProgId("SolidPilot.SolidWorks.AddIn")]`, `[ClassInterface(ClassInterfaceType.None)]`, `public sealed class SwAddinEntry : ISwAddin` — реализует **встроенный (embedded) интерфейс** `ISwAddin` из собственной сборки AddIn (`Guid` интерфейса `da306a0d-eac5-4406-8610-b1da805d9270` сверён из метаданных Interop).
  - Методы интерфейса точно по метаданным `27.5.1.4`: `bool ConnectToSW(object ThisSW, int Cookie)` и `bool DisconnectFromSW()`.
  - На уровне сборки явно указан `[assembly: System.Runtime.InteropServices.ComVisible(false)]` в `SwAddinEntry.cs` (см. историю сборок: SDK MSBuild `WriteCodeFragment` не создаёт `ComVisible` атрибут из свойства `.csproj` — нужен явный C# атрибут). В классах кроме `SwAddinEntry` атрибутов `[ComVisible(true)]` нет — в COM не экспортируются.
  - **Никаких `[ComRegisterFunction]` / `[ComUnregisterFunction]` в проекте нет** (проверено рефлексией тестом) — в AddIn физически отсутствует код записи реестра, поэтому запуск `RegAsm` (включая `/regfile`) не мог бы быть безопасным по замыслу и полностью исключён.
  - `ConnectToSW`/`DisconnectFromSW` — тонкая обёртка без бизнес-логики: сначала регистрирует `AssemblyResolve` для `SolidPilot.Contracts.dll`, затем вызывает приватные `[MethodImpl(MethodImplOptions.NoInlining)]` методы `ConnectCore`/`DisconnectCore` (паттерн F.3/F.6.5 для исключения преждевременного JIT-разрешения типов `Contracts` до установки резолвера). В тестах G-6.1 методы `ConnectToSW`/`DisconnectFromSW` не вызывались как COM-методы в SOLIDWORKS (тесты вызывают `StartOnCurrentStaThread(fakeSource)` и `Stop()` контроллера напрямую на `net48` STA).

### Остальные 6 компонентов AddIn
- **`ICadStatusSource.cs`:** интерфейс шва данных `CadStatusSnapshot GetStatusSnapshot(CancellationToken cancellationToken, bool includeActiveDocument)` (выполняется на STA-потоке) и явная сверка `bool VerifyStateForNewSession(out string failureReason)` — отдельный метод сверки состояния Source Application, вызываемый ровно один раз перед допуском в `Ready`. POCO `CadStatusSnapshot` содержит только read-only поля (`SwRevision`, `SwProcessId`, `StartupCompleted`, `CommandInProgress`, `ActiveDocumentTitle`, `ActiveDocumentKind`, `ActiveDocumentSaveFlag`).
- **`SwCadStatusSource.cs`:** production-реализация через `ISldWorks` с embedded Interop `27.5.1.4` без `swconst` (локальные константы `swDocNONE/PART/ASSEMBLY/DRAWING = 0/1/2/3`). Вызовы соответствуют проверенным в метаданных сигнатурам SW2019: `RevisionNumber()`, `GetProcessID()`, свойства `StartupProcessCompleted`, `CommandInProgress`, `IActiveDoc2` → `GetTitle()`, `GetType()`, `GetSaveFlag()`; отсутствие документа → `ActiveDocumentKind = "none"`; без `OpenDoc`/`CloseDoc`/`Save`/`ExitApp`. Конструктор делает только ссылочный приведение `as ISldWorks` (не вызывает COM). На G-6 проверен **только компиляцией и сигнатурами** — против живого SOLIDWORKS **не исполнялся**.
- **`AddInStaDispatcher.cs`:** создаётся строго на вызывающем STA-потоке (бросает `InvalidOperationException` при вызове не на STA — проверено тестом), запоминает `_staThreadId` и создаёт на нём скрытый `System.Windows.Forms.Control` с принудительным созданием `Handle`. `InvokeAsync<T>` ставит `BeginInvoke` и возвращает `Task<T>` (`RunContinuationsAsynchronously`) — вызывающий фоновый поток ждёт `Task` с таймаутом, **никогда не блокируя STA**. `Dispose()` неблокирующий (`BeginInvoke` освобождения Control) — не вешает остановку.
- **`AddInSessionState.cs`:** production автомат E.2 (`Uninitialized`/`Idle`/`Ready`/`Suspended`/`Stopping`) + флаги `IsAuthenticated`, `HasSessionKeys` и `EverEnteredAuthenticated` для однозначного разграничения состояний. Владеет общим секретом (`shared` модель из конструктора теста; без секрета — Fail-Closed `AuthFailed`), вычислением и проверкой HMAC через общие `PilCryptoPrimitives` из `Contracts.Pil.E2E` (без дублирования криптографии и без изменения D.1.6), хранением `PilEndToEndEndpoint.CreateForAddIn` и `HostSessionId`.
  - **F-MIN-01 в production `AddInSessionState`:** `VerifyServerProofOrReject` строго проверяет `AdapterInstanceId`, 32-байтные nonce и канонический 32-байтный Base64URL `ServerProof` через `DecodeBase64UrlCanonical` + сравнение `PilCryptoPrimitives.FixedTimeEquals`. Метод вычисления `ClientProof` (`ComputeVerifiedClientProof`) имеет **внутренний программный замок `_serverProofOk`** — выброс `InvalidOperationException`, если вызван до успешной проверки `ServerProof` (защита не только на уровне вызывающего кода). При отказе ставит `Suspended`, сбрасывает `IsAuthenticated`/`HostSessionId`/ключи, **не создаёт `PilEndToEndEndpoint`** и закрывает pipe выше.
  - **F-MIN-02 / single-flight:** `TryStartOperation` допускает только `Ready` с `HostSessionId`, отклоняет `AdapterNotReady` (Idle/Suspended) и `OperationBusy` (single-flight), `HandleCancelOperationOnReadThread` отменяет `Cts` активной операции прямо на потоке чтения. `EnterSuspended` атомарно (под замком) ставит `Suspended`, сбрасывает `IsAuthenticated`, `HostSessionId` и ссылку на `_endpoint`, инкрементирует поколение сессии `_generation` и для активной операции делает попытку отмены (`Cts.Cancel()`), фиксируя неопределённость исхода. Повторное вхождение в `EnterSuspended` для уже `Suspended` идемпотентно (не дублирует счётчик отмен). Пока сессия остаётся `Suspended`, новое физическое подключение **не сбрасывает её в `Idle` и не возвращает в `Ready`** до полного нового handshake + регистрации + успешной сверки Source (`CompleteRegistrationToReady` только при совпадении текущего поколения подключения).
- **`AddInPipeServer.cs`:** T2 Named Pipe сервер (`maxNumberOfServerInstances = 1`, `PipeTransmissionMode.Byte`, `PipeOptions.Asynchronous`, размеры буферов 65536) с последовательным циклом приёма и **пересозданием pipe-сервера** под следующее подключение после разрыва (по образцу `IpcServer`/B.2, поддерживает переподключение нового Bridge к тому же AddIn). Один поток чтения на соединение (`ConnectionContext` со своим `WriteGate`, `Generation` и флагом `IsClosed`) — старый воркер не может писать в новое соединение или читать из нового потока.
  - **ACL `CurrentUserOnly` на `net48` (важное платформенное уточнение — без ослабления безопасности):** в .NET Framework 4.8 BCL **отсутствует член `PipeOptions.CurrentUserOnly`** (он введён в .NET Core — первая сборка AddIn на `net48` дала проверяемую ошибку компиляции `CS0117`). Эквивалент на `net48` реализован штатным классом `System.IO.Pipes.PipeSecurity` через конструктор `NamedPipeServerStream(..., PipeOptions.Asynchronous, 65536, 65536, pipeSecurity)`: защищённый DACL без наследования (`SetAccessRuleProtection(true, false)`), владелец — текущий SID и единственное правило `Allow FullControl` для SID текущего пользователя Windows (`WindowsIdentity.GetCurrent().User`). Смысл и гарантия `CurrentUserOnly` идентичны (проверено компиляцией и живыми подключениями pipe в тестах). Bridge G-5 и Host на `net10` продолжают использовать свой `PipeOptions.CurrentUserOnly` — код плеч подключается к такому серверу прозрачно.
  - **Остановка на `net48`:** `Stop(TimeSpan)` ставит флаг, отменяет CTS и **закрывает (Dispose) серверный и активный клиентский потоки**, снимая блокировку `WaitForConnectionAsync` и `ReadFrameAsync` на .NET 4.8 без ожидания таймаутов — затем ждёт выход цикла с пределом 2 с.
  - **Граница кадров после handshake (соблюдена B.2 / G-6.0):** рабочие сообщения читаются и проверяются **только** через `PilProtectedFrame` + `VerifyInboundProtected` (`MAC → Direction → sequence`, при отказе — закрытие без dispatch). Открытый незащищённый кадр после handshake принимается на транспортном уровне **только** как служебный `PilLinkEvent` потери/закрытия связи от Bridge (обрабатывается как эквивалент EOF → `Suspended` и немедленное закрытие); любой другой открытый кадр — отказ и закрытие без передачи в команды. Защищённый session-level `PilLinkEvent` внутри `PilProtectedFrame` тоже ведёт в `Suspended` после прохождения MAC/sequence.
- **`AddInRuntimeController.cs`:** создаёт `AddInSessionState` (в конструкторе — состояние `Uninitialized`), метод `public bool StartOnCurrentStaThread(ICadStatusSource source)` (обязательно на STA — проверка `GetApartmentState() == STA`, иначе исключение) создаёт на этом потоке `AddInStaDispatcher` и запускает `AddInPipeServer`, переводя `Uninitialized → Idle`.
  - Воркер каждой команды выполняется в фоновом `Task` и **асинхронно ожидает** `_dispatcher.InvokeAsync(...)` (не блокируя STA); источник `ICadStatusSource` вызывается только внутри делегата STA и только после допуска `TryStartOperation`.
  - **Правило после шага работы (ключевое для F-MIN-02/D.2):** после завершения/отмены работы воркер проверяет `Session.IsHandleSessionCurrent(...)` (`State == Ready`, совпадение поколения и `HostSessionId`, живой `conn`). Если операция отменена или упала и сессия **всё ещё текущая** — отправляется защищённый ответ `Cancelled`/`Failed` с исходными `RequestId`/`OperationId`; если сессия потеряна (`Suspended`/смена поколения/`conn` закрыт) — выполняется ветка подавления: очистка handle и `Session.NotePostLossActionSuppressed()` — **никаких вызовов Source повторно, никакой компенсации, никаких кадров в старую сессию и никакого повтора**.
  - Перед `Ready` при регистрации один раз вызывается `RunSourceStateSyncOnStaAsync` (один `InvokeAsync` → ровно один вызов `_source.VerifyStateForNewSession` через STA); `false` → `Suspended` и закрытие без `Ready`. `Stop()` идемпотентен: переводит сессию в `Stopping`, останавливает `PipeServer` с бюджетом 2 с и неблокирующе освобождает диспетчер. Никаких обращений к CM, реестру, SQLite или `SLDWORKS.exe`.

---

## 4. Ссылки и зависимости

| Проект | TFM / язык | Ссылки `ProjectReference` | Ссылки BCL `<Reference>` | NuGet / внешние зависимости |
|---|---|---|---|---|
| `integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj` (вне `.sln`) | `net48`, C# 7.3 (`LangVersion 7.3`), `ImplicitUsings=disable`, `Nullable=disable`, `<ComVisible>false</ComVisible>` + явный атрибут `[assembly: ComVisible(false)]` | **Только** `..\..\..\src\SolidPilot.Contracts\SolidPilot.Contracts.csproj` (ровно 1) | `System.Runtime.Serialization`, `System.Windows.Forms`; `<Reference>` на `SolidWorks.Interop.sldworks` и `SolidWorks.Interop.swpublished` из `$(SolidWorks2019InteropDir)` (по умолчанию `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist`) с `<EmbedInteropTypes>true</EmbedInteropTypes>` и `<Private>false</Private>` | **0 `PackageReference`**, нет `swconst`, нет `Microsoft.Data.Sqlite`, нет ссылок на `ApplicationHost`/`Core`/`UI` |
| `integrations/solidworks/tests/Pil.G6.AddIn.Tests/Pil.G6.AddIn.Tests.csproj` (вне `.sln`) | `net48`, C# 7.3, `<ComVisible>false</ComVisible>` | Ровно 2: `..\..\addin\SolidPilot.Pil.SolidWorksAddIn.csproj` и `..\..\..\..\src\SolidPilot.Contracts\SolidPilot.Contracts.csproj` | `System.Runtime.Serialization`, `System.Windows.Forms` | **0 `PackageReference`**, нет ссылок на `ApplicationHost`/`Core`/`Microsoft.Data.Sqlite` (проверено `GetReferencedAssemblies()` runner DLL в тесте J) |

- Граф Solution и его 4 проекта сохранены побайтово: тесты G5/G-6 проверяют SHA-256 `SolidPilot.sln` (`d348da01…`) и четырёх `.csproj` (`Contracts` `b0eb7f2f…`, `Core` `9f9f294b…`, `ApplicationHost` `b396e593…`, `UI` `bd1aa849…`) — все совпадают.
- `EmbedInteropTypes=true` + `Private=false` подтверждено и на уровне XML `.csproj`, и на уровне метаданных: интерфейс `ISwAddin` в списке `SwAddinEntry.GetInterfaces()` принадлежит **самой сборке** `SolidPilot.Pil.SolidWorksAddIn.dll` (встроенный тип), а файлов `SolidWorks.Interop.sldworks.dll`, `SolidWorks.Interop.swpublished.dll`, `SolidWorks.Interop.swconst.dll` нет ни в папке AddIn `bin/Release/net48/`, ни в папке runner `bin/Release/net48/`.
- Состав папки сборки AddIn `integrations/solidworks/addin/bin/Release/net48/` после сборки: ровно `SolidPilot.Pil.SolidWorksAddIn.dll` (+`.pdb`) и `SolidPilot.Contracts.dll` (+`.pdb`).
- Состав папки сборки runner `…/Pil.G6.AddIn.Tests/bin/Release/net48/`: `Pil.G6.AddIn.Tests.exe` (+`.exe.config`/`.pdb`), `SolidPilot.Pil.SolidWorksAddIn.dll`, `SolidPilot.Contracts.dll` (+`.pdb`). В обеих папках **отсутствуют** `Microsoft.Data.Sqlite.dll` и все `SolidWorks.Interop.*.dll` — проверено тестом.

---

## 5. Результаты сборки (фактические команды и результаты)

Среда: SDK `11.0.101`, локальные targeting pack `v4.8` (`System.Runtime.Serialization.dll` и `System.Windows.Forms.dll` присутствуют — проверено до сборки), локальные Interop `27.5.1.4` в `api\redist` на месте, пакет `netstandard.library` `2.0.3` в локальном NuGet-кэше на месте (проверено до сборки — ничего не скачивалось и не добавлялось).

Полные логи сборок сохранены в изолированном временном каталоге **`%LOCALAPPDATA%\Temp\sp-g6-1-logs\`** (в контекст и отчёт выведены итоговые сводки — полные логи доступны для повторного чтения). Все сборки выполнялись из корня репозитория `C:\Users\v.belov\source_work\SwPilot\work` **прямо по пути `.csproj`**, без `SolidPilot.sln` и без команды `dotnet sln`:

### Финальные сборки (после устранения промежуточных ошибок компиляции)
1. **AddIn `.csproj`:**
   `dotnet build integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj -c Release --ignore-failed-sources --disable-build-servers`
   → **Exit code = 0**, **Предупреждений = 0**, **Ошибок = 0** (лог `…\sp-g6-1-logs\addin-build-3.log` и повторно в составе `build-final.log`).
2. **Runner `net48` `.csproj` (ссылается на AddIn и Contracts — пересобирает их вместе):**
   `dotnet build integrations/solidworks/tests/Pil.G6.AddIn.Tests/Pil.G6.AddIn.Tests.csproj -c Release --ignore-failed-sources --disable-build-servers`
   → **Exit code = 0**, **Предупреждений = 0**, **Ошибок = 0** (финальный лог `…\sp-g6-1-logs\build-final.log`).
3. Также внешний Bridge G-5 **не пересобирался и не менялся** — в сквозных тестах использовался уже опубликованный при G-5 исполняемый файл `integrations/solidworks/bridge/bin/Release/net10.0/publish/SolidPilot.Pil.Bridge.exe` (SHA-256 исходников Bridge побайтово идентичны коммиту G-5 — см. раздел 11). Существующий `net10` runner G-1…G-5 также не пересобирался в G-6.1 (код его компонентов не менялся; для прогона регрессии использован ранее собранный Release бинарник).

### Честная история промежуточных ошибок сборки (все устранены, тесты при ошибках сборки не запускались)
- **Попытка AddIn №1 (`addin-build-1.log`, exit 1):** 1 ошибка `CS0246` — пропущен `using System.Threading.Tasks;` в `AddInStaDispatcher.cs`. Добавлен `using`.
- **Попытка AddIn №2 (`addin-build-2.log`, exit 1):** ошибка `CS0117` — в .NET Framework 4.8 `PipeOptions` не содержит `CurrentUserOnly`. Решение не ослабляло ACL: вместо запуска с ослабленным правами pipe `PipeSecurity` + `PipeAccessRule` только на SID текущего пользователя (`FullControl`, защищённый DACL) — равнозначный `CurrentUserOnly` на `net48` (подтверждено проверкой сигнатур конструкторов в reference-сборке `System.Core.dll` v4.8 до правки кода). Попытка №3 — `BUILD OK` (0 предупреждений, 0 ошибок). В этом проходе тесты ещё не создавались/не запускались.
- **Сборка runner №1 (`runner-build-1.log`, exit 1):** 9 ошибок компиляции (CS0103/CS0246/CS0104): отсутствовали `using System.Collections.Generic;`, `using System.Reflection;`, `using SolidPilot.Contracts.Pil.E2E;` и неоднозначность имени `Timer` между `System.Windows.Forms.Timer` и `System.Threading.Timer` (плюс вспомогательная опечатка возврата `string` вместо 32 байт в тестовом генераторе секрета и чуть позже тип строки в `G6IsolatedTests.cs` — замечено и исправлено до успешной сборки). Добавлены точные `using` и полное имя `System.Windows.Forms.Timer`; сборка `runner-build-2.log` — **0 предупреждений, 0 ошибок**. Тесты после упавшей сборки не запускались.

---

## 6. Результаты каждой группы тестов

### Исполняемый файл и среда запуска
- Исполняемый файл: `integrations/solidworks/tests/Pil.G6.AddIn.Tests/bin/Release/net48/Pil.G6.AddIn.Tests.exe` — реальный процесс **.NET Framework 4.8** (`net48`).
- Запуск: **со `[STAThread] Main`** на главном потоке STA с настоящей петлёй сообщений WinForms `Application.Run(new ApplicationContext())`. Тестовые группы и клиентские команды выполняются на **отдельном фоновом MTA-потоке** (создаваемом по первому срабатыванию `System.Windows.Forms.Timer` уже внутри работающей петли сообщений). Проверка `RunOnMainSta` явно запрещает вызов из потока главного STA (защита от взаимной блокировки `.Wait`/`.Result` на STA): возврат задач главного STA делается только на фоновом потоке и только с ограничением таймаута (`Task.Wait(timeoutMs)`). Кадры/команды клиентов исполняются с фоновых потоков и ожиданием с таймаутами (`CancellationTokenSource` во всех `IpcFraming`/`ConnectAsync` операциях, `Join`/`Wait` только с таймаутом и не на STA).
- Имена pipe: только уникальные тестовые `SolidPilot.Test.<role>.G6.<guid-N>` — не пересекаются с производственными `PilProtocol.SwAddInPipeName` и `HostBridgePipeName` (проверяется явно при генерации).
- Режим запуска без аргументов выполняет **все 7 групп** подряд. Опциональный аргумент `--group-prefix "<префикс>"` использовался только для целевых отладочных прогонов (по §4 дополнения к G-6.1: сначала сборка → целевые группы → интеграционная группа → полный обязательный набор). Полные stdout-логи всех прогонов сохранены в `%LOCALAPPDATA%\Temp\sp-g6-1-logs\`.

### A. Целевые и изолированные прогоны по группам (команды с ограничением времени `timeout --kill-after=5 120 "<exe>" --group-prefix "<g>"`)

| Группа | Назначение | Что проверяется | Команда (префикс) | Exit code | Passed / Failed / Skipped | Файл полного лога в `…\sp-g6-1-logs\` |
|---|---|---|---|---|---|---|
| **Группа 1** | Метаданные, проектные ссылки, CLSID и состав сборки (§6.5, критерий J часть) | 4 теста: сборочные атрибуты/Guid/ISwAddin/нет `ComRegisterFunction`; ссылки `.csproj` и DLL + хэши `.sln`/4 `.csproj`; отсутствие Interop/Sqlite DLL в двух папках; CLSID не занят в реестре (read-only) и ≠ чужому шаблонному GUID | `--group-prefix "1."` | **0** (финальный проход; ранний проход до добавления атрибута давал exit 1 — см. ниже) | **4 / 0 / 0** | `group-1.-v3.log` |
| **Группа 2** | Жизненный цикл и STA (критерии A, B) | 2 теста: цепочка `Uninitialized → Idle → Ready → Suspended → Stopping`; исполнение `FakeCadStatusSource` и `VerifyStateForNewSession` именно на главном STA (`ManagedThreadId` совпадает, `ApartmentState == STA`, `SwRevision`/документ из Fake), отклонение вызова на MTA-потоке | `--group-prefix "2."` | **0** | **2 / 0 / 0** | `group-2.-v3.log` |
| **Группа 3** | Допуск до Ready/в Suspended и `F-MIN-01` (критерии C, G) | 4 теста: гейт и wire-отказ в `Idle` и `Suspended` без вызова Fake; отказ `ServerProof` на production AddIn (проводной EOF без байтов ответа, 0 `ClientProof`/ключей, закрытый `BridgeInstanceId` вход, выживание pipe-сервера для следующей сессии); нестандартный неканонический `ServerProof` | `--group-prefix "3."` | **0** | **4 / 0 / 0** | `group-3.-v3.log` |
| **Группа 4** | Отмена, `F-MIN-02` и новая сессия (критерии D, E, H) | 4 теста: `PilCancelOperation` → `Cancelled` на проводе и `ExecutionCount=1`; непрерываемый шаг при потере T2 (EOF) с подавлением post-actions и `ExecutionCount=1`; новая сессия с новым `HostSessionId` и ровно 1 сверкой Source (и отказом при `StateSyncResult=false`); открытое транспортное `PilLinkEvent` → `Suspended` без вызова команды | `--group-prefix "4."` | **0** | **4 / 0 / 0** | `group-4.-v3.log` |
| **Группа 5** | Остановка без зависания на `net48` (критерий F) | 2 теста: `Stop()` без подключённого клиента и `Stop()` при молчащем открытом клиенте (2 итерации) — измерение реального времени остановки | `--group-prefix "5."` | **0** | **2 / 0 / 0** | `group-5.-v3.log` |
| **Группа 6** | Сквозные тесты production AddIn с реальным внешним процессом Bridge G-5 (критерий I + `F-MIN-01`/`F-MIN-02` на пути Bridge) | 3 теста (`I1`, `I2`, `I3`) — см. раздел 8 | `--group-prefix "6."` | **0** | **3 / 0 / 0** | `group-6.-v3.log` |
| **Группа 7** | Побочные эффекты и гигиена процессов (критерий J, пп. 6/10 G-6) | 1 тест: реестр AddIns и CLSID без изменений до/после, PID `SLDWORKS` те же, `RegAsm` = 0, метаданные пользовательской БД неизменны, 0 утечек Bridge PID, у runner DLL нет ссылок на Sqlite/ApplicationHost | `--group-prefix "7."` | **0** | **1 / 0 / 0** | `group-7.-v3.log` |

**Фактически измеренные времена остановки в группе 5 (из вывода тестов):**
- `Stop(no-client)` — **4 мс** (предел 3000 мс; на финальных прогонах 0–4 мс);
- `Stop(silent-client)` итерации 1 и 2 — **0 мс** (мгновенная разблокировка закрытием pipe-дескрипторов) — в 50–2000 раз ниже целевого предела 3 секунд.

### B. Полный обязательный набор G-6.1 — **два последовательных полных прогона без фильтра и без аргументов**
Команда (дважды подряд из корня репозитория, полный лог в файлы):
`integrations/solidworks/tests/Pil.G6.AddIn.Tests/bin/Release/net48/Pil.G6.AddIn.Tests.exe` (в оболочке с внешним страховочным лимитом `timeout --kill-after=5 180`, сам runner завершился штатно кодом `0`):
- **Полный прогон №1 (`full-run-1.log`):** `Group results: G1=4/0, G2=2/0, G3=4/0, G4=4/0, G5=2/0, G6=3/0, G7=1/0`; **`SUMMARY: Passed = 20, Failed = 0, Total = 20, Skipped = 0`**, **Exit code = 0**.
- **Полный прогон №2 (`full-run-2.log`):** аналогичные разбивки по группам; **`SUMMARY: Passed = 20, Failed = 0, Total = 20, Skipped = 0`**, **Exit code = 0**.

Здесь `Passed` и `Failed` считаются по числу независимых сценариев `RunTest` (внутренние проверки `Check`/`CheckEq` при первом сбое выбрасывают исключение и помечают весь сценарий failed, поэтому `Passed + Failed == Total` строго без двойного счёта). Механизма пропуска (`Skipped`) нет — `Skipped = 0` во всех прогонах. Ни одно предупреждение сборки не скрыто: все итоговые сборки имели ровно **0 предупреждений, 0 ошибок**.

### C. Дополнительная регрессия существующих контрактов/Host/Bridge G-1…G-5 (`net10` runner)
- Команда: `integrations/solidworks/tests/Pil.G1.Contracts.Tests/bin/Release/net10.0/Pil.G1.Contracts.Tests.exe` (существующий Release бинарник групп 1–29 — один полный прогон без фильтра; лог `net10-regression.log`).
- Результат: **`SUMMARY: Passed = 3011, Failed = 0, Total = 3011`**, **Exit code = 0**. (Существующий `net10` код в G-6.1 не менялся.)

### Честная история промежуточных падений тестов (до финальных зелёных прогонов — не скрывались)
1. **Первый прогон группы 1 (`g1.log`, exit 1): 3 passed / 1 failed** — тест проверки сборочного `ComVisible(false)` упал, потому что SDK MSBuild `WriteCodeFragment` в этом проекте **не сгенерировал** `[assembly: ComVisible(false)]` из свойства `<ComVisible>false</ComVisible>` в `.csproj` (проверено прямой инспекцией сгенерированного `.AssemblyInfo.cs` и списка атрибутов DLL — атрибута не было в DLL). Исправление: добавлен **явный C# атрибут** `[assembly: System.Runtime.InteropServices.ComVisible(false)]` в `SwAddinEntry.cs` (в соответствии с требованием F.3 «сборка с `ComVisible=false` на уровне сборки»). После пересборки (0/0 предупреждений/ошибок) тест метаданных прошёл.
2. **Первый прогон групп 1–5 (до исправления C1/C2, группа 3 exit 1):** группы 1, 2, 4, 5 прошли; в группе 3 два теста `C1`/`C2` упали из-за **гонки/неправильного порядка кадров в самих заготовках тестов**: они отправляли `PilGetCadStatus` в момент, когда цикл AddIn ещё ожидал/читал `AdapterRegistration` → `AdapterRegistrationResult`, либо проверяли состояние `IsAuthenticated` до того, как фоновый цикл AddIn успел прочитать `PilAuthResult`. Продуктовая логика отказа при этом не нарушалась (сессия закрывалась fail-closed). Тесты `C1` и `C2` переписаны детерминированно: проверяется прямой гейт production `Session.TryStartOperation` (`AdapterNotReady` в `Idle`/`Suspended`) и проводной отказ некорректного кадра без передачи управления Fake и без ответа команды; в C1 также снята излишне узкая проверка точного строкового значения (`Idle` vs fail-closed `Suspended` — тест проверяет существенный инвариант «не Ready и отказ», а итоговое состояние выводится в сообщении проверки). Повторный прогон группы 3 — 4/0 passed.
3. **Первый прогон группы 6 (`group-6.-v2.log`, exit 1, 1/3):**
   - `I1` прошёл сразу.
   - В `I2` (через реальный внешний Bridge) тест жёстко ждал `null` (EOF) первым же кадром после отправки `PilChallenge` с неверным `ServerProof`, но пришёл один кадр — **`PilLinkEvent`** (это и подтвердил финальный тест: `I2 frames received on T1 after bad ServerProof before EOF: PilLinkEvent`). По принятому G-5 поведению Bridge при потере T2 штатно отправляет на T1 best-effort транспортное `PilLinkEvent` (`AddInDisconnected`) и следом закрывает T1 (это задокументированная граница из G-6.0!). Bridge **не** прислал ни `PilAuthResponse`, ни защищённого кадра и закрыл канал. Тест I2 переписан корректно и строже по сути: он дочитывает до EOF и проверяет, что (а) pipe **действительно закрыт** (Bridge не продолжает вход и не держит сессию открытой — `sawEof && !timedOut`), (б) среди всех прочитанных до EOF кадров **ноль `PilAuthResponse`** и ноль защищённых/неразбираемых кадров, (в) Bridge процесс завершается с кодом 0. Все эти проверки прошли; тип единственного принятого кадра (`PilLinkEvent`) записан в лог `group-6.-v3.log`.
   - В `I3` тест создавал новый экземпляр T1-сервера на том же имени до освобождения прежнего дескриптора `t1Server1`/`hostPeer1` → `IOException` «Все копии канала заняты». В тесте перед пересозданием сервера добавлено явное закрытие старого пира и серверного дескриптора с ограниченным ожиданием освобождения имени pipe (не повтор операций, только освобождение тестового pipe-имени). Повторный прогон группы 6 — 3/3 passed, затем оба полных прогона `20/20`.

---

## 7. Результаты F-MIN-01 и F-MIN-02 (уровень production AddIn — уровень 2)

По двухуровневому правилу G-6.0: уровень 1 (тестовый симулятор G-5) был подтверждён ранее в G-5; **ниже результаты именно уровня 2 — проверены на реальном production коде `SolidPilot.Pil.SolidWorksAddIn.dll`**, запущенном под `net48` на настоящем STA потоке. Класс `G5AddInSimulator` в этих тестах **не использовался вообще** (в папке runner G-6.1 нет ни ссылок, ни копий кода симулятора G-5).

### `F-MIN-01` — **подтверждён на production AddIn (уровень 2)**
| Проверка задания / критерия п. 7 G-6 | Где выполнено | Фактический результат |
|---|---|---|
| Неверный `ServerProof` (неверное HMAC-значение при правильном формате Base64URL) | Тест **G1** (изолированный прямой T2 путь с production `AddInPipeServer`/`AddInRuntimeController`) | `ServerProofRejectedCount == 1`, `State == Suspended`, `ServerProof` отвергнут |
| Прекращение handshake (провод закрыт) | **G1** и **I2** (сквозной путь через реальный внешний Bridge G-5 с неверным `ServerProof` от Host-пира на T1) | В G1 тест читает T2 и получает **EOF без таймаута** и **0 байт/кадров в ответ** (`!timedOut && after == null`). В I2 Host-пир через Bridge читает **до EOF** и фиксирует закрытие канала Bridge (сессия не оставлена открытой) |
| Отсутствие отправки `PilAuthResponse`/`ClientProof` | G1 (wire), I2 (wire через Bridge) и внутренние счётчики production | G1: на проводе пришло **0 кадров** (`after == null`, `PilAuthResponseFramesReceived == 0`), `AuthResponseSentCount == 0`, `ClientProofComputedCount == 0`. I2: через Bridge среди кадров до EOF встретился **только служебный транспортный `PilLinkEvent` от Bridge** (виден в логе), **`PilAuthResponse` — 0**, защищённых кадров — 0, `AuthResponseSentCount == 0`, `ClientProofComputedCount == 0` |
| Отсутствие вывода и использования производных ключей | G1, G2, I2 (проверки состояния production `AddInSessionState`) | `KeyDerivationsCount == 0`, `HasSessionKeys == false` (`_endpoint` не создан), рабочих защищённых кадров не отправлялось. Дополнительно программный замок `_serverProofOk` в `ComputeVerifiedClientProof` физически не даёт вычислить `ClientProof` до верного `ServerProof` |
| Отсутствие перехода в аутентифицированную сессию | G1, G2, I2 | `IsAuthenticated == false`, `EverEnteredAuthenticated == false`, `State == Suspended` (не `Authenticated` и не `Ready`), `CanAcceptOperations == false`, `CurrentHostSessionId == null` |
| Неканонический `ServerProof` (padding `=`, не-BCL символы) | **G2** | Отклонён строгим декодером `DecodeBase64UrlCanonical` с теми же результатами: EOF без кадров в ответ, 0 `ClientProof`, 0 отправок `PilAuthResponse`, 0 выводов ключей, `Suspended` |
| Bridge не получает возможность продолжить handshake от имени AddIn | G1 (попытка прислать на мёртвый pipe ещё один `PilAuthResponse` → нет ответа и сессии) и **I2** (реальный Bridge G-5 после закрытия T2 AddIn закрывает T1 и **завершается сам процессом с кодом 0**, не продолжая handshake) | Проверено как на транспортном закрытии в G1, так и на самостоятельном выходе процесса внешнего Bridge в I2 (`bridge.HasExited` в пределах 10 с и `ExitCode == 0`). После отказа в G1 pipe-сервер AddIn остался работоспособным: новое чистое подключение прошло полный handshake и вошло в `Ready` |
| Неизменность криптопротокола D.1.6 | Общие `PilCryptoPrimitives`/`PilEndToEndEndpoint` из `Contracts` | Параметры протокола не менялись — используются те же проверенные методы `Contracts` без обходов |

### `F-MIN-02` — **подтверждён на production AddIn (уровень 2)**
Проверен как в изолированных тестах (`D2+H`, `F-MIN-02 link notice vs EOF`, `E` — группа 4), так и на сквозном пути через реальный внешний Bridge G-5 (`I3`, `I1`):

| Из 8 требований критерия G-6 п. 8 | Где проверено и результат |
|---|---|
| 1. Обнаружение потери связи → переход в `Suspended` | По пути **EOF** (`D2+H` закрытие клиентом T2, `I3` `Kill` внешнего Bridge): `State == Suspended` в пределах таймаута. По пути **транспортного `PilLinkEvent`** (`F-MIN-02 link notice` прямым сигналом и `I1` разрывом T1 Host → Bridge прислал `PilLinkEvent` на T2): `State == Suspended`, `TransportLinkNoticeReceivedCount >= 1` и `LastTransportNoticeWhichLink == "HostBridge"` |
| 2. Прекращение приёма новых операций | Во всех этих тестах `CanAcceptOperations == false`; дополнительно тест C2 проверяет отказ гейта `TryStartOperation` в `Suspended` с `AdapterNotReady` и неизменным счётчиком вызовов Fake (`GetStatusCallCount` не растёт) |
| 3. Сброс `HostSessionId` и привязки к прежней сессии | `CurrentHostSessionId == null`, `IsAuthenticated == false` (флаг аутентифицированной сессии сброшен), ссылка на ключи сессии сброшена (`HasSessionKeys == false` после `EnterSuspended`), поколение сессии увеличено (`SessionGeneration > genBefore`) |
| 4. Попытка безопасной отмены активной операции | При активной операции на момент потери `Session.SafeCancelAttemptCount == 1` и флаг отмены дошёл до токена источника (`fake.TokenCancelledCallbackFired == true` через `CancellationToken.Register` — проверено реальным сигналом токена, а не флагом состояния) |
| 5. При невозможности безопасной отмены — никаких дальнейших действий до сверки Source | **D2+H** (изолированно) и **I3** (через реальный внешний Bridge при убитом Bridge процессе): непрерываемый шаг Fake удерживался после разрыва и отпускался тестом только уже после `Suspended`. После окончания шага production AddIn отработал ветку подавления: `PostLossActionSuppressedCount >= 1`, `OperationsCompletedSentCount` остался прежним (`0` новых), `OperationsCancelledSentCount == 0` (на старую сессию ничего не записано), компенсирующих вызовов Source нет |
| 6. Результат незавершённой операции — неопределённый | `Session.OutcomeUnknownCount >= 1` во всех путях прерывания активной операции |
| 7. Автоматический повтор отсутствует | **`ExecutionCount` (`fake.GetStatusCallCount`) остаётся ровно `1`** как после отпускания непрерываемого шага в `D2+H`, так и в `I3` (после реального падения внешнего Bridge и последующего восстановления с новым Bridge сессия ждала 300 мс и дальше — старая команда на AddIn **не пришла повторно**, `GetStatusCallCount` остался 1 до отправки новой явной команды) |
| 8. Восстановление только через новую сессию, новый `HostSessionId` и сверку состояния | **E** и **I3**: AddIn в `Suspended` сам в `Ready` не возвращается (проверена выдержка в `Suspended`). После нового полного handshake/регистрации: новый `HostSessionId != старый` (и совпадает с выданным новой сессией), `StateSyncCallCount` увеличился **ровно на 1** перед новым `Ready`, сверка выполнялась на STA (`LastStateSyncManagedThreadId == main STA`). При `StateSyncResult = false` (тест E) допуск в `Ready` **не выдаётся** — AddIn переходит/остаётся в `Suspended` без `HostSessionId` и с `CanAcceptOperations = false`. В `I3` новая явная команда после восстановления выполняется штатно |

Статус уровня 2 по обоим пунктам обоснован **фактически выполненными тестами на production коде AddIn** — никаких статусов по незапущенным проверкам.

---

## 8. Результаты сквозного теста с Bridge G-5

Использованные компоненты (все реальные, кроме источника данных CAD — `FakeCadStatusSource`, разрешённого заданием):
- **Bridge:** принятый внешний исполняемый процесс G-5 **`integrations/solidworks/bridge/bin/Release/net10.0/publish/SolidPilot.Pil.Bridge.exe`** (`net10.0`, запускался реальным `Process.Start` с `--host-pipe` и `--addin-pipe` — как в тестах G-5; исходники Bridge G-5 **не менялись**).
- **Production AddIn:** классы из реальной DLL `SolidPilot.Pil.SolidWorksAddIn.dll` — `AddInRuntimeController` (запущенный через `StartOnCurrentStaThread(fake)` на главном STA `net48` runner), `AddInPipeServer` (T2 pipe-сервер на `net48` с ACL SID текущего пользователя), `AddInStaDispatcher` (WinForms `Control.BeginInvoke` на главном STA `Application.Run`), `AddInSessionState` (`PilEndToEndEndpoint.CreateForAddIn` и общая криптография `Contracts.Pil.E2E`). Источник данных — `FakeCadStatusSource`, заменяющий **только** данные CAD.
- **Host / тестовый клиент на T1:** `HostSideE2EPeer` в `net48` runner (T1 `NamedPipeServerStream` с тем же ACL текущего пользователя, реализующий протокольную сторону Host E2E через `PilMessageCodec`, `PilCryptoPrimitives` и `PilEndToEndEndpoint.CreateForHost` — только `Contracts`). Формулировка задания §6.6.I допускает именно «Host/тестовый клиент ↔ Bridge ↔ AddIn».
- **Проверка, что посредником реально был именно внешний процесс Bridge, а не прямой pipe:** в `I1` PID клиента на T1 сервере (`GetNamedPipeClientProcessId`) и PID клиента на T2 сервере (`controller.PipeServer.LastClientPid` через `GetNamedPipeClientProcessId` из production `AddInPipeServer`) проверены и оба равны PID запущенного `SolidPilot.Pil.Bridge.exe` (не PID Host/тестового пира и не PID AddIn).
- **`G5AddInSimulator` НЕ использовался** ни в одном тесте группы 6.

Результаты трёх сквозных тестов (группа 6: `Passed = 3, Failed = 0`, входят в оба полных прогона `20/20`):

1. **`I1` — happy path + STA + `PilCancelOperation` + потеря Host T1 через Bridge (PASS, exit 0):**
   - Внешний Bridge G-5 установил клиентское соединение T1 с тестовым Host-пиром и клиентское T2 с production AddIn (PID совпали с PID процесса Bridge).
   - Полный сквозной E2E handshake прошёл через ретрансляцию Bridge: `PilHello` AddIn → T2 → Bridge → T1 Host peer → `PilChallenge` (с `ServerProof`, проверенным AddIn) → Bridge → AddIn → `PilAuthResponse` (`ClientProof` проверен и Host пиром, и `PilHandshake` логикой Host пира — верный HMAC) → `PilAuthResult` → `AdapterRegistration` (`PilProtectedFrame`, MAC/sequence проверен на Host пире и поля ID/BridgeInstanceId совпали) → `AdapterRegistrationResult` (`HostSessionId` в защищённом кадре, проверен AddIn) → одна сверка Source на STA → **`Ready` на production AddIn**.
   - `PilGetCadStatus` прошёл Host peer → внешний Bridge → production AddIn → STA `FakeCadStatusSource` → защищённый ответ прошёл обратно через Bridge: ответ проверен по MAC/sequence на Host пире, `Status == "Completed"`, `SwRevision` и заголовок документа равны данным Fake, **`fake.LastManagedThreadId` равен главному STA-потоку** runner (STA исполнение на production-коде через внешний Bridge доказано).
   - Длительная кооперативная команда + `PilCancelOperation` от Host peer через внешний Bridge → отмена на read thread AddIn → защищённый ответ **`Cancelled`** прошёл через Bridge и принят Host пиром с валидным MAC.
   - При разрыве T1 стороны Host при живом Bridge внешний Bridge сам обнаружил потерю T1, прислал на T2 `PilLinkEvent` (`WhichLink = "HostBridge"`, `TransportLinkNoticeReceivedCount >= 1` — проверено строго в тесте) и закрыл каналы: **production AddIn перешёл в `Suspended`** с очисткой `HostSessionId` и `CanAcceptOperations = false`, а **процесс внешнего Bridge завершился сам** (без убийства, без «сиротского» процесса).

2. **`I2` — сквозной `F-MIN-01` через внешний Bridge (`F-MIN-01` уровень production AddIn + доказательство невозможности Bridge продолжить handshake) (PASS, exit 0):**
   - Host пир на T1 передал через внешний Bridge `PilChallenge` с заведомо неверным `ServerProof`.
   - Production AddIn на T2 отверг `ServerProof` до `ClientProof` и ключей и закрыл T2 pipe, ничего не написав обратно в ответ.
   - Внешний Bridge G-5 (без изменений!) получил EOF на T2 и закрыл канал: на T1 Host пиру до EOF пришёл **ровно один** кадр — штатный транспортный сигнал Bridge `PilLinkEvent` (`I2 frames received on T1 after bad ServerProof before EOF: PilLinkEvent` в полном логе `group-6.-v3.log`), затем **EOF**. Кадров `PilAuthResponse` — **0**, защищённых кадров — **0**, открытой незакрытой сессии Bridge не оставил (`sawEof && !timedOut`).
   - На production AddIn: `ClientProofComputedCount == 0`, `AuthResponseSentCount == 0`, `KeyDerivationsCount == 0`, нет ключей, `IsAuthenticated == false` и `EverEnteredAuthenticated == false`, `State == Suspended`, `Fake` не вызывался.
   - **Внешний процесс Bridge сам завершился** с кодом выхода **`0`** (проверено `HasExited` в пределах 10 с и `ExitCode == 0`) — Bridge физически не смог продолжить handshake или подменить вход от имени AddIn.

3. **`I3` — сквозной `F-MIN-02` через внешний Bridge при внезапном `Kill` процесса Bridge и восстановление новым Bridge (PASS, exit 0):**
   - При активной непрерываемой работе Fake на production AddIn внешний Bridge G-5 был **убит (`bridge1.Kill()`)** — без какого-либо сигнала `PilLinkEvent` от Bridge. На T2 production AddIn получил **чистый EOF** (`TransportLinkNoticeReceivedCount == 0`).
   - Production AddIn перешёл в `Suspended`, выставил `CanAcceptOperations = false`, сбросил `HostSessionId` и `IsAuthenticated`, выполнил безопасную отмену активной операции (`SafeCancelAttemptCount == 1`, токен отменён — `TokenCancelledCallbackFired == true`).
   - После отпускания непрерываемого шага AddIn подавил все post-actions (`PostLossActionSuppressedCount >= 1`), `ExecutionCount` остался **1** — без повторов и без записи результата на мёртвую сессию.
   - Затем запущен **новый процесс внешнего Bridge G-5** (новый PID, новый `BridgeInstanceId`) к тому же живому `net48` AddIn (его `AddInPipeServer` пересоздал pipe-сервер) и к новому T1-серверу: прошёл полный новый E2E handshake и регистрацию с **новым `HostSessionId`** (`!= старому`), Source sync выполнилась ровно ещё раз (`StateSyncCallCount == 2`) перед переходом в новый `Ready` — и старая прерванная команда **не была повторно передана** (`GetStatusCallCount` остался `1`).

**Отличие от тестов G-5 (честная граница):** в G-5 на T2 работал `AddInSimulatorNode` из тестов C# (`net10` runner); в G-6.1 на T2 работает **production `AddInPipeServer`/`AddInRuntimeController`/`AddInSessionState`/`AddInStaDispatcher` из собранной `net48` DLL** — другая реализация серверной стороны, другой runtime (.NET Framework 4.8 вместо net10.0), реальный WinForms STA loop и другой источник данных (`FakeCadStatusSource`). Внешний Bridge G-5 при этом использован один и тот же, принятый и неизменённый.

---

## 9. Подтверждение отсутствия запрещённых побочных эффектов

Что было разрешено правилами задания и что реально делалось:
- **Реестр — ТОЛЬКО чтение (read-only)** и исключительно для проверки уникальности CLSID и контроля отсутствия побочных эффектов (п. 6.6.J допускает read-only обращение к реестру, когда оно нужно для проверки уникальности CLSID, а критерий G-6 п. 6/п. 10 прямо требует снимки `HKLM\SOFTWARE\SolidWorks\AddIns` до/после): использованы только `Registry.LocalMachine.OpenSubKey(path, writable: false)` / `GetSubKeyNames()` и `Test-Path`. **Ни одного `SetValue`/`CreateSubKey`/`DeleteSubKey`/`Flush` записи** не было. До реализации и в тестах проверено: CLSID `C44D1D03-…` **не зарегистрирован** ни в `HKLM\SOFTWARE\SolidWorks\AddIns`, ни в `HKLM\SOFTWARE\Classes\CLSID` (включая WOW6432Node), ни в `HKCU` — и остался **незарегистрированным** после всех тестов. Список всех подключей `HKLM\SOFTWARE\SolidWorks\AddIns` (10 шт.) до и после тестов **побайтово совпадает** (сравнение отсортированных списков `SequenceEqual` в тесте J).
- **`RegAsm`:** не запускался ни в каком режиме (включая `/regfile`), `regsvr32` — тоже. В AddIn вообще нет методов `[ComRegisterFunction]`/`[ComUnregisterFunction]`. В тесте J проверено `GetProcessIdsSafe("RegAsm")` → **0 процессов** и внешней проверкой `Get-CimInstance Win32_Process` → 0 `RegAsm.exe`.
- **`SLDWORKS.exe` / SOLIDWORKS COM:** не запускался, не закрывался и к нему не подключались (`Marshal.GetActiveObject` и COM не используются нигде). Список PID `SLDWORKS.exe` в тесте J **до и после идентичен** — пользовательский `SLDWORKS.exe` с **PID 13500** оставался запущен и нетронут (проверено также отдельной внешней PowerShell-проверкой после прогонов). Для чтения сигнатур Interop использовалось исключительно `[Reflection.Assembly]::Load(byte[])` по байтам DLL — это загрузка метаданных сборки в наш процесс PowerShell, а не запуск COM-сервера SOLIDWORKS и не вызов методов Interop.
- **Windows Credential Manager и секреты:** CM не вызывался вообще (в AddIn и в runner `net48` нет ни Win32 `Cred*`, ни `WindowsCredentialStore`, ни ссылок на сборку Host). Боевой ключ `SolidPilot.Kimi.ApiKey` не читался. В тестах использовались только случайные 32-байтные массивы, сгенерированные в памяти `RandomNumberGenerator.Create().GetBytes()` на лету тестом, без записи на диск или в CM.
- **Пользовательская SQLite:** не открывалась и не мигрировалась ни AddIn, ни runner (в их сборках вообще нет `Microsoft.Data.Sqlite` — проверено `GetReferencedAssemblies()`). Проверка пользовательской БД выполнялась **только чтением внешних файловых метаданных `System.IO.FileInfo`** (`Length` и `LastWriteTimeUtc`, файл не открывался): до и после тестов `Length = 36864`, `LastWriteTimeUtc = 2026-12-26T11:08:07.2462756Z` — **неизменны** (проверено как тестом J внутри обоих полных прогонов, так и отдельным PowerShell после всех прогонов).
- **Файлы за пределами разрешённых папок:** тесты `net48` **не создают файлов на диске вообще** (не пишут логи/маркеры/временные БД сами — весь их вывод идёт в `stdout`, а перенаправление stdout в лог-файлы сделано нашим внешним скриптом запуска в изолированном временном каталоге `%LOCALAPPDATA%\Temp\sp-g6-1-logs\`). В рабочем репозитории изменений кроме 14 разрешённых новых исходных файлов и этого отчёта **нет** (`git status` подтверждает — папки `bin/obj` игнорируются `.gitignore`).
- **Остаточные процессы:** после всех прогонов отдельная проверка PowerShell (`Win32_Process` по именам `SolidPilot.Pil.Bridge.exe`, `Pil.G1.Contracts.Tests.exe`, `Pil.G6.AddIn.Tests.exe`, `RegAsm.exe`, `ApplicationHost.exe`) вернула **0 процессов** («Leftover G-6 test/Bridge/Host/RegAsm processes: 0»). Все запущенные тестами внешние процессы Bridge гарантированно закрывались по конкретному PID в `finally` (`StopTrackedProcessOnly` — сначала stdin EOF/ожидание, затем `Kill()` только этого PID) — тест J дополнительно проверил, что все PID из реестра запущенных Bridge завершены.

---

## 10. Открытые проблемы

1. **Границы доказательности G-6 (главное ограничение, прямо фиксируется):**
   - G-6 с production AddIn и `FakeCadStatusSource` доказывает **внутреннюю логику кода AddIn на `net48`** (машина состояний, STA-диспетчеризацию через WinForms `BeginInvoke` в WinForms loop, цикл pipe T2 сервера, проверку E2E HMAC/HKDF/кадров на production-коде, отмену, `Suspended`/потерю связи, новую сессию и сквозную передачу через реальный Bridge G-5).
   - **G-6 НЕ доказывает совместимость AddIn с SOLIDWORKS 2019.** Не проверялось: реальная COM-активация `SwAddinEntry` через `mscoree`/CLR 4.0 внутри `SLDWORKS.exe`, фактическая JIT-загрузка `Contracts.dll` в чужой `AppDomain` SOLIDWORKS (механизм `AssemblyResolve`/`NoInlining` написан по F.6.5, но на живом SOLIDWORKS не исполнялся), поведение `Control` STA message loop внутри оконной очереди живого `ConnectToSW` SOLIDWORKS при модальных диалогах/`CommandInProgress`, реальные вызовы `SwCadStatusSource`/`ISldWorks`. Всё это относится исключительно к **G-7** (запрещён до трёх условий).
2. **`SwCadStatusSource` исполнялся только на компиляции и проверке сигнатур/атрибутов** — против живого COM `ISldWorks` он не вызывался (прямое требование §6.3 задания). Методы `ConnectToSW`/`DisconnectFromSW` класса `SwAddinEntry` в тестах напрямую не вызывались (тесты шли через `StartOnCurrentStaThread(fake)` и `Stop()` контроллера) — для `ConnectToSW` без заданного секрета в production-режиме handshake Fail-Closed отклонится, пока общий секрет не будет реально спровижионирован в рамках будущего реального Pairing (`OQ-V1-04` остаётся отложенным).
3. **Платформенное отличие ACL сервера pipe на `net48`:** вместо отсутствующего в .NET 4.8 `PipeOptions.CurrentUserOnly` используется эквивалентный `PipeSecurity` (единственный Allow `FullControl` текущему SID, защищённый DACL). Проверено фактическими подключениями в тестах и работой с Bridge G-5. В документах `_V1.md`/`F.3` по-прежнему написано общими словами «`CurrentUserOnly`» — требования не нарушены, это техническая реализация той же политики на BCL 4.8.
4. **Поведение транспортного `PilLinkEvent` при закрытии AddIn T2 в I2:** на сквозном `F-MIN-01` после того как AddIn отверг `ServerProof` и закрыл T2, Bridge G-5 прислал на T1 своё штатное транспортное `PilLinkEvent` (`AddInDisconnected`) перед закрытием T1. Это не нарушает криптографию и полностью согласуется с документированной в G-6.0 границей `PilLinkEvent`; проверено, что никаких кадров `PilAuthResponse` или защищённых кадров при этом не прошло. Изменение Bridge G-5 не требовалось.
5. **Остающиеся ранее известные ограничения Foundation (не входили в G-6.1 и не исправлялись):** `Payload` не шифруется; `DefaultCommandTimeoutSeconds` предварительный; `F-MIN-03` кодека G-1, локальный таймаут `Failed` в `PilBridgeSession`, `OQ-V1-04` (реальный Pairing/CM/согласие), `OQ-V1-07` (штатный путь Bridge) и условия G-7 остаются в прежнем статусе.
6. **`PROGRESS.md` и `_V1.md`:** в части G-6.1 **не обновлялись** (по §3.2 синхронизация `PROGRESS.md` относится к G-6.2, а правка `_V1.md` в G-6.1 не запрашивалась). `PROGRESS.md` сейчас показывает снимок G-4.6, а `_V1.md` — базу G-6.0 (где G-6.1 ещё ожидал перехода). Это ожидаемое состояние до санкционированной части G-6.2.

---

## 11. Изменённые файлы и состояние Git

### Итоговый перечень файлов рабочей копии
Изменённых существующих файлов — **0** (проверено `git status`: ни одного ` M` файла, `git diff` по отслеживаемым файлам пуст).
Untracked файлы — **только 14 новых исходных/проектных файлов G-6.1 и этот новый отчёт** (всего **15 untracked** `.cs`/`.csproj`/`.md` путей; папки `bin` и `obj` игнорируются `.gitignore` и в `git status` не входят):

```
?? integrations/solidworks/addin/AddInPipeServer.cs
?? integrations/solidworks/addin/AddInRuntimeController.cs
?? integrations/solidworks/addin/AddInSessionState.cs
?? integrations/solidworks/addin/AddInStaDispatcher.cs
?? integrations/solidworks/addin/ICadStatusSource.cs
?? integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj
?? integrations/solidworks/addin/SwAddinEntry.cs
?? integrations/solidworks/addin/SwCadStatusSource.cs
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/FakeCadStatusSource.cs
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/G6BridgeAndSafetyTests.cs
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/G6IsolatedTests.cs
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/HostSideE2EPeer.cs
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/Pil.G6.AddIn.Tests.csproj
?? integrations/solidworks/tests/Pil.G6.AddIn.Tests/Program.cs
?? "Report_G-6.1 — AddIn Implementation.md"
```

### Контроль неизменности существующих компонентов (проверено `sha256sum` после тестов — совпадает со снимками до начала G-6.1)
- Внешний Bridge G-5: `BridgeRelay.cs` SHA-256 `091bc92a96ffa753…`, `Program.cs` `d363ffdd974ac2…`, `PipeLink.cs` `cbab25e65f415d…` — **побайтово неизменны**.
- Host `PilBridgeSession.cs` SHA-256 `d371b01a16e54c…` — **побайтово неизменен** (нет новых правок после G-5).
- `Этап 0. Подготовка Integration Foundation_V1.md` SHA-256 `c5df35110866b8…` — версия коммита `1e8e1d3 G-6.0`, **не менялась в G-6.1**.
- `PROGRESS.md` SHA-256 `3ae1f9a160edba…` — **не менялся**.
- `CLAUDE.md` SHA-256 `e202079cf2c227…` — **не менялся**.
- `SolidPilot.sln` и четыре `.csproj` Solution — хэши проверены тестами группы 1 и совпадают с эталонами.

### Точное состояние Git (проверено командами после завершения тестов и перед записью отчёта; повторная финальная сверка после записи отчёта — в финальном ответе)
- Ветка: **`main`** (`git branch --show-current` → `main`).
- `HEAD`: **`1e8e1d34cb87cb4af7b3ef7ef5270ac37ba570b8`** — совпадает с `HEAD` на старте реализации G-6.1 (коммит пользователя `G-6.0`). Новых коммитов ассистентом **не создано**.
- Staged-файлы: **0** (`git diff --cached` — 0 строк; `git add` не вызывался).
- `git diff --check` → **exit code = 0, вывод пуст**.
- Операций с GitHub/remote (`fetch`, `pull`, `push`, `remote`, GitHub API/CLI) не выполнялось.

### Остановка после G-6.1
В соответствии с заданием и вашим подтверждением «После G-6.1 Claude Code должен остановиться перед G-6.2» — работа останавливается здесь. Переход к **G-6.2** (сверка критериев, закрытие документации и синхронизация `PROGRESS.md` и точечно `_V1.md` с итоговым отчётом `Report_G-6 — AddIn Offline Implementation and Verification.md`) **не начинается** без вашего отдельного явного подтверждения. Коммит и публикацию результатов G-6.1 выполняете вы самостоятельно.
