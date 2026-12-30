# Report P-6.0 — Read-Only SOLIDWORKS AddIn Registration Inspection

## 1. Executive Summary

**Главный вывод:** класс `SwAddinEntry` в исходниках и собранном DLL оформлен по требованиям COM AddIn для SOLIDWORKS 2019 (ожидаемый CLSID `C44D1D03-1DD1-4D2B-9C12-495F3E768E68`, ProgID `SolidPilot.SolidWorks.AddIn`, `ISwAddin` с IID `da306a0d-eac5-4406-8610-b1da805d9270`, `[ComVisible(true)]`, `net48`, MSIL/AnyCPU). Однако в проекте **нет законченного исполняемого механизма регистрации AddIn**, и на всех прошлых этапах регистрация запрещалась и не выполнялась. Поэтому строка SolidPilot полностью отсутствует в `Tools → Add-Ins…`.

Ключевые факты:

1. Для появления строки в окне `Tools → Add-Ins…` SOLIDWORKS нужна запись в `HKEY_LOCAL_MACHINE\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` с тремя значениями (`(Default)` DWORD, `Description` String, `Title` String). Это подтверждено официальными документами SW в локальном индексе SWAPI (`Using SwAddin to Create a SOLIDWORKS Addin` и `Distribute SOLIDWORKS Add-in`, раздел «To display your add-in in the SOLIDWORKS Add-ins dialog», шаги 5–14).
2. **Одного `RegAsm` недостаточно для списка Add-Ins:** `SwAddinEntry` не содержит `[ComRegisterFunction]` / `[ComUnregisterFunction]` (строка `SwAddinEntry.cs:15`, метаданные DLL проверены — 0 совпадений). Поэтому `RegAsm` создаёт только регистрацию COM-класса (`CLSID`, `InprocServer32` и т.д.), но **не создаёт** ключ SOLIDWORKS `AddIns`.
3. Скриптов регистрации, `.reg`-файлов или installer в репозитории нет: из всех `.ps1`/`.cmd`/`.bat` существует только `scripts/New-SolidPilotDeploymentPackage.ps1` (подготовка пакета Host+Bridge, без регистрации AddIn).
4. **Deployment package не содержит AddIn:** в `artifacts/package/SolidPilot` нет ни `SolidPilot.Pil.SolidWorksAddIn.dll`, ни папки `addin` (`integrations/solidworks/` содержит только `bridge`). Это соответствует прежнему объёму задачи P-4.2 (Host + Bridge), но делает пакет непригодным как источник файлов для установки AddIn без дополнительной подготовки.
5. **Живая разрядность и платформа совместимы:** работающий `SLDWORKS.exe` (PID 15972, версия `27.5.1.0004`, путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`) — 64-битный PE `0x8664` (AMD64); AddIn DLL и `Contracts.dll` — MSIL (`CorFlags = 0x1`, `32bitrequired = False`, строка CLR `v4.0.30319`, `TargetFramework` `.NETFramework,Version=v4.8`); .NET Framework 4.8 (`mscorlib.dll` `4.8.9310.0`) и `netstandard` facade в GAC (`4.8.9037.0`) присутствуют. Для регистрации нужен **`RegAsm.exe` из `Framework64\v4.0.30319`** (не 32-битный и не `regsvr32`).
6. **Текущее состояние реестра рабочей машины в P-6.0 не читалось (запрещено §2)** — поэтому фактическое наличие/отсутствие ключей реестра прямо сейчас классифицируется как `NOT VERIFIED`. При этом исторически зафиксировано (`Report_G-6.1` строки 50–51, 232), что при старте G-6.1 CLSID не существовал ни в `HKLM\SOFTWARE\Classes\CLSID`, ни в `AddIns`, и никакие последующие этапы регистрацию не выполняли; проверка теста J в P-5 подтверждала лишь неизменность ключа до/после тестов (проверка `before == after`, а не обязательное отсутствие ключа — это отмечено в отчёте отдельно).
7. **Перезагрузка Windows не требуется.** Для надёжного обнаружения новой надстройки и вызова `ConnectToSW` штатно требуется закрытие и повторный запуск процесса SOLIDWORKS пользователем (официальный документ: при старте SOLIDWORKS проверяет реестр AddIns). Перечитывает ли уже запущенная сессия ветку `AddIns` только при открытии диалога `Tools → Add-Ins…` — по документации не подтверждено (`NOT VERIFIED`).
8. Для P-6.1 подготовлена последовательность **без изменения кода AddIn**: копирование согласованной пары DLL (`AddIn.dll` и собранный рядом с ним `Contracts.dll` из одной сборки `bin/Release/net48` — **не** `Contracts.dll` из пакета Host, хэши различаются) в постоянный каталог → 64-битный `RegAsm /codebase` → создание ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{CLSID}` с `Default = 0` (не авто-загружать при старте по умолчанию) и `Title`/`Description` → read-only проверка `reg query` → сохранение документов и штатное закрытие/запуск SOLIDWORKS самим пользователем → проверка строки в `Tools → Add-Ins…`.

---

## 2. Исходное состояние и ограничения проверки

- **Ветка и HEAD на старте и на момент написания отчёта:** ветка `main`, `HEAD = aafad22d05fa652278ff8425ebe623f85616821e` (`aafad22 Report_P-5`, коммит пользователя). Родительские релевантные коммиты: `3b87e33 report_P-4.2.1`, `2d467f7 Report_P-4.2`, `e6cce46 P-4.1.1`, `09946d5 P-4.1`.
- **Git-дерево на старте:** `git status --short --untracked-files=all` — **0 строк (полностью чисто)**. Перед написанием отчёта повторно проверено — `0` строк, `HEAD` не менялся. Коммитов, push, merge, remote операций не выполнялось.
- **Фактический процесс SOLIDWORKS на момент проверки:**
  - `Get-Process -Name SLDWORKS` (только чтение списка процессов): **PID 15972**, путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`, StartTime `2026-12-30T16:43:59.6063105+03:00`. (Заметим: в прежнем P-5 процесс имел PID 13500 — то есть между задачами пользователь перезапускал SOLIDWORKS самостоятельно; ассистент процесс не трогал.)
  - `FileVersionInfo` файла `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe`: `FileVersion = 27.5.1.0004`, `ProductVersion = 27.5.1.0004` (SOLIDWORKS 2019 SP5 линейка `27.5.1`, совпадает с целевой из `_V1.md`).
  - Статический PE-заголовок `SLDWORKS.exe`: `Machine = 0x8664`, `OptionalHeader Magic = 0x20b` (PE32+) — **64-битный исполняемый файл**.
  - Снимок загруженных модулей процесса (read-only `Process.Modules`): всего 552 модуля, модулей с именами `*SolidPilot*` или `*SolidWorksAddIn*` в процессе — **0** (AddIn сейчас не загружен в процесс; DLL AddIn сейчас не блокируется этим процессом).
- **Что строго НЕ выполнялось (соблюдение §2):**
  - Не читался реестр рабочей машины — ни через `reg query`, ни через `Microsoft.Win32.Registry`, ни через `Get-ItemProperty` реестра. (Не запускался `Pil.G6.AddIn.Tests.exe`, потому что его `CaptureSafetyBaselines` на старте читает `Registry.LocalMachine.OpenSubKey(...)` — чтение реестра запрещено §2 P-6.0.) Также не вызывался `vswhere` (может читать реестр).
  - Не запускались `RegAsm` (включая любые флаги) и `regsvr32`, не создавались `.reg` файлы для импорта.
  - Не вызывался COM (`GetTypeFromProgID`, `GetActiveObject`, `Marshal.CreateInstance`, CoCreateInstance не выполнялись). Для чтения `AssemblyName.FullName` использован только статический `[Reflection.AssemblyName]::GetAssemblyName(path)` — чтение метаданных без загрузки кода в CLR; список `GetReferencedAssemblies()` читался через `ReflectionOnlyLoadFrom` в отдельном дочернем процессе PowerShell (код AddIn не исполнялся, временный скрипт удалён сразу).
  - Не обращались к Credential Manager, не выполняли Pairing/provisioning, не открывали production SQLite DB, не меняли файлы `artifacts/package/...`, не меняли исходники, `.csproj`, `.sln`, скрипты или конфигурации.
  - Сборку в P-6.0 не запускали за ненадобностью: проверено по времени изменения, что существующий DLL собран новее всех исходников (`AddIn.dll` собран `2026-12-30T12:12:35` при новейшем исходнике AddIn `2026-12-30T10:21:27`; рядом лежащий `Contracts.dll` собран `2026-12-30T12:12:28` при новейшем исходнике `Contracts` `2026-12-30T10:19:41`). Новая сборка не меняла исходники и тоже не потребовалась.

**Ограничение:** всё, что требует чтения реестра (текущая регистрация CLSID, наличие ключей SOLIDWORKS `AddIns` или `AddInsStartup`, настройки WOW6432Node, значения у существующих AddIns) в P-6.0 помечено `NOT VERIFIED`. Для проверки на рабочей машине приведены точные read-only команды (разделы 8 и 10), которые пользователь или следующий этап выполнит только с отдельного разрешения.

---

## 3. Фактическая архитектура регистрации AddIn

### 3.1. Какой механизм предусмотрен проектом

- **Код и проект:** класс `SwAddinEntry` (`integrations/solidworks/addin/SwAddinEntry.cs`) — обычный managed COM-visible класс с атрибутом `[Guid(...)]` и `[ProgId(...)]`, **без** `[ComRegisterFunction]` и `[ComUnregisterFunction]` (строка 15 комментария прямо фиксирует: `Contains NO [ComRegisterFunction]/[ComUnregisterFunction]`). Все остальные классы сборки имеют `ComVisible(false)` по сборочному атрибуту.
- **Документированный путь в `_V1.md` (F.6.4, строки 907–926):**
  - Запуск пользователем вручную 64-битного `RegAsm.exe` от администратора (UAC): `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe /codebase "C:\...\SolidPilot.Pil.SolidWorksAddIn.dll"` (без `/tlb` — интерфейс `ISwAddin` принадлежит типлибу `swpublished` SOLIDWORKS; вопрос `/tlb` оставлен документом как «открытый до живой проверки», хотя для `ISwAddin` не нужен).
  - Запись ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{<CLSID в фигурных скобках>}` со значениями `(Default)` (`DWORD` `0` на первичной установке — чтобы не грузить автоматически и не мешать существующим AddIn), `Title` (`REG_SZ` = `"SolidPilot Integration"`), `Description` (`REG_SZ` = `"SolidPilot local integration foundation (SOLIDWORKS 2019)"`).
  - Как этот ключ должен создаваться: `_V1.md` строка 918 предлагала *один из двух вариантов* — либо реализовать `[ComRegisterFunction]`/`[ComUnregisterFunction]` в `SwAddinEntry` (чтобы `RegAsm` писал ветку сам), либо писать ключ отдельными командами `.ps1` с предварительными проверками.
- **Что фактически реализовано в коде/скриптах:** **ни один из двух вариантов не реализован.** В `SwAddinEntry` нет `ComRegisterFunction` (сознательное решение G-6.1 — `Report_G-6.1` строка 57: «в AddIn физически отсутствует код записи реестра, поэтому запуск `RegAsm` … исключён»), а скрипта `.ps1`/`.cmd` регистрации нет. Единственный скрипт репозитория — `scripts/New-SolidPilotDeploymentPackage.ps1` — упоминает только Host, UI и Bridge (проверено по коду скрипта — ни AddIn, ни реестра в нём нет).
- **Вывод по §3.2 («существует ли законченная и воспроизводимая процедура»):** **нет.** Есть нормативное *описание* шагов в `_V1.md` F.6.4, но нет ни готового скрипта регистрации/деинсталляции, ни registration attributes, ни MSI/installer. Поэтому даже при внешнем запуске `RegAsm` без дополнительного шага записи в `HKLM\SOFTWARE\SOLIDWORKS\AddIns` AddIn не попадёт в список `Tools → Add-Ins…`.

### 3.2. Разграничение четырёх этапов (§3.2 задания)

| Этап | Что означает | Какие записи/действия нужны | Чем обеспечивается в проекте сейчас | Доказательство другого этапа? |
|---|---|---|---|---|
| **1. Регистрация COM-класса** | Windows/CLR знают, как создать COM-объект по CLSID через `mscoree.dll` | В 64-битном представлении `Classes\CLSID` (`HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}`): подключ `InprocServer32` со значением по умолчанию (`mscoree.dll`), `Assembly` (`REG_SZ` = `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`), `Class` (`REG_SZ` = `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`), `RuntimeVersion` (`REG_SZ` = `v4.0.30319`), `CodeBase` (абсолютный путь/URI к DLL при `/codebase`), `ThreadingModel` (стандартно `Both` для `RegAsm` — проверить фактически в P-6.1), `ProgID` = `SolidPilot.SolidWorks.AddIn` и обратная связь `HKLM\SOFTWARE\Classes\SolidPilot.SolidWorks.AddIn` (`CLSID`) | Штатный инструмент есть на машине: `Framework64\v4.0.30319\RegAsm.exe` (`FileVersion 4.8.9037.0`). **Но он не запускался проектом** | Наличие COM CLSID **не доказывает** появление строки в `Tools → Add-Ins…` и не доказывает успешную активацию |
| **2. Регистрация AddIn в SOLIDWORKS** | SOLIDWORKS видит AddIn как доступную надстройку и выводит её в список `Tools → Add-Ins…` | Ключ `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` и три значения по `Distribute SOLIDWORKS Add-in` (шаги 5–14): `(Default)` (`New > DWORD Value` → имя `(Default)`) = `0` или `1`; `Description` (`New > String Value`) = текст описания; `Title` (`New > String Value`) = `"SolidPilot Integration"` (или согласованное имя из `_V1.md`) | **Не реализовано и не выполнялось проектом:** ни скрипта, ни `ComRegisterFunction`, ни installer | Один этот ключ без рабочего COM CLSID даст строку в списке, но загрузка при включении завершится ошибкой активации COM (см. этап 4) |
| **3. Настройка автоматической загрузки** | Будет ли AddIn автоматически подниматься при старте SOLIDWORKS (чекбокс «Start Up» в Add-In Manager) | В `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{CLSID}` значение `(Default)` (`DWORD`) — по `Using SwAddin`: `1` включает AddIn в менеджере Add-ins, чтобы он загружался при старте SOLIDWORKS, `0` — нет. `_V1.md:915` предписывает **`0` при первичной установке**. Ключ `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}` в локальном репозитории (`.md`/`.cs`/`.txt`) **не упоминается ни разу** (0 совпадений по Grep) и в прочитанной официальной странице `Using SwAddin` напрямую не описан — его точная схема значений на SW2019 SP5 не подтверждена документально | `Default = 0` запланирован документом, фактически не записан. Вмешательство в HKCU не требуется для штатного включения: пользователь ставит флажок сам в Add-In Manager, SOLIDWORKS хранит пользовательское состояние (официальный `Using SwAddin`: состояние включённости сохраняется между перезапусками) | Наличие `Default`/`AddInsStartup` не доказывает загрузку объекта в текущей сессии |
| **4. Фактическая загрузка AddIn процессом SOLIDWORKS** | `SLDWORKS.exe` создал COM-экземпляр, вызвал `ConnectToSW`, AddIn отработал внутри процесса | Официальная последовательность (`Using SwAddin` — «What does the SOLIDWORKS software do?»): SOLIDWORKS при старте проверяет реестр → создаёт объект по CLSID через COM (`InprocServer32` `mscoree.dll` поднимает CLR `v4.0.30319`, читает `Assembly`/`Class`/`CodeBase`) → делает `QueryInterface` на интерфейс `ISwAddin` (`IID da306a0d-eac5-4406-8610-b1da805d9270`) → вызывает `ISwAddin::ConnectToSW(ThisSW, Cookie)`. При выключении AddIn или закрытии SOLIDWORKS вызывается `DisconnectFromSW()` | В коде `ConnectToSW` есть и возвращает `bool` (`SwAddinEntry.cs:27–31`); в живом SOLIDWORKS ни разу не вызывался (`Report_G-6.1` строка 247; `Process.Modules` сейчас подтвердил — DLL в процессе не загружена) | Появление строки в `Tools → Add-Ins…` **не доказывает** успешный вызов `ConnectToSW` (он может вернуть `false` — тогда SOLIDWORKS не держит AddIn активным) |

### 3.3. Что происходит внутри кода при фактической загрузке (`ConnectToSW`) — важно для планирования рисков P-6.1
По фактическому коду `SwAddinEntry.cs:27–76` при вызове `ConnectToSW` в живом процессе:
1. Регистрируется `AssemblyResolve` (`AddInRuntimeController.EnsureAssemblyResolveRegistered`) и вызывается `[MethodImpl(MethodImplOptions.NoInlining)] ConnectCore` — защита от JIT-разрешения `Contracts.dll` до установки обработчика (F.6.5).
2. `ConnectCore` выполняет **Identity bootstrap через Credential Manager**: создаёт `WindowsCredentialBackend`, `AddInCredentialIdentityStore` и `AddInCredentialSecretStore` и вызывает `AddInIdentityBootstrap.ResolveSync(...)`. При первом запуске (записи `SolidPilot.Pil.AddIn.AdapterIdentity.v1` ещё нет) **произойдёт реальная запись 36-байтного GUID в Windows Credential Manager** и чтение таргета секрета `SolidPilot.Pil.AddIn.Adapter.<AdapterId>` (проверка статуса `Found`/`NotFound`/`Unavailable`/`Invalid`). Ключ KIMI и Host-запись секрета не затрагиваются, но **это реальная запись в боевой CM** при первом живом старте AddIn.
3. Если identity или статус секрета не прошли проверку Fail-Closed (`Unavailable`/`Invalid` CM) — `ConnectCore` возвращает `false`, AddIn не грузится. Если проверки прошли — создаётся контроллер с постоянным `AdapterId`, подключается `UseSecretStore`, на STA запускаются `AddInStaDispatcher` и **T2 pipe server** (`SolidPilot.Pil.SwAddIn`), и если секрета ещё нет (`NotFound`) — стартует ограниченный фоновый **candidate mode** к pipe `SolidPilot.Pil.PairingCandidates.v1` (если Host запущен).
4. Возврат `true` из `ConnectToSW` означает лишь, что AddIn подключился к сессии SW; статус `Ready` для CAD-операций достигается только после **Pairing через UI** (с явным подтверждением пользователя) и последующего D.1.6 handshake. Само появление и включение в `Tools → Add-Ins…` Pairing не запускает автоматически.

---

## 4. Анализ COM-класса и CLSID

Проверено по исходнику `SwAddinEntry.cs` и статическим чтением собранного `SolidPilot.Pil.SolidWorksAddIn.dll` (PE/CorFlags/строки метаданных и `AssemblyName.GetAssemblyName` — без выполнения кода):

- **CLSID:** `[Guid("C44D1D03-1DD1-4D2B-9C12-495F3E768E68")]` (`SwAddinEntry.cs:19`). Строка `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` присутствует в метаданных скомпилированного DLL (`True`). Строка чужого шаблонного `5E5C75C4` в DLL — `False` (отсутствует). Ожидаемый CLSID из задания совпадает точно.
- **ProgID:** `[ProgId("SolidPilot.SolidWorks.AddIn")]` (`SwAddinEntry.cs:20`) — строка есть и в DLL. `RegAsm` создаёт связку `HKLM\SOFTWARE\Classes\SolidPilot.SolidWorks.AddIn` → `CLSID` и `ProgID` в ключе CLSID (проверить фактически после будущей регистрации).
- **Интерфейс `ISwAddin`:** класс `public sealed class SwAddinEntry : ISwAddin` (`:22`), `ISwAddin` встроен в сборку (`<EmbedInteropTypes>true</EmbedInteropTypes>` в `SolidPilot.Pil.SolidWorksAddIn.csproj`, ссылки только на `sldworks` и `swpublished` с `Private=false`, без `swconst`). IID `ISwAddin` = `da306a0d-eac5-4406-8610-b1da805d9270` (проверено ранее по метаданным Interop `27.5.1.4` и закреплено в тестах — `Report_G-6.1` строки 54, 86, константа `IswAddinGuidLower` в тестах). Официальная последовательность SOLIDWORKS делает `QueryInterface` по этому `ISwAddin` — по IID (независимо от embedded-размещения типа).
- **Методы и сигнатуры:** `public bool ConnectToSW(object ThisSW, int Cookie)` и `public bool DisconnectFromSW()` — совпадают с официальной документацией SWAPI `ISwAddin.ConnectToSW` / `ISwAddin.DisconnectFromSW` (`System.object`, `System.int` → `bool` и `()` → `bool`; `Availability: SOLIDWORKS 2001Plus FCS, Revision 10.0` — полностью применимо к SW2019). Реализация: `ConnectToSW` сначала вызывает `EnsureAssemblyResolveRegistered()` и затем `NoInlining ConnectCore`; `DisconnectCore` вызывает `Stop()` у контроллера и обнуляет ссылку, возвращая `true`.
  - **Замечание по `ConnectToSW` с точки зрения живого UI (не блокер регистрации):** AddIn добавляет в UI SOLIDWORKS никаких меню/тулбаров сам (официальная документация `ConnectToSW` говорит «add all required items to UI (например, menus and toolbars)» — *можно* добавлять по необходимости; для существования в `Tools → Add-Ins…` меню не требуется). Сам AddIn в `ConnectCore` создаёт `AddInStaDispatcher` и `AddInPipeServer` на текущем STA-потоке SOLIDWORKS. Как поведёт себя STA message loop/dispatcher в живом оконном цикле SW и не займёт ли UI поток — вживую не проверялось (`NOT VERIFIED`).
- **COM-visible настройки:** на классе `[ComVisible(true)]`, на сборке явный `[assembly: System.Runtime.InteropServices.ComVisible(false)]` (`SwAddinEntry.cs:7,18`). Это важно, потому что в G-6.1 автогенерация `ComVisible` из свойства `.csproj` не сработала, и атрибут вписан явно в C# (`Report_G-6.1` строка 151). Официальный документ SW `ComVisibleAttribute in VB.NET and C# Macros and Add-ins` прямо требует `ComVisibleAttribute` на классе, реализующем `ISwAddin`. Публичный дополнительный геттер `LastIdentityBootstrapErrorCode` при `ClassInterfaceType.None` нового COM-класса не создаёт и COM-активацию не ломает (COM виден один класс `SwAddinEntry`).
- **Co-creatable класс:** `public sealed`, явных конструкторов нет — компилятор даёт `public` конструктор без параметров. Подходит для `CoCreateInstance` через `mscoree.dll`.
- **Атрибуты регистрации COM:** `[ComRegisterFunction]` и `[ComUnregisterFunction]` **отсутствуют** в исходнике и в байтах метаданных скомпилированной DLL (строки `ComRegisterFunction` и `ComUnregisterFunction` в DLL отсутствуют). Это ключевой факт для механизма регистрации (см. раздел 3.1).
- **TargetFramework и разрядность:** `.csproj` — `<TargetFramework>net48</TargetFramework>`, явного `PlatformTarget` нет → `AnyCPU` (MSIL). Статический разбор PE: `Machine = 0x14c` (стандартный заголовок для IL-образа AnyCPU), `OptionalHeader = 0x10b`, **`CorFlags = 0x1` (`ILONLY = 1`, `32BITREQUIRED = 0`, `32BITPREFERRED = 0`)**, версия метаданных `v4.0.30319`, атрибут в метаданных `.NETFramework,Version=v4.8`. `ProcessorArchitecture` сборки по `AssemblyName.GetAssemblyName` = `MSIL`, FullName = `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`. При загрузке в 64-битный `SLDWORKS.exe` такая сборка загружается как **64-битная** в CLR v4.
- **Версии инструментов и .NET на диске (без реестра):**
  - `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe` существует (`FileVersion 4.8.9037.0`); 32-битный `Framework\v4.0.30319\RegAsm.exe` тоже существует (для нашей задачи **не использовать**).
  - `Framework64\v4.0.30319\mscorlib.dll` — `FileVersion 4.8.9310.0` (CLR .NET Framework 4.8); `System.Runtime.Serialization.dll` — `4.8.9241.0`; `System.Windows.Forms.dll` в `Framework64` присутствует.
- **Зависимости AddIn DLL (по `GetReferencedAssemblies()` через reflection-only чтение):**
  - `mscorlib, Version=4.0.0.0`, `System, Version=4.0.0.0`, `System.Core, Version=4.0.0.0`, `System.Windows.Forms, Version=4.0.0.0` — системные сборки .NET Framework 4.8, все присутствуют на диске.
  - `SolidPilot.Contracts, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` — **единственная собственная DLL-зависимость**. Её фасад `netstandard.dll` (версия сборки `2.0.0.0`) на этой машине найден в **GAC**: `C:\Windows\Microsoft.NET\assembly\GAC_MSIL\netstandard\v4.0_2.0.0.0__cc7b13ffcd2ddd51\netstandard.dll` (`FileVersion 4.8.9037.0`). При этом путь `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\Facades\netstandard.dll` и сама папка `Framework64\v4.0.30319\Facades`, упоминавшаяся в `_V1.md:931`, на диске **не существуют** — документация указала неактуальный путь, но сама среда .NET 4.8 `netstandard` предоставляет (через GAC). Рядом с AddIn `SolidPilot.Contracts.dll` всё равно должен лежать — `AssemblyResolve` в `AddInRuntimeController` ищет именно `SolidPilot.Contracts.dll` в папке расположения AddIn DLL.
  - В папке `integrations/solidworks/addin/bin/Release/net48/` лежат ровно 4 файла: `SolidPilot.Pil.SolidWorksAddIn.dll`, `SolidPilot.Contracts.dll` и их `.pdb`. Интеропы SW (`SolidWorks.Interop.sldworks.dll`, `swpublished.dll`) там не нужны — типы встроены (`EmbedInteropTypes=true`), что подтверждено и составом папки, и тестом G-6.
  - Сборка не ссылается на `Microsoft.Data.Sqlite`, `System.Text.Json` или NuGet-пакеты (`Contracts` собран без `PackageReference`). Дополнительных нативных DLL рядом с AddIn не требуется.

---

## 5. Анализ deployment package

### Фактическое содержимое пакета
- Пакет на диске: `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` (45 файлов).
- Поиск по всему `artifacts\package` файлов/папок с именами `*AddIn*` или `*Addins*` вернул **0 элементов**.
- Внутри пакета `integrations\solidworks\` существует **только** подкаталог `bridge` (полный Bridge publish output — 7 файлов, включая 5 обязательных). Подкаталога `integrations\solidworks\addin` нет.
- В корне пакета лежат `SolidPilot.UI.exe`, `SolidPilot.ApplicationHost.exe` и их библиотеки (`SolidPilot.Contracts.dll`, `SolidPilot.Core.dll`, SQLite DLL и `runtimes/...`). Сборки AddIn среди них нет.

### Сравнение зависимостей и хэшей файлов
| Файл | SHA-256 | Комментарий |
|---|---|---|
| `integrations/solidworks/addin/bin/Release/net48/SolidPilot.Pil.SolidWorksAddIn.dll` | `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710` | Сборка от 30.12 12:12:35, новее всех исходников AddIn; содержит CLSID/ProgID/`net48`/корректный CorFlags |
| `integrations/solidworks/addin/bin/Release/net48/SolidPilot.Contracts.dll` | `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` | Собрана той же сборкой проекта AddIn через `ProjectReference` (`Version=1.0.0.0`) |
| `artifacts/package/SolidPilot/SolidPilot.Contracts.dll` (из пакета Host/UI) | `2e52a98bd0c98f91f32035a80938a7f888b0874469243f89d33a7ebf6876f981` | Другой хэш файла (собрана отдельным прогоном `dotnet publish` Host), при совпадающем `Version=1.0.0.0` |

**Выводы по §3.3:**
1. **Сборки AddIn в deployment package нет**, необходимой пары DLL для AddIn в пакете тоже нет. Для регистрации AddIn пакет в текущем виде файлы не поставляет — их надо брать из сборки AddIn (`integrations/solidworks/addin/bin/Release/net48/`).
2. **Не смешивать источники `Contracts.dll`:** брать `Contracts.dll` нужно из той же папки `integrations/solidworks/addin/bin/Release/net48/`, что и `AddIn.dll` (собраны одной командой сборки), а не из пакета Host — файлы имеют разные SHA-256 и разный MVID, хотя версия сборки одинаковая. Держать их в одной папке в постоянном каталоге обязательно, чтобы сработал `AssemblyResolve` (F.6.5) и ранний резолв ссылок.
3. **Путь сборки и предполагаемый путь регистрации:**
   - Существующий путь сборки AddIn — `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll`.
   - Фиксированного «предполагаемого пути регистрации» в скриптах проекта **нет** (регистрационного скрипта не существует). В нормативном `_V1.md` F.6.3/ F.6.4 предлагается постоянный каталог развёртывания вне `bin`/`obj`, например `C:\Program Files\SolidPilot\Integration\` (или согласованный пользователем путь), и регистрация по абсолютному пути через `/codebase`, а не из временной `bin\Release` (потому что `CodeBase` в `InprocServer32` хранит путь и при очистке `bin` надстройка потеряется).
   - Если регистрировать напрямую из текущего пути `bin\Release\net48`, команда пути совпадает с файлом, но `Report_G-6.1` и `_V1.md` предупреждают о риске перезаписи/очистки папки при пересборке и о риске недостоверной `Assembly.Location` при загрузке. Поэтому для P-6.1 корректнее предварительно скопировать пару DLL в постоянный каталог и регистрировать **оттуда**.
4. **Граница между четырьмя понятиями:**
   - *Публикация Bridge* (`integrations/solidworks/bridge/` в пакете) — только положила файлы внешнего .NET 10 процесса в подкаталог Host. Она **не запускает и не регистрирует** AddIn и вообще проходит отдельно от него (Bridge — внешний процесс, не DLL внутри SOLIDWORKS).
   - *Размещение AddIn* — наличие физических файлов `AddIn.dll` + `Contracts.dll` в постоянном каталоге на диске. Не создаёт ни одного ключа реестра.
   - *COM-регистрация AddIn* — записи `CLSID`/`InprocServer32` (этап 1) + записи SOLIDWORKS `AddIns` (этап 2). Без них SOLIDWORKS о файлах не знает.
   - *Загрузка AddIn SOLIDWORKS* — создание COM-объекта и вызов `ConnectToSW` внутри процесса `SLDWORKS.exe` (этап 4). Происходит только при старте (или включении в Add-In Manager — см. раздел 9), если этап 1 и этап 2 корректны.
   - Успешная публикация Bridge в `artifacts/package` **не является доказательством ни размещения AddIn, ни его COM-регистрации, ни загрузки SOLIDWORKS**.
5. **Предполагает ли текущий package stage регистрацию AddIn, которая не реализована:** **нет**. Скрипт P-4.2 явно упаковывает только Host/UI/Bridge и нигде не вызывает `RegAsm` и не пишет реестр. Рассинхрон возникает не внутри скрипта, а на более высоком уровне ожиданий: пакет никогда не проектировался как установщик AddIn, поэтому **наличие пакета нельзя трактовать как готовность AddIn к появлению в SOLIDWORKS**.

---

## 6. Совместимость с SOLIDWORKS 2019

Проверки не сводятся к «проект собрался» — ниже проверены PE-флаги, версии файлов на диске, CLR runtime и официальные требования SOLIDWORKS:

- **64-битный хост и 64-битная регистрация реестра:**
  - `SLDWORKS.exe` имеет PE `Machine = 0x8664` (`AMD64`, PE32+) — процесс 64-битный.
  - `SLDWORKS.exe` находится в `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\` (64-битная папка Program Files, не `Program Files (x86)`).
  - Все COM-вызовы активации из 64-битного процесса идут по **64-битному представлению** реестра (`HKCR` = объединённое `HKLM\SOFTWARE\Classes` 64-битного представления, без WOW6432Node перенаправления в `Classes\CLSID` — для COM LocalServer32/InprocServer32 на 64-битной Windows действует перенаправление `HKLM\SOFTWARE\Classes\CLSID` в `WOW6432Node\Classes\CLSID` **только для 32-битных** клиентов). Поэтому запуск **`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe`** (64-битный процесс) записывает CLSID в 64-битное представление, видимое `SLDWORKS.exe`.
  - Запуск 32-битного `Framework\v4.0.30319\RegAsm.exe` записал бы CLSID в `WOW6432Node\Classes\CLSID` и `AddIns` в WOW64-представление (`HKLM\SOFTWARE\WOW6432Node\SolidWorks\AddIns` — по историческому чтению `_V1.md:162` такой ветки на машине нет и x64 SW её не ищет), и 64-битный SOLIDWORKS AddIn бы **не увидел**. Это критичное правило для P-6.1.
  - Аналогично ключ `HKLM\SOFTWARE\SOLIDWORKS\AddIns\...` следует писать из 64-битного процесса (64-битный PowerShell `powershell.exe` либо 64-битный `reg.exe` из `C:\Windows\System32\reg.exe`, либо явный флаг `/reg:64` у `reg.exe` — использование `C:\Windows\System32\reg.exe` и проверка через него исключают WOW6432Node редирект!).
- **Нужен ли `regsvr32`:** **нет.** По официальному `Using SwAddin`: `regsvr32.exe` предназначен для unmanaged C++ и managed C++/CLI; для **C#/VB.NET** указан **`RegAsm.exe`**. У нашей managed DLL `regsvr32` не нашёл бы точку входа `DllRegisterServer` или упал бы — вводить `regsvr32` в P-6.1 нельзя.
- **Платформа AddIn и .NET Framework:** AddIn собран под `net48` (`v4.0.30319`, `TargetFramework .NETFramework,Version=v4.8`, `CorFlags ILONLY` без `32BITREQUIRED`) — загружается 64-битным CLR v4 внутри SW2019. На машине `Framework64\v4.0.30319\mscorlib.dll` имеет версию `4.8.9310.0` (ветка .NET Framework 4.8.1 по строке `NET481REL1`), значит CLR v4.8.x на машине присутствует (без чтения реестра NDP).
- **.NET Standard 2.0 зависимость (`Contracts`):** `netstandard` `2.0.0.0` присутствует в GAC MSIL (`4.8.9037.0`). `Contracts` не требует внешних NuGet DLL (`System.Memory`/`System.Buffers` не используются). Собственный `AssemblyResolve` (`AddInRuntimeController.cs:97–117`) загружает `SolidPilot.Contracts.dll` по пути папки AddIn DLL через `Assembly.LoadFrom`. Замечание: на `CodeBase`-загрузке через `RegAsm /codebase` `Assembly.Location` в .NET Framework LoadFrom-контексте возвращает путь к файлу по `CodeBase` (при отключённой теневой копии по умолчанию) — но реальное значение `Assembly.Location` внутри процесса SW2019 после загрузки через COM `/codebase` в живой среде не проверялось (`NOT VERIFIED` до живого прогона; это отдельный риск времени выполнения, а не блокер появления строки в `Tools → Add-Ins…`).
- **COM interop и QI `ISwAddin`:** интерфейс `ISwAddin` имеет `IID = da306a0d-eac5-4406-8610-b1da805d9270`, использует Automation-совместимые параметры (`object` Dispatch + `int` + `bool`); официальная документация требует `QueryInterface` на `SwAddin` — класс реализует этот интерфейс и имеет `[ComVisible(true)]`. Внешний `SolidWorks.Interop.swpublished.dll` для AddIn не нужен благодаря embedded-типу (в .NET COM-interop embedded тип с тем же IID матчится при QI — проверено в тесте метаданных G-6; живая активация через `CoCreateInstance` + `QueryInterface` в SW2019 `NOT VERIFIED` до живого стенда).
- **Нужен ли `/tlb`:** `ISwAddin` описан в типлибе SOLIDWORKS (`swpublished`), а не в нашей сборке; наш AddIn не предоставляет наружу собственных новых Automation-интерфейсов (кроме методов `ISwAddin`). Как указано в `_V1.md:912`, штатная команда — `/codebase` **без `/tlb`**. Добавление `/tlb` в P-6.1 не требуется (не запрашивать лишнюю генерацию и запись typelib в реестр).
- **Документация HKLM vs WOW6432Node:** историческое чтение в `_V1.md:162` и `921` зафиксировало, что существующие AddIn записаны в `HKLM\SOFTWARE\SolidWorks\AddIns` (10 шт.), а `WOW6432Node\SolidWorks\AddIns` и `HKCU\SOFTWARE\SolidWorks\AddIns` на момент того чтения не существовали. Сегодняшнее состояние реестра не перепроверялось (`NOT VERIFIED` по запрету §2).

---

## 7. Диагностическая матрица

Определения результата по §5 задания:
- `PASS` — подтверждено исходным кодом, официальной документацией или прямым чтением статических файлов/метаданных диска (без реестра).
- `FAIL` — обнаружено несоответствие ожидаемому для указанной проверки состоянию.
- `NOT VERIFIED` — невозможно подтвердить без чтения рабочей машины (в частности реестра), живого SOLIDWORKS или дополнительных действий.

Каждая строка имеет ровно 5 колонок задания; символы `/` использованы внутри ячеек вместо `|`.

| # | Проверка | Ожидаемое состояние | Найденное состояние | Результат |
|---|---|---|---|---|
| 1 | Фактический CLSID в коде совпадает с ожидаемым `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` | `C44D1D03-1DD1-4D2B-9C12-495F3E768E68` | `[Guid("C44D1D03-1DD1-4D2B-9C12-495F3E768E68")]` в `SwAddinEntry.cs:19` и строка присутствует в DLL; чужого `5E5C75C4` нет | PASS |
| 2 | ProgID и согласованность с CLSID | Явный ProgID, подлежащий регистрации `RegAsm` совместно с CLSID | `[ProgId("SolidPilot.SolidWorks.AddIn")]` (`SwAddinEntry.cs:20`), строка есть в метаданных DLL | PASS |
| 3 | Реализация `ISwAddin` и точка COM входа | Co-creatable класс реализует `ISwAddin` (IID `da306a0d-eac5-4406-8610-b1da805d9270`) | `public sealed class SwAddinEntry : ISwAddin`, embedded interop (`EmbedInteropTypes=true`), интерфейс из `swpublished` | PASS |
| 4 | Сигнатуры и делегирование `ConnectToSW` / `DisconnectFromSW` | `bool ConnectToSW(object, int)` и `bool DisconnectFromSW()` | Методы с точными сигнатурами (`SwAddinEntry.cs:27–39`), делегируют в `ConnectCore`/`DisconnectCore` (`NoInlining`), строки методов есть в DLL | PASS |
| 5 | COM-visible настройки сборки и класса | Сборка `ComVisible(false)`, входной класс `ComVisible(true)` | `[assembly: ComVisible(false)]` (`:7`) и `[ComVisible(true)]` на классе (`:18`); официальный документ `ComVisibleAttribute...` это требует | PASS |
| 6 | Наличие `[ComRegisterFunction]` / `[ComUnregisterFunction]` | Для автоматической записи ветки SOLIDWORKS через `RegAsm` требуются методы регистрации | Отсутствуют в коде (`:15`) и в байтах DLL (строки отсутствуют) | FAIL |
| 7 | Законченный и воспроизводимый скрипт/механизм регистрации AddIn в проекте | Есть исполняемый скрипт регистрации/деинсталляции, installer или registration-методы | Только `.ps1` упаковки пакета (без реестра и AddIn); скриптов регистрации, `.reg` и installer нет; только текстовое описание `_V1.md` F.6.4 | FAIL |
| 8 | TargetFramework и совместимость CLR с SOLIDWORKS 2019 | `.NET Framework 4.x` (`v4.0.30319`), совместимый с SW2019 CLR v4 | `.csproj` `net48`; DLL содержит `.NETFramework,Version=v4.8` и `v4.0.30319`; на диске `mscorlib.dll` `4.8.9310.0` | PASS |
| 9 | Разрядность AddIn под 64-битный процесс SW2019 | `AnyCPU`/MSIL (`ILONLY`, без `32BITREQUIRED`), загрузка как 64-bit в 64-bit SW | AddIn DLL и `Contracts.dll`: `CorFlags = 0x1`, `32bitrequired = False`, `ProcessorArchitecture = MSIL`; `SLDWORKS.exe` — PE `0x8664` (x64) | PASS |
| 10 | Существование 64-битного `RegAsm.exe` правильной версии на машине | `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe` доступен | Файл существует, `FileVersion 4.8.9037.0` (прочитано через файловые метаданные) | PASS |
| 11 | Подходящий механизм COM-регистрации (RegAsm, не regsvr32, без обязательного `/tlb`) | Для C# AddIn официально предписан `RegAsm.exe` | Официальный `Using SwAddin` указывает `RegAsm.exe` для C#/VB.NET; `/codebase` без `/tlb` указан в `_V1.md:912` | PASS |
| 12 | Наличие `netstandard` фасада для загрузки `Contracts.dll` (`netstandard2.0`) | Фасад `netstandard` `2.0.0.0` доступен CLR .NET 4.8 | Файл есть в GAC на диске: `C:\Windows\Microsoft.NET\assembly\GAC_MSIL\netstandard\v4.0_2.0.0.0__cc7b13ffcd2ddd51\netstandard.dll` (`4.8.9037.0`) | PASS |
| 13 | Совпадение пути фасада из `_V1.md:931` с реальным путём на диске | Указанный в документе `Framework64\v4.0.30319\Facades\netstandard.dll` существует | Папки `Framework64\v4.0.30319\Facades` на диске нет (файл лежит в GAC_MSIL, см. #12) — расхождение пути в тексте документа, не отсутствие фасада | FAIL |
| 14 | Достаточность системных ссылок и отсутствие внешних NuGet/Interop DLL зависимостей у AddIn | Ссылки только на BCL .NET Framework и `Contracts` | `GetReferencedAssemblies()` (reflection-only): `mscorlib`, `System`, `System.Core`, `System.Windows.Forms` (все в Framework64 на диске) и `SolidPilot.Contracts`; SQLite/Interop DLL в папке AddIn не нужны и не лежат | PASS |
| 15 | Собранный AddIn DLL актуален исходникам | DLL скомпилирован из текущих исходников и не старше их | `AddIn.dll` mtime `12:12:35` новее новейшего исходника AddIn (`10:21:27`); SHA-256 `ae7e2f...c710`; рабочее дерево Git чистое | PASS |
| 16 | Package соответствует исходной спецификации P-4.2 (Host output + полный Bridge publish) | В пакете есть `ApplicationHost.exe`, `UI.exe` и `integrations/solidworks/bridge/` с полным Bridge | Все эти файлы и папка `bridge` присутствуют в `artifacts/package/SolidPilot` (45 файлов) | PASS |
| 17 | Package содержит файлы AddIn и его зависимости для регистрации из пакета | `SolidPilot.Pil.SolidWorksAddIn.dll` (и подходящий `Contracts.dll` для AddIn) присутствуют в пакете | Поиск по всему `artifacts/package` дал 0 файлов `*AddIn*`; `integrations/solidworks/` содержит только `bridge` | FAIL |
| 18 | Совпадение пути к AddIn с путём предполагаемой регистрации и отсутствие расхождения с регистрационной документацией | Есть фиксированный/согласованный путь регистрации и файл AddIn в нём находится | Скриптового/фиксированного пути регистрации нет; `_V1.md` предлагает постоянный путь вне `bin`, а DLL сейчас только в `bin/Release/net48` (и нет в пакете). Реальный `CodeBase` в реестре не проверялся | NOT VERIFIED |
| 19 | Статус присутствия ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` сейчас на машине | Для появления строки ключ должен существовать с `(Default)` DWORD, `Title` SZ, `Description` SZ | Не проверялось: чтение реестра в P-6.0 прямо запрещено §2. Исторически в G-6.1 ключа не было (`Report_G-6.1` строка 232); тест J в P-5 проверял только `before == after`, не факт отсутствия ключа | NOT VERIFIED |
| 20 | Статус регистрации COM-класса в 64-битном `HKLM\SOFTWARE\Classes\CLSID\{...}` сейчас | Для загрузки нужны `InprocServer32` (`mscoree.dll`), `Assembly`, `Class`, `RuntimeVersion`, `CodeBase` | Не проверялось из-за запрета чтения реестра. В G-6.1 ключ отсутствовал (`Report_G-6.1:50`), далее `RegAsm` проектом не запускался | NOT VERIFIED |
| 21 | Статус 32-битного представления (`WOW6432Node`) для CLSID / AddIns | Для 64-битного SW2019 записи не должны быть только в WOW6432Node | Не проверялось: чтение реестра запрещено | NOT VERIFIED |
| 22 | Статус и точная схема `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}` | Значение/схема соответствует внутреннему механизму SW2019 | Не встречается ни в коде, ни в `.md`/`.txt` репозитория (0 совпадений Grep), ни в прочитанной официальной теме `Using SwAddin`; чтение реестра запрещено | NOT VERIFIED |
| 23 | Наличие конфликта/чужого владельца CLSID в реестре сейчас | CLSID свободен или принадлежит ранее зарегистрированному SolidPilot | Не проверялось: реестр не читался (в G-6.1 до кода конфликтов не было) | NOT VERIFIED |
| 24 | Документированное требование `Title`/`Description`/`Default` в `HKLM\...\AddIns` для списка Add-Ins | Три значения с корректными типами создают строку в Add-Ins dialog | Подтверждено официальным `Distribute SOLIDWORKS Add-in` («To display your add-in in the SOLIDWORKS Add-ins dialog», шаги 5–14: GUID в `{}`, `DWORD` `(Default)`, `String Value` `Description` и `Title`) и `Using SwAddin` (`Default` = 1/0, `Description`, `Title` в `HKEY_LOCAL_MACHINE\SOFTWARE\SOLIDWORKS\AddIns`) | PASS |
| 25 | Фактическое открытие списка `Tools → Add-Ins…` в уже работающей сессии после внешней регистрации без перезапуска SW | Документ гарантирует перечитывание реестра в уже открытом диалоге без перезапуска | Официальный `Using SwAddin` описывает проверку реестра при **старте** SOLIDWORKS; поведение уже открытой сессии при простом открытии диалога документом не описано | NOT VERIFIED |
| 26 | Фактическая COM-активация `SwAddinEntry` и вызов `ConnectToSW` внутри SW2019 | `CoCreateInstance` → `QueryInterface(ISwAddin)` → `ConnectToSW` возвращает `true` и процесс загружает AddIn | Вживую ни разу не выполнялось (`Report_G-6.1:247`); сейчас `Process.Modules` подтверждает — ни одна DLL SolidPilot в PID 15972 не загружена | NOT VERIFIED |
| 27 | Живая разрядность и версия запущенного процесса SOLIDWORKS | Запущен x64 SOLIDWORKS 2019 линейки `27.5` | Процесс PID 15972 запущен из `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\sldworks.exe`, PE `0x8664`, `FileVersion 27.5.1.0004` | PASS |
| 28 | Поведение живого `ConnectCore` с живым `ThisSW` (`SwCadStatusSource`, STA loop, `Assembly.Location` при `/codebase`) | Стабильный старт на STA без зависания и исключений | Код прочитан, но против живого COM `ISldWorks` не исполнялся (`Report_G-6.1:246–247`) | NOT VERIFIED |
| 29 | Поддержка порядка запуска и регистрации в текущей архитектуре без смены CLSID/исходников | Можно зарегистрировать существующую пару DLL через `RegAsm /codebase` + явную запись ключа `AddIns` без правки кода | Путь совместим с кодом: `RegAsm` создаст этап 1, а явная запись ключа `AddIns` даст этап 2 (ниже план P-6.1) | PASS |
| 30 | Целостность Git и отсутствие побочных изменений от P-6.0 | Ветка `main`, `HEAD` без изменений, исходники не тронуты | Ветка `main`, `HEAD = aafad22d05fa652278ff8425ebe623f85616821e`, `git status` чист (кроме создаваемого отчёта в конце работы) | PASS |

Строки с `FAIL` (пояснение, чтобы не смешивать с ошибками качества COM-кода):
- **#6 и #7 (`FAIL`)** означают отсутствие законченного автоматического механизма регистрации (нет ни registration-атрибутов, ни скрипта) — прямо объясняют, почему `RegAsm` «сам по себе» не завершит регистрацию AddIn в списке SW. Это не ошибка поведения самого `ISwAddin`-класса.
- **#13 (`FAIL`)** — только несоответствие буквального пути в старом тексте `_V1.md` реальному расположению фасада в GAC; наличие самого фасада подтверждено отдельной строкой #12 (`PASS`).
- **#17 (`FAIL`)** — пакет P-4.2 не предназначен для поставки AddIn (поэтому его отсутствие там не нарушает исходный scope P-4.2, строка #16 `PASS`), но для регистрации AddIn прямо «из пакета» файлов недостаточно.


**Сводка по матрице (проверена автоматическим пересчётом):** всего строк — **30**: **PASS = 17**, **FAIL = 4**, **NOT VERIFIED = 9**.

---

## 8. Подтверждённые и неподтверждённые причины отсутствия AddIn

### 8.1. Подтверждённые причины (доказаны кодом, документацией и фактами диска/процесса — не предположения)
1. **В проекте не существует реализованного механизма, который бы выполнил регистрацию AddIn, и регистрация никогда не входила в выполненный объём работ.** Ни скриптов `.ps1`/`.cmd` для реестра, ни installer, ни `[ComRegisterFunction]` не существует. Нормативный `_V1.md:907` прямо запрещал выполнять регистрацию без отдельного согласования. Ни одна задача G-6…P-5 (включая только что завершённый P-5) регистрацию не проводила — они содержали прямые запреты на запись в реестр и `RegAsm`, а в P-5 группа 7 теста `J` подтвердила, что набор ключей `HKLM\SOFTWARE\SolidWorks\AddIns` и наличие ключа CLSID **не изменились** за прогон тестов. (Оговорка: тест J проверил `before == after`, не равенство `false` в начале — поэтому про неизменность со времён G-6 мы говорим по цепочке отсутствия любых операций записи после G-6.1, где в `Report_G-6.1:50,232` прямо записано отсутствие ключа `False` на момент начала G-6.1. Прямая проверка сегодняшнего реестра в P-6.0 не делалась — см. 8.2.)
2. **Без ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{CLSID}` SOLIDWORKS не покажет AddIn в `Tools → Add-Ins…` — даже при наличии COM-класса.** Это подтверждено официальным разделом «To display your add-in in the SOLIDWORKS Add-ins dialog» в `Distribute SOLIDWORKS Add-in`. Так как в проекте нет ничего, что бы этот ключ создавало (а `RegAsm` без `ComRegisterFunction` этого не делает), **реализованный класс сам по себе в списке появиться не мог**. Даже если бы кто-то внешне запустил только `RegAsm`, строка в списке всё равно осталась бы невидимой до записи ветки `AddIns`.
3. **Сборка AddIn не размещена в deployment package и никуда не устанавливалась.** Файлы AddIn лежат только в папке сборки `integrations/solidworks/addin/bin/Release/net48/`, не в постоянном установочном каталоге и не в пакете. SOLIDWORKS не сканирует произвольные папки `bin` репозитория — он обращается к `CoCreateInstance` по CLSID из реестра.
4. **AddIn в текущий запущенный процесс SOLIDWORKS (PID 15972) не загружался.** Проверено read-only через `Process.Modules`: 552 модуля, 0 модулей SolidPilot. Это согласуется с незарегистрированным/необнаруженным статусом и означает, что пользователь не включал его в сессии, а SOLIDWORKS его не подгружал.

### 8.2. Возможные причины, которые пока не подтверждены (требуют проверки рабочей машины)
Так как чтение реестра в P-6.0 запрещено, следующие варианты остаются **`NOT VERIFIED`** (ни один не утверждается как факт):
1. Пользователь или сторонний инструмент вручную частично регистрировал что-то ранее, и реестр сейчас находится в **частичном состоянии** — например:
   - COM CLSID есть в `HKLM\SOFTWARE\Classes\CLSID`, но ключ `HKLM\SOFTWARE\SOLIDWORKS\AddIns` отсутствует (типичный результат одиночного `RegAsm` без шага SOLIDWORKS);
   - ключ `AddIns` есть, но без значения `Title` или с неправильным GUID в имени подключа (например GUID не в фигурных скобках или шаблонный GUID вместо нашего CLSID);
   - значение `Title`/`(Default)` имеет неверный тип или формат.
2. Регистрация была выполнена **32-битным** `RegAsm` — CLSID лежит в `HKLM\SOFTWARE\WOW6432Node\Classes\CLSID` и невидим для 64-битного `SLDWORKS.exe` (или записан в `HKCU\SOFTWARE\Classes\CLSID`, который SW2019 при `HKLM` схеме не читает — чтение `HKCU\Classes` для нашего CLSID не проверено).
3. В реестре `CodeBase` указывает на старый путь `bin` или на несуществующий файл (не даёт строки в `Add-Ins` при чистом отсутствии ключа `AddIns`, но мешает загрузке).
4. Конфликт пользовательских настроек в `HKCU` (профиль пользователя SW2019 — per-user override по видимости/отключению надстройки). Схема этих ключей в документации репозитория не описана (`NOT VERIFIED`).

### 8.3. Проверки, которые необходимо выполнить на рабочей машине (только в P-6.1 после отдельного разрешения на чтение реестра)
Точные **read-only** команды (ничего не пишут и не меняют; выполняются из обычной или админской консоли — чтение этих веток прав администратора не требует):
```bat
reg query "HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
reg query "HKLM\SOFTWARE\WOW6432Node\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
reg query "HKCU\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
reg query "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
reg query "HKLM\SOFTWARE\WOW6432Node\SolidWorks\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
reg query "HKCU\Software\SolidWorks\AddInsStartup\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}"
reg query "HKLM\SOFTWARE\SolidWorks\AddIns"
```
Дополнительно для согласования точного формата значения `Default` — прочитать одну из существующих работающих записей на этой машине (коды возврата `reg query` = 0 означает «ключ найден», ненулевой = «ключ не найден»):
```bat
reg query "HKLM\SOFTWARE\SolidWorks\AddIns" /s
```
и выборочно один существующий подключ из списка (например из 10 записей, упомянутых ранее в `_V1.md:921`): проверить, записано ли у них значение `(Default)` как `(Значение не задано)`/`По умолчанию` (пустое имя) или как явное имя `(Default)` типа `REG_DWORD`. От этого факта зависит выбор `/ve` или `/v "(Default)"` в команде записи на шаге P-6.1 (см. раздел 10, шаг 4). Пока эта проверка не выполнена, точная форма DWORD-значения классифицируется как `NOT VERIFIED` с учётом двух текстов официальной документации.

---

## 9. Анализ необходимости перезапуска SOLIDWORKS и Windows

Проверка выполнена по официальному тексту SW (`Using SwAddin to Create a SOLIDWORKS Addin`, раздел «What does the SOLIDWORKS software do?») и фактическому состоянию процесса. Текущий процесс `SLDWORKS.exe` (PID 15972) **не закрывался и не перезапускался**.

### Базовая последовательность SOLIDWORKS из официального документа
Цитируемые факты из `Using SwAddin` (локальный индекс SWAPI):
- «When the end-user **starts** the SOLIDWORKS software, it: 1. **Checks the registry for add-ins**. 2. Creates an object associated with the CLSID of the add-in. 3. Performs a QueryInterface on the add-in looking for the SwAddin object. 4. Calls ISwAddin::ConnectToSW…».
- При закрытии SOLIDWORKS или при выключении AddIn в Add-In Manager вызывается `DisconnectFromSW`, после чего объект уничтожается.
- Если пользователь выключает AddIn в Add-In Manager, SOLIDWORKS **не перезагружает** его при следующем старте; если пользователь закрывает SOLIDWORKS с включённым AddIn, SOLIDWORKS загружает его снова при следующем старте.

### Ответы на конкретные вопросы §4

1. **Требуется ли перезапуск SOLIDWORKS после COM-регистрации для обнаружения новой надстройки?**
   - Для **надёжного гарантированного обнаружения и загрузки** новой надстройки — **да, необходимо закрыть и заново запустить процесс SOLIDWORKS (самим пользователем)**. Процесс PID 15972 запустился в `16:43:59` — его штатная проверка реестра на старте уже прошла до регистрации. Официальный документ привязывает шаг «Checks the registry for add-ins» именно к моменту старта SOLIDWORKS.
   - **Тонкость про список `Tools → Add-Ins…` без перезапуска (`NOT VERIFIED`):** диалог `Tools → Add-Ins…` в Windows-приложении может читать список доступных ключей `HKLM\SOFTWARE\SOLIDWORKS\AddIns` заново при каждом открытии окна. В прочитанной официальной документации не сказано, перечитывает ли уже запущенная сессия эту ветку при каждом открытии диалога. Поэтому:
     - сценарий «строка появилась сразу при повторном открытии `Tools → Add-Ins…` в уже запущенном SW» допустим как гипотеза, но не гарантируется (`NOT VERIFIED`);
     - даже если строка появится без перезапуска, включение/загрузка объекта и поведение `Default = 0` в текущей сессии без перезапуска гарантированно документацией не подтверждаются (официальный документ гарантирует поведение именно на цикле старт/стоп или при выключении в менеджере).
   - Поэтому план P-6.1 включает контролируемый перезапуск SOLIDWORKS пользователем — он проверяет и обнаружение в списке, и фактический путь загрузки.
2. **Можно ли выполнить регистрацию без перезагрузки Windows?**
   - **Да, полностью.** Регистрация через 64-битный `RegAsm.exe` и запись ключей реестра вступают в силу немедленно для новых вызовов `CoCreateInstance` и новых процессов — драйверов уровня ядра, системных служб или перехватов загрузчика здесь нет (in-proc COM managed DLL загружается через `mscoree.dll` при создании объекта).
3. **Требуется ли перезагрузка Windows в каких-либо конкретных случаях?**
   - **Для рассматриваемого метода (`RegAsm` + `reg add` в `HKLM\...\AddIns`) — нет.** Перезагрузка Windows не должна предлагаться как стандартный шаг и техническим основанием здесь не имеет.
   - Гипотетические случаи, при которых иногда упоминают перезагрузку Windows, и почему они здесь не применимы:
     - *Блокировка заменяемого файла DLL на диске:* снимается закрытием процесса, держащего DLL (`SLDWORKS.exe` — или другого процесса, в котором она загружена), а не перезагрузкой ОС. Сейчас DLL в PID 15972 вообще не загружена (`0` модулей SolidPilot — файлы можно копировать в новую постоянную папку без закрытия SW).
     - *Установка через Windows Installer (MSI) с флагом reboot-required (`ERROR_SUCCESS_REBOOT_REQUIRED`) / pending file rename:* у нас нет MSI и не планируется его использование в P-6.1 — только прямой `RegAsm` и явные значения реестра.
     - *Системный pending-reboot после недавних внешних обновлений ОС/драйверов:* общий системный флаг Windows в P-6.0 не проверялся (чтение реестра запрещено — `NOT VERIFIED`), но к регистрации COM-класса и ключа `AddIns` он технического отношения не имеет.
4. **Какие действия можно выполнить без закрытия текущего SOLIDWORKS?**
   - Все read-only проверки файлов, версий, хэшей DLL, метаданных и `reg query` (реестр только чтение при разрешении P-6.1).
   - Создание новой постоянной папки развёртывания и копирование туда пары DLL (так как эти файлы в новом пути ещё ни одним процессом не заняты — проверено `Process.Modules`).
   - Саму регистрацию `RegAsm /codebase` и запись ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{CLSID}` **можно технически выполнить при открытом SOLIDWORKS**, если на эти ключи нет ограничений — они меняют диск/реестр, но не память и не реестр-образ запущенного процесса SW. Однако после этого **не стоит пытаться принудительно «обновить» окно SOLIDWORKS или открывать модальные действия внутри SW до сохранения работы пользователя**; надёжный шаг обнаружения — следующий штатный перезапуск SW пользователем.
5. **Какие действия требуют завершения текущего процесса SOLIDWORKS?**
   - Гарантированное прохождение шага 1 «Checks the registry for add-ins» из официального цикла SOLIDWORKS и старт `ConnectToSW` в чистом контексте процесса.
   - Любые последующие **перезаписи самих зарегистрированных файлов** DLL в постоянной папке (после того как AddIn хотя бы раз загрузился в SOLIDWORKS, Windows держит файл-образ DLL заблокированным до выгрузки процесса — замена файла потребует закрытия SW).
6. **Риск потери несохранённых пользовательских данных при перезапуске:**
   - При перезапуске SOLIDWORKS **есть риск потери несохранённых изменений** в открытых деталях/сборках/чертежах, если процесс закрывать принудительно (`taskkill`, `Process.Kill`) или закрывать без сохранения документов.
   - Как исключить риск: закрытие выполняет **только сам пользователь** штатным способом (`File → Exit` / Alt+F4), сам сохраняет или осознанно отклоняет свои документы, дожидается полного завершения процесса (проверка `Get-Process` — исчезновения PID 15972) и сам запускает SOLIDWORKS заново. Ассистент не должен ни убивать процесс, ни посылать команды закрытия окон, ни пытаться сохранить пользовательские CAD-документы через API.

---

## 10. Предлагаемая последовательность P-6.1

Это **план для следующего этапа P-6.1 — ни один из шагов ниже в P-6.0 не выполнялся**. План спроектирован **без изменения исходного кода AddIn, без изменения CLSID и без изменения deployment package**, без `regsvr32`, без `/tlb` и **без перезагрузки Windows**. Каждый шаг выполняется только при явном разрешении пользователя на соответствующие действия.

Исходные пути и константы для плана (проверены на диске в P-6.0):
- Папка сборки AddIn: `C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48`
- `AddIn.dll`: `SolidPilot.Pil.SolidWorksAddIn.dll` (SHA-256 `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710`, FullName `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`)
- Собранная вместе с ней `Contracts.dll`: `SolidPilot.Contracts.dll` из **той же папки** `bin\Release\net48` (SHA-256 `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6`)
- Постоянный каталог развёртывания (предложение по `_V1.md` F.6.3): `C:\Program Files\SolidPilot\Integration\` (или иной постоянный каталог, явно согласованный пользователем — но тогда тот же путь используется во всех шагах и в `CodeBase`)
- CLSID: `{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}`
- ProgID: `SolidPilot.SolidWorks.AddIn`
- Класс: `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`
- Ключ 64-битного `RegAsm`: `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe` (или при вызове из 64-битного `cmd`/PowerShell `C:\Windows\System32\reg.exe` для реестра, исключающий WOW64-редирект; дополнительно можно передавать `/reg:64` у `reg.exe` — см. уточнение ниже)

### Шаг 0 — Отдельное разрешение и read-only сверка текущего реестра (до любой записи)
- **Назначение:** подтвердить или опровергнуть фактическое состояние реестра (`NOT VERIFIED` в P-6.0), убедиться в отсутствии чужого владельца нашего CLSID, снять точный формат значения `Default` у существующих AddIn на этой машине и проверить наличие ветки `HKCU\...\AddInsStartup`.
- **Инструмент/команды:** `C:\Windows\System32\reg.exe query ...` — все read-only команды из раздела 8.3 плюс:
  `C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SOLIDWORKS\AddIns" /s` (вывод всех существующих подключей с их значениями — чтобы увидеть реальный тип и имя значения `Default`/`(Default)` у работающих AddIn SW2019 на этой машине) и `C:\Windows\System32\reg.exe query "HKCU\Software\SolidWorks\AddInsStartup" /s` (если ветка существует — чтобы видеть её реальную схему, ничего в ней не меняя).
- **Требуемые права:** обычный пользователь (чтение HKLM/HKCU), отдельное разрешение пользователя на **чтение** реестра в P-6.1 (в P-6.0 его не было).
- **Ожидаемый результат:** либо все наши ключи отсутствуют (код выхода `reg query` для точечных путей = `1` / «не найден») — чистая первичная установка; либо уже существуют наши прошлые частичные записи (виден их точный состав и `CodeBase`).
- **Способ проверки:** сохранённый вывод `reg query`; сопоставление каждого существующего ключа CLSID с `Assembly` = `SolidPilot.Pil.SolidWorksAddIn, ...` и `Class` = `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`.
- **Условия остановки (STOP):**
  - если `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` уже существует и принадлежит **другой** `Assembly` или **другому** `Class` — немедленно остановиться, не перезаписывать и не удалять (конфликт CLSID), передать отчёт пользователю;
  - если ключ `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-...}` уже существует — не перезаписывать молча, сначала сверить его значения и согласовать с пользователем исправление или отказ.

### Шаг 1 — Сохранение текущего рабочего состояния SOLIDWORKS (до любого последующего закрытия)
- **Назначение:** исключить потерю несохранённых пользовательских CAD-данных.
- **Инструмент/действие:** сам пользователь в запущенном окне SOLIDWORKS сохраняет нужные документы стандартным интерфейсом (`File → Save` / `Save All`), решает, что делать с несохранёнными правками. Никаких закрытий SW на этом шаге пока не требуется — шаги 2–6 выполняются при открытом SW без его перезапуска.
- **Требуемые права:** права обычного пользователя CAD-файлов (выполняет сам пользователь в UI SOLIDWORKS).
- **Ожидаемый результат:** все документы пользователя сохранены; на модальном экране SW нет незавершённых диалогов (как минимум к моменту шага 7 — желательно проверить отсутствие активной команды, `CommandInProgress`).
- **Способ проверки:** пользователь подтверждает сохранность документов (окно SW не содержит незакрытых диалогов сохранения).
- **Условия остановки:** если пользователь ещё работает в документах — отложить закрытие (шаг 7), но файлы/реестр подготовки не трогать силой.

### Шаг 2 — Предварительная проверка файлов и зависимостей AddIn и подготовка постоянного каталога
- **Назначение:** обеспечить стабильный, не удаляемый пересборкой путь DLL (требование `_V1.md` F.6.3 `CodeBase`) с правильной парой зависимостей и без чужих DLL.
- **Инструмент/команды (PowerShell от администратора — папка в `Program Files`):**
  1. Проверить хэши исходных файлов и что они совпадают с записанными в P-6.0 (или пересчитать и явно зафиксировать в отчёте P-6.1, если сборка обновлялась):
     `Get-FileHash -Algorithm SHA256 -LiteralPath "C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll", "C:\Users\v.belov\source_work\SwPilot\work\integrations\solidworks\addin\bin\Release\net48\SolidPilot.Contracts.dll"`
  2. Создать постоянный каталог (если его ещё нет) и скопировать **ровно 2 DLL**:
     `New-Item -ItemType Directory -Path "C:\Program Files\SolidPilot\Integration" -Force`
     `Copy-Item -LiteralPath "...\bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll", "...\bin\Release\net48\SolidPilot.Contracts.dll" -Destination "C:\Program Files\SolidPilot\Integration" -Force`
     (Полные пути источников указать явно, без `...`.)
  3. **Не копировать** `SolidWorks.Interop.*.dll` (embedded-типы), не копировать `Contracts.dll` из папки Host/пакета и не брать DLL из `artifacts/package/SolidPilot` (там AddIn вообще нет).
- **Требуемые права:** администратор (UAC) для записи в `C:\Program Files\...`. Альтернатива без записи в `Program Files` — постоянная папка в `%LOCALAPPDATA%\Programs\SolidPilot\Integration\`, но она всё равно не отменяет необходимость прав администратора для шагов 3–4 (`HKLM`), поэтому основной путь — `C:\Program Files\SolidPilot\Integration\`.
- **Ожидаемый результат:** в `C:\Program Files\SolidPilot\Integration\` лежат ровно 2 целевые DLL; их SHA-256 побайтово совпадают с исходными хэшами из `bin\Release\net48`.
- **Способ проверки:** `Get-FileHash` скопированных файлов сравнивается с исходными (`True` по обоим); `Test-Path` обоих файлов = `True`; проверка статических PE-флагов (если сборка менялась) — `ILONLY`, без `32BITREQUIRED`.
- **Последствия / условия остановки:** если в постоянном каталоге уже лежат файлы от прежней установки — проверить их `Get-FileHash` и не перезаписывать молча чужие сборки (сверить пути регистрации по шагу 0). Если копирование вернуло ошибку отказа в доступе или файл занят — остановиться, не продолжать к `RegAsm`.

### Шаг 3 — Регистрация COM-класса через 64-битный `RegAsm.exe` (этап 1 — COM CLSID registration)
- **Назначение:** создать записи `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-...}` (`InprocServer32`, `Assembly`, `Class`, `RuntimeVersion`, `CodeBase`, `ProgID`) в **64-битном** представлении реестра для активации через `mscoree.dll`.
- **Инструмент/команда (в командной строке или PowerShell, запущенных «От имени администратора»):**
  ```
  C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe /codebase "C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll"
  ```
  Без `/tlb` (типлиб `ISwAddin` принадлежит SOLIDWORKS; `/tlb` не нужен по `_V1.md:912`). **Никакого `regsvr32`.** Предупреждение `RegAsm` вида «Registering an unsigned assembly with /codebase can cause your assembly to interfere with other applications...» ожидаемо для неподписанной локальной сборки и не является ошибкой — главное проверить фактический код возврата процесса и записи реестра.
- **Требуемые права:** **администратор (UAC, elevation обязательно)** — запись в `HKLM\SOFTWARE\Classes`. Подтверждение UAC даёт сам пользователь (никакого бесшумного обхода UAC).
- **Ожидаемый результат:** код завершения `RegAsm` = **`0`**, сообщение `RegAsm.exe (Microsoft .NET Framework Assembly Registration Utility, Version 4.8...)` и `Types registered successfully`.
- **Способ проверки (read-only `C:\Windows\System32\reg.exe`):
  ```
  C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /s
  C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\WOW6432Node\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}"
  ```
  Проверить фактические значения:
  - ключ существует в основной 64-битной ветке, в `WOW6432Node` его быть не должно (код выхода запроса `WOW6432Node` = 1 — ключ не найден);
  - `InprocServer32` (значение по умолчанию) = `C:\Windows\System32\mscoree.dll` (64-битная системная папка);
  - значение `Class` = `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`;
  - значение `Assembly` = `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null` (полное имя не должно обрезаться до короткого имени — `RegAsm` пишет полное имя сборки; если записана только короткая форма — проверить, это важный диагностический факт);
  - значение `RuntimeVersion` = `v4.0.30319`;
  - значение `CodeBase` указывает точно на `C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll` (в виде пути или `file:///...` URI — проверить, что путь после нормализации совпадает);
  - наличие `ThreadingModel` (по умолчанию `Both` у `RegAsm` — зафиксировать фактическое) и `ProgID` = `SolidPilot.SolidWorks.AddIn`.
- **Последствия / условия остановки:** `RegAsm` пишет только COM-регистрацию класса — в SOLIDWORKS список `Tools → Add-Ins…` после одного этого шага **всё ещё пуст** (это нормально, не повод повторно запускать `RegAsm` подряд). При ненулевом коде возврата `RegAsm` или отсутствии `InprocServer32`/`Class` — остановиться, проверить архитектуру вызванного `RegAsm` и путь DLL, при ошибке выполнить откат `RegAsm /unregister` (раздел «Откат» ниже) только по согласованию.

### Шаг 4 — Создание записи AddIn в SOLIDWORKS (этап 2 — ключ `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{CLSID}`)
- **Назначение:** сделать надстройку видимой в списке `Tools → Add-Ins…` и задать её название/описание в Add-In Manager.
- **Инструмент/команды (64-битный `C:\Windows\System32\reg.exe`, администратор UAC):**
  - Обязательно перед записью убедиться по шагу 0, что ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` **не было** или он принадлежал SolidPilot (предотвращение перезаписи чужого ключа). При первичной установке подключа не существует, поэтому использовать команды `reg add` **без необходимости флага `/f` перезаписи чужих значений** (при существовании значения сначала показать его пользователю и получить согласие на `/f` — шаг 0 защищает от слепого `/f`).
  - Команды для `Title` и `Description` (типы подтверждены официальным `Distribute SOLIDWORKS Add-in` шагами 9–14):
    ```
    C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v "Title" /t REG_SZ /d "SolidPilot Integration"
    C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v "Description" /t REG_SZ /d "SolidPilot local integration foundation (SOLIDWORKS 2019)"
    ```
  - **Команда для DWORD значения `Default` — по факту формата, установленного в шаге 0 на существующих AddIn этой машины:**
    официальный текст `Distribute SOLIDWORKS Add-in` (шаги 6–8) и `_V1.md:161` называют значение `(Default)` типа `DWORD` — но в реестре это может быть либо пустое имя («значение по умолчанию», параметр `/ve`), либо явное имя `(Default)` (параметр `/v "(Default)"`). В P-6.1 шаге 0 виден точный ответ `reg query` по уже работающим AddIn этой машины:
    - если у существующих AddIn значение `Default` записано **по умолчанию с пустым именем** (`(по умолчанию)` / `REG_DWORD`) → команда с `/ve`:
      ```
      C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /ve /t REG_DWORD /d 0
      ```
    - если у существующих AddIn присутствует **явное именованное значение с именем `(Default)`** → команда с `/v "(Default)"`:
      ```
      C:\Windows\System32\reg.exe add "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /v "(Default)" /t REG_DWORD /d 0
      ```
    Выбор делается строго по read-only свидетельству существующих ключей машины из шага 0, а не наугад. Если в шаге 0 формат существующих AddIn неоднозначен — остановиться и спросить пользователя до записи DWORD. Значение **`0`** (DWORD) — по `_V1.md:915` и `Distribute`: AddIn зарегистрирован и виден в Add-In Manager, но **не включён автоматически при старте**.
- **Требуемые права:** администратор (UAC), запись в `HKLM\SOFTWARE\SOLIDWORKS\AddIns` (ветка в 64-битной системе — вне `WOW6432Node`; использование `C:\Windows\System32\reg.exe` из 64-битного окружения или с флагом `/reg:64` исключает WOW6432Node).
- **Ожидаемый результат:** три команды вернули `Операция успешно завершена` / `The operation completed successfully` (exit code `0` каждой команды).
- **Способ проверки (read-only):**
  `C:\Windows\System32\reg.exe query "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}"`
  Убедиться, что ключ существует в `HKLM\SOFTWARE\SOLIDWORKS\AddIns` (не в `WOW6432Node`), присутствуют все три значения правильных типов и путь/кавычки строк не искажены.
- **Последствия / условия остановки:** никакого рекурсивного удаления и никаких массовых изменений по маске — меняется ровно один конкретный подключ нашего CLSID. При ошибке доступа — остановиться (не пытаться переписать через `HKCU` без согласования — гарантия чтения `HKCU` `AddIns` самим SW2019 не подтверждена, `_V1.md:922`).

### Шаг 5 — Настройка автоматической загрузки (этап 3 — автозагрузка при старте)
- **Назначение:** соблюсти безопасный старт (AddIn не подгружается сам при каждом запуске SW, пока пользователь явно не включит его), не ломая существующие надстройки.
- **Инструмент/действие:** на первичной регистрации настройка задаётся значением DWORD = **`0`** на шаге 4 (по `_V1.md:915` и `Using SwAddin`). **Дополнительно вручную ничего в `HKCU` (в том числе в `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}`) не записывать**, так как схема этой ветки документально не подтверждена (`NOT VERIFIED`) — пользовательская настройка включения штатно сохраняется самим SOLIDWORKS, когда пользователь ставит флажок в окне `Tools → Add-Ins…` (официальная документация `Using SwAddin` подтверждает сохранение пользовательского выбора включённости между стартами).
  - Опционально после шага 0: если read-only запрос `HKCU\Software\SolidWorks\AddInsStartup` покажет реальную внутреннюю схему SW2019 SP5 на этой машине, можно сверить её и привести факт в отчёте P-6.1 — но даже тогда записывать в HKCU для «прописки в списке» не требуется.
- **Требуемые права:** никаких дополнительных прав при выборе `Default = 0` и управлении флажками самим пользователем.
- **Ожидаемый результат:** при повторном запуске SOLIDWORKS (после шагов 7–8) SolidPilot появляется в списке доступных надстроек, но безопасно не стартует молча, пока пользователь явно его не включит (если он включён в `Default`/`Start Up` и активном флажке — см. примечание ниже).
- **Способ проверки:** значение DWORD = `0` видно в `reg query` шага 4; затем визуально в окне Add-In Manager (шаг 9) виден `SolidPilot Integration` с описанием.
- **Последствия / условия остановки и важное уточнение поведения чекбоксов Add-In Manager:** в SOLIDWORKS окне Add-In Manager обычно два столбца флажков (активность в текущей сессии и автозапуск `Start Up`). Сохранение/применение флажков зависит от внутреннего поведения SW2019 в текущей сессии — точная деталь мгновенной активации по флажку в открытой сессии **не подтверждена документом (`NOT VERIFIED`)**. Поэтому для первого чистого теста загрузки самый предсказуемый способ: после перезапуска SW (шаги 7–8, когда строка уже видна в списке) пользователь отмечает нужные флажки в `Tools → Add-Ins…`, нажимает OK и, если AddIn не стал активным сразу, делает ещё один штатный цикл закрытия и запуска SOLIDWORKS с сохранёнными документами. Значение `Default = 1` можно выставить позже отдельной командой `reg add ...` **только если** пользователь явно захочет включить автозагрузку при каждом старте.

### Шаг 6 — Сводная проверка результата регистрации до закрытия SOLIDWORKS
- **Назначение:** убедиться, что оба независимых этапа (COM класс + ключ SOLIDWORKS) выполнены правильно до того, как пользователь потратит цикл перезапуска SOLIDWORKS.
- **Инструмент/команды (read-only):** повторить все `reg query` из шагов 3 и 4 и сравнить с ожидаемыми значениями (список из 8 проверок ниже).
- **Требуемые права:** чтение реестра (обычные права).
- **Ожидаемый результат (8 критериев готовности реестра):**
  1. `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}\InprocServer32` существует, значение по умолчанию = `mscoree.dll` (System32 64-bit).
  2. Там же `Assembly` = полное имя `SolidPilot.Pil.SolidWorksAddIn, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null`.
  3. Там же `Class` = `SolidPilot.Pil.SolidWorksAddIn.SwAddinEntry`.
  4. Там же `RuntimeVersion` = `v4.0.30319`.
  5. Там же `CodeBase` указывает на фактический файл в постоянной папке (файл существует по этому пути — проверить `Test-Path` по распакованному из `CodeBase` пути!).
  6. Ветки `WOW6432Node` для нашего CLSID нет (64-битный SW увидит только 64-битную регистрацию).
  7. `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` существует, `Title` и `Description` — `REG_SZ` с нужными строками.
  8. DWORD-значение `Default` = `0` (`REG_DWORD`), записанное в той форме имени, что и у остальных работающих AddIn на машине. Плюс проверка, что список других подключей `HKLM\SOFTWARE\SOLIDWORKS\AddIns` не уменьшился и их ключи не менялись (сравнить список имён подключей с выводом шага 0).
- **Условие остановки:** если хотя бы один из пунктов 1–7 не выполнен или список чужих AddIn изменился — **не закрывать SOLIDWORKS для теста**, сначала разобрать и исправить расхождение в реестре (или выполнить откат). Это экономит пользователю бессмысленный перезапуск CAD.

### Шаг 7 — Корректное закрытие SOLIDWORKS самим пользователем
- **Назначение:** завершить старый процесс (PID 15972), чтобы новый процесс выполнил штатную проверку реестра AddIns и смог загрузить новую надстройку.
- **Инструмент/действие:** сам пользователь в окне SOLIDWORKS выполняет `File → Exit` (или Alt+F4), отвечает на штатные запросы сохранения документов самостоятельно.
- **Требуемые права:** права пользователя в его сессии.
- **Ожидаемый результат:** процесс `SLDWORKS.exe` (PID 15972) полностью завершился и отсутствует в списке процессов.
- **Способ проверки (read-only):** `Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue` — пустой результат (PID 15972 отсутствует; проверить отсутствие зависших фоновых остатков `SLDWORKS` перед новым запуском).
- **Условия остановки:** **никакого `taskkill`/`Stop-Process -Force`** со стороны скрипта/ассистента. Если процесс завис при закрытии — остановиться и решать вопрос только с согласия пользователя. Повторно запускать SOLIDWORKS можно, только когда старый PID действительно завершён.

### Шаг 8 — Повторный запуск SOLIDWORKS 2019 пользователем
- **Назначение:** новый процесс SOLIDWORKS считает зарегистрированные записи при старте.
- **Инструмент/действие:** пользователь запускает SOLIDWORKS штатным ярлыком (или полный путь `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe` — запуск обычным способом, без повышения прав «От имени администратора», если пользователь работает под стандартной учётной записью: запуск SW от администратора меняет профиль `%LOCALAPPDATA%`/`HKCU` и маскирует реальную среду пользователя). Примечание: `SOLIDPILOT_HOST_EXE` и Host на этом этапе для проверки строки AddIn не требуются — запуск AddIn внутри SW сам по себе работает независимо от Host (candidate mode при отсутствии Host просто ограниченно ретраит в фоне без блокировки UI).
- **Требуемые права:** обычная пользовательская сессия пользователя.
- **Ожидаемый результат:** SOLIDWORKS 2019 загрузился до главного окна без фатальной ошибки.
- **Способ проверки:** наличие нового процесса `SLDWORKS.exe` (новый PID, отличный от 15972) и стабильный старт до главного окна.
- **Последствия / условия остановки:** по умолчанию `Default = 0` не должен ещё автоматически грузить `SwAddinEntry` (он должен только появиться в списке). Если неожиданно AddIn уже стартовал при загрузке SW (например в профиле SW оказалось включённое персональное состояние) — это важный сигнал: немедленно понаблюдать, не завис ли UI SOLIDWORKS, и зафиксировать состояние (включая наличие процессов Host/Bridge и новых записей в CM — последнее проверяется отдельным разрешённым способом).

### Шаг 9 — Проверка появления SolidPilot в `Tools → Add-Ins…` и наблюдение результата
- **Назначение:** подтвердить цель регистрации (строка присутствует в менеджере надстроек) и отдельно — осторожно проверить фактическую загрузку, не смешивая эти два результата.
- **Инструмент/действие:** пользователь в меню SOLIDWORKS открывает **Tools → Add-Ins…** (русский интерфейс при локализации: «Инструменты → Надстройки…»).
- **Требуемые права:** права интерактивного пользователя SW.
- **Ожидаемый результат и критерии:**
  - **Цель уровня регистрации (этап 2 достигнут):** в списке присутствует строка **`SolidPilot Integration`** (описание — текст из `Description`). Это подтверждает корректность ключа `HKLM\SOFTWARE\SOLIDWORKS\AddIns`.
  - **Фактическая загрузка (`ConnectToSW`) — отдельная ступень:** если пользователь включает флажок активации в текущей сессии (и/или Start Up) и подтверждает OK, SOLIDWORKS по документации создаёт COM-объект, делает `QueryInterface` и вызывает `ConnectToSW`.
- **Способ проверки:**
  - для строки в списке — визуальное подтверждение (скриншот окна Add-Ins пользователем по желанию);
  - для фактической загрузки — read-only проверка `Process.Modules` нового PID `SLDWORKS.exe` на наличие модуля `SolidPilot.Pil.SolidWorksAddIn.dll` и, после отдельного разрешения, наблюдение безопасных метаданных (отсутствие падения процесса, чтение `LastIdentityBootstrapErrorCode` доступно только программно — не извне без API, поэтому используем наличие DLL в модулях процесса, поведение UI и события Windows Application log при сбоях — логи событий ОС читаются только с разрешения пользователя; ключ реестра диагностики AddIn состояния SW в HKCU — только если схема подтверждена).
- **Возможные исходы и условия остановки (критично не принять одно за другое):**
  - **Строка есть, но после включения AddIn не активируется / исчезает из активных или SW выдаёт ошибку «Cannot load Add-in»** → этап 1 или этап 4 имеет проблему (например `mscoree` не смог загрузить сборку по `CodeBase` или `Contracts.dll`, несоответствие `Class`/`Assembly`, неверный `RuntimeVersion`, либо `ConnectCore` сам вернул `false` из-за Fail-Closed CM identity или исключения в `SwCadStatusSource`/`StartOnCurrentStaThread`). Остановиться, зафиксировать точное сообщение SW и метаданные файлов/реестра — **не перезаписывать вслепую и не переключать CLSID**.
  - **AddIn загрузился в списке активных (`ConnectToSW` вернул `true`)** → надстройка работает внутри SW, но CAD-операции ещё не `Ready`: она в `Idle`/candidate mode и требует последующего штатного Pairing из UI (отдельный разрешённый этап, с секретами в CM). На этом шаге P-6.1 Pairing **не запускается**, если на то нет отдельного разрешения пользователя.
  - При любой нестабильности окна SOLIDWORKS (зависание UI, падение) — пользователь штатно закрывает SOLIDWORKS (или выключает надстройку флажком в Add-In Manager при следующем старте, если он грузится при старте), выполняется откат/отключение автозагрузки по разделу «Откат».

### Безопасный откат (Rollback) для P-6.1 — только по явному запросу/условию остановки
Выполняется при закрытом SOLIDWORKS (или после отключения автозагрузки и его закрытия), от администратора, без изменения чужих ключей и без удаления секретов CM:
1. Включить `Default` обратно в `0` (если менялся на `1`) либо сразу удалить только наш ключ SOLIDWORKS после фиксации `reg query`:
   `C:\Windows\System32\reg.exe delete "HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}" /f` — удаляет **только** наш конкретный ключ `{C44D1D03-...}` (никаких `delete` по маске или `/va` на родительском `AddIns`).
2. Снять регистрацию COM-класса штатным инструментом 64-битной разрядности:
   `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe /unregister "C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll"` (`exit code = 0`, затем read-only `reg query` подтверждает отсутствие нашего ключа CLSID).
3. Если в ходе живой активации SOLIDWORKS сам писал per-user ключи в `HKCU` — не удалять их вслепую: сначала вывести read-only `reg query` наших ключей и удалять только явно относящиеся к `{C44D1D03-...}` ключи, согласованные с пользователем (и только по отдельному разрешению на запись реестра).
4. Файлы DLL в постоянном каталоге удалять только после закрытия всех процессов, где они могли остаться загружены (и только файлы этой установки); записи в Credential Manager (`SolidPilot.Pil.AddIn.AdapterIdentity.v1` или ключи секретов) **автоматически не удаляются** — по `_V1.md:926` удаление секретов/identity в CM требует отдельного явного решения и разрешения пользователя.
5. Проверка отката: `reg query` наших ключей возвращает «не найден», список остальных подключей `HKLM\SOFTWARE\SOLIDWORKS\AddIns` совпадает с исходным списком из шага 0.

---

## 11. Необходимые разрешения и риски

### 11.1. Какие отдельные разрешения пользователя необходимы перед P-6.1
В P-6.0 ни одно из этих разрешений не получалось и не использовалось. Для следующего этапа их стоит разделять по шагам, чтобы пользователь видел границу каждого действия:

1. **Разрешение на read-only чтение реестра** (`reg query` по конкретным путям `HKLM`/`HKCU` SOLIDWORKS/Classes) — для шага 0 и проверок шагов 3, 4, 6 (без этого невозможно закрыть `NOT VERIFIED` пункты по живой машине и проверить точную форму значения `Default`).
2. **Разрешение на запись в постоянный каталог развёртывания** (создание `C:\Program Files\SolidPilot\Integration\` и копирование туда двух DLL, либо согласование другого конкретного каталога) с подтверждением пользователем UAC при административном PowerShell.
3. **Разрешение на выполнение COM-регистрации (`RegAsm.exe`) с правами администратора (UAC)** — запись `HKLM\SOFTWARE\Classes\CLSID\{C44D1D03-...}` и `ProgID`. UAC-диалог подтверждает сам пользователь; ассистент не обходит UAC.
4. **Разрешение на запись одного конкретного ключа реестра SOLIDWORKS** `HKLM\SOFTWARE\SOLIDWORKS\AddIns\{C44D1D03-1DD1-4D2B-9C12-495F3E768E68}` и его трёх значений (без записи в `HKCU`, без записи в WOW6432Node, без массовых операций по маске). Возможность отката `reg delete` нашего точечного ключа и `RegAsm /unregister` также должна быть заранее оговорена.
5. **Разрешение на фактическую загрузку AddIn в живом SOLIDWORKS и связанную запись в production Credential Manager:**
   - Сам пользователь сохраняет и закрывает SOLIDWORKS и запускает его заново. Без этого шага фактическая загрузка в новом процессе не проверяется.
   - Если пользователь включит надстройку, код `SwAddinEntry.ConnectToSW` при первом запуске **запишет новую запись GUID в Credential Manager** (`SolidPilot.Pil.AddIn.AdapterIdentity.v1`) и прочитает свой таргет секрета. Поэтому живой запуск AddIn (в отличие от проверки строки в списке) требует **явного отдельного разрешения на операции CM для собственной AddIn identity**, а не подразумевается автоматически разрешением на появление строки в списке. Если пользователь хочет проверить **только появление строки в `Tools → Add-Ins…` без активации CM-записи**, то достаточно шагов 1–9 в части `Default = 0` и проверки списка **без включения флажка активации** — при этом тело `ConnectToSW` вообще не выполнится, CM не трогается, и строка в списке проверена без запуска AddIn! Это хороший «безопасный минимум» первого подэтапа.
6. **Pairing, чтение секретов адаптеров/LLM, Host/Bridge и CAD-команды — за пределами минимального P-6.1:** любой Pairing, создание `AdapterSecret`, запуск Host/Bridge или вызовы `ISldWorks` для CAD-операций требуют отдельного разрешения следующего этапа (P-6 Live Stand Acceptance — не входит в P-6.0 и не начинается автоматически после P-6.1).

### 11.2. Основные риски и меры их ограничения
| Риск | Источник / обоснование | Мера ограничения / условие остановки |
|---|---|---|
| Потеря несохранённых изменений в открытых CAD-документах | Перезапуск `SLDWORKS.exe` | Закрывает SW **только сам пользователь** штатно (`File → Exit`), сохраняет документы сам. Запрет `taskkill`/`Stop-Process` от ассистента |
| Удаление или повреждение чужого CLSID / чужих надстроек в реестре | Ошибочный `reg delete` или слепое `/f` по существующему ключу | Шаг 0: чтение до записи; проверка принадлежности `Assembly`/`Class`; удаление только полного точечного ключа `{C44D1D03-...}`; сравнение списка остальных 10 подключей `AddIns` до/после |
| Запись в 32-битное представление реестра вместо 64-битного | Запуск 32-битного `RegAsm` или 32-битного `reg.exe` (WOW6432Node) | Жёстко фиксирован путь `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe` и `C:\Windows\System32\reg.exe` (+ контроль `WOW6432Node` отсутствием ключа на шаге 6) |
| Использование `regsvr32` или `/tlb` вместо `RegAsm /codebase` | Общие шаблоны COM вместо официального `Using SwAddin` | Использовать только `RegAsm.exe /codebase` для C# AddIn (официальная документация SW) |
| Несовпадение пары `AddIn.dll` и `Contracts.dll` / потеря `Contracts.dll` в новом AppDomain | Копирование `Contracts.dll` из Host пакета (другой хэш/MVID) или регистрация из `bin` с последующей пересборкой | Брать обе DLL строго из одной папки `integrations/solidworks/addin/bin/Release/net48`, копировать пару в постоянный каталог, проверять SHA-256 после копирования и проверять путь в `CodeBase` |
| Появление строки в списке принимается за рабочую загрузку AddIn | Строка в `Tools → Add-Ins…` берётся только из `AddIns`-ключа реестра, а `ConnectToSW` может вернуть `false` или упасть | Разделять в отчёте P-6.1 два результата отдельно: «строка в списке» (PASS) и «DLL загружена/`ConnectToSW` отработал» (отдельная проверка через `Process.Modules` / стабильность SW) |
| Непроверенное вживую поведение `SwAddinEntry` внутри реального SW (`SwCadStatusSource`, STA message loop, `Assembly.Location`, первый запуск candidate mode и pipe server T2) | В G-6 тесты шли через `StartOnCurrentStaThread(fake)`, а `ConnectToSW` не вызывался (`Report_G-6.1:246–247`); в P-4.1.1 изменён старт с identity bootstrap | Первый живой тест безопаснее начать с показа строки (`Default=0`, без включения флажка — без запуска `ConnectToSW`), затем включение под наблюдением пользователя, с готовым планом немедленного отката/отключения надстройки |
| Запись новой записи в production Credential Manager при включении надстройки | `AddInIdentityBootstrap` при `NotFound` создаёт запись `SolidPilot.Pil.AddIn.AdapterIdentity.v1` | Не допускать фактического включения AddIn на шаге проверки списка без отдельного явного разрешения на запись CM (или заранее получить это разрешение от пользователя). Ключ KIMI и Host-записи секретов кодом не используются |
| Блокировка файлов при будущем обновлении DLL | `SLDWORKS.exe` удерживает загруженные DLL как память-образы | Закрыть SOLIDWORKS пользователем перед любой заменой зарегистрированных файлов (перезагрузка Windows для этого не нужна) |
| Недоступность `Ready` после загрузки без Pairing | По архитектуре P-1/P-3.1 секрет создаётся только при Pairing с явным согласием пользователя в UI | Заранее ожидать, что после включения AddIn он не будет готов выполнять CAD-команды до отдельного Pairing через UI — это штатное поведение, а не сбой регистрации |

---

## 12. Рекомендованный следующий шаг

**Рекомендуемый следующий шаг — разделённый на две чёткие фазы с разными разрешениями, начиная с чисто read-only сверки реестра (не закрывая SOLIDWORKS и не меняя реестр):**

1. **Фаза 1 (узкое разрешение — только чтение реестра, 2–3 минуты):** пользователь (или ассистент по отдельному явному разрешению на чтение реестра) выполняет **только** команды `reg query` из раздела 8.3 и шага 0 раздела 10 (включая `reg query "HKLM\SOFTWARE\SOLIDWORKS\AddIns" /s` и, если существует, `reg query "HKCU\Software\SolidWorks\AddInsStartup" /s`). SOLIDWORKS (PID 15972) при этом **не закрывается**, ничего не устанавливается и не записывается.
   - Ожидаемый результат фазы 1: мы перестанем полагаться на `NOT VERIFIED` и узнаем фактическое состояние ключей CLSID и `AddIns` (почти наверняка подтвердится отсутствие нашего CLSID по истории проекта — но это будет доказано чтением реестра), форму значения `Default` у существующих 10 надстроек и наличие ветки `AddInsStartup`. Если неожиданно в реестре уже есть частичная чужая/старая регистрация — мы скорректируем команды P-6.1 под факт, не перезаписывая чужое.
2. **Фаза 2 (отдельное разрешение на регистрацию, только после чтения результатов фазы 1):** пользователь выбирает один из двух безопасных вариантов объёма:
   - **Вариант минимального риска (рекомендуется для первого входа P-6.1):** выполнить шаги 2–6 плана P-6.1 (постоянная папка с согласованной парой DLL, 64-битный `RegAsm /codebase` + ключ `AddIns` с `Default = 0`), затем пользователь сохраняет документы, сам перезапускает SOLIDWORKS и проверяет в `Tools → Add-Ins…` наличие строки **`SolidPilot Integration`** **без включения флажка активации**. Это доказывает появление строки и правильность реестра **без запуска `ConnectToSW`, без записи в CM, без Pairing и без риска зависания `ConnectCore` в живом SOLIDWORKS**. Перезагрузка Windows не выполняется. После этого пользователь останавливается и принимает отдельное решение о фактическом включении AddIn.
   - **Вариант полного подъёма AddIn (отдельным решением после проверки строки):** включение флажка пользователем, проверка фактической загрузки через `Process.Modules` и — только после отдельного согласования — Pairing через UI и P-6 Live Stand Acceptance.

**Все эти действия ждут дальнейших указаний пользователя.** Задача P-6.0 на этом завершена: регистрация не выполнялась, SOLIDWORKS не перезапускался и не изменялся, исходники и пакет не изменялись, исправления и этап Live Stand Acceptance не начинались.
