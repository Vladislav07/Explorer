# SolidPilot — Deployment Package: структура и запуск UI / Host

Небольшой операционный документ по использованию пакета, подготавливаемого скриптом `scripts/New-SolidPilotDeploymentPackage.ps1` (стадия P-4.2 / уточнение документации P-4.2.1).
Поведение кода при написании этого документа сверено по фактическим исходникам `src/SolidPilot.UI/Ipc/HostProcessManager.cs` и `src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs` — ни один из этих файлов не менялся.

## 1. Структура подготовленного пакета

Стандартный каталог пакета по умолчанию после запуска скрипта из корня репозитория:
`C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` (или любой другой каталог, куда вы развернули содержимое пакета).

Плоская структура `<PackageRoot>` (состав сверен с фактическим пакетом):

```
<PackageRoot>/
  SolidPilot.UI.exe                       # WPF UI (net48)
  SolidPilot.UI.pdb
  SolidPilot.ApplicationHost.exe          # Application Host (.NET 10, framework-dependent)
  SolidPilot.ApplicationHost.dll
  SolidPilot.ApplicationHost.deps.json
  SolidPilot.ApplicationHost.runtimeconfig.json
  SolidPilot.ApplicationHost.pdb
  SolidPilot.Contracts.dll                # общая сборка Contracts (одна копия, проверенная по SHA-256)
  SolidPilot.Contracts.pdb
  SolidPilot.Core.dll (+ .pdb)
  Microsoft.Data.Sqlite.dll, SQLitePCLRaw.*.dll, runtimes/...   # фактический полный publish output Host
  bridge-publish-manifest.sha256          # manifest с относительными путями и SHA-256 файлов Bridge
  integrations/
    solidworks/
      bridge/
        SolidPilot.Pil.Bridge.exe         # Bridge (.NET 10, framework-dependent, не self-contained)
        SolidPilot.Pil.Bridge.dll
        SolidPilot.Pil.Bridge.runtimeconfig.json
        SolidPilot.Pil.Bridge.deps.json
        SolidPilot.Contracts.dll
        SolidPilot.Contracts.pdb
        SolidPilot.Pil.Bridge.pdb
```

- Расположение UI: `<PackageRoot>\SolidPilot.UI.exe`.
- Расположение ApplicationHost: `<PackageRoot>\SolidPilot.ApplicationHost.exe` (в корне пакета, рядом с `SolidPilot.UI.exe`).
- Расположение Bridge: `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe`.
- Пакет не содержит runtime .NET: и Host, и Bridge публикуются в режиме framework-dependent `net10.0`, поэтому на машине должна быть установлена среда выполнения **.NET 10 Runtime (`Microsoft.NETCore.App` 10.x)**.
- Пакет не выполняет регистрацию SOLIDWORKS AddIn и не устанавливает службы или переменные окружения автоматически.

## 2. Как фактически устроен поиск ApplicationHost в существующем коде UI

Согласно `HostProcessManager.ResolveHostExecutablePath()` (`HostProcessManager.cs:750–790`) и запуску `StartHostAsync` (`:236–297`):

1. **Приоритет 1 — переменная окружения `SOLIDPILOT_HOST_EXE`:**
   - Если `Environment.GetEnvironmentVariable("SOLIDPILOT_HOST_EXE")` задана (непустая строка), UI проверяет `File.Exists(overridePath)`.
   - Если файл существует — Host берётся строго отсюда (`Path.GetFullPath(overridePath)`). Fallback на дерево `src/...` в этом случае **не выполняется**.
   - Если переменная задана, но указанный exe **не существует** — сразу выбрасывается `FileNotFoundException` с текстом `Host не найден по SOLIDPILOT_HOST_EXE.` (UI не пытается молча переключиться на другой Host).
2. **Приоритет 2 — существующий fallback (без переменной окружения):**
   - Берётся базовый каталог самого процесса UI `AppDomain.CurrentDomain.BaseDirectory` (папка, где лежит запущенный `SolidPilot.UI.exe`, независимо от текущего рабочего каталога).
   - Выбирается предпочтительная конфигурация: `"Release"`, если путь `BaseDirectory` содержит `\Release\` (без учёта регистра), иначе `"Debug"`; вторая конфигурация проверяется как запасная.
   - Начиная с `BaseDirectory` и поднимаясь вверх по **всем родительским каталогам** до корня диска, проверяются пути:
     - `<каталог>\src\SolidPilot.ApplicationHost\bin\<config>\net10.0\SolidPilot.ApplicationHost.exe`
     - `<каталог>\src\SolidPilot.ApplicationHost\bin\<otherConfig>\net10.0\SolidPilot.ApplicationHost.exe`
   - Первый найденный файл возвращается как путь к Host.
   - **Этот fallback ориентирован на структуру дерева исходников (`src\SolidPilot.ApplicationHost\bin\...`) и НЕ обеспечивает автоматическое обнаружение Host в плоском deployment package**, где `SolidPilot.ApplicationHost.exe` лежит рядом с `SolidPilot.UI.exe` в корне пакета без подкаталога `src\...`.
   - Дополнительное следствие: если развернуть плоский пакет внутри какой-то папки исходного репозитория, где уже собран dev-вариант `src\SolidPilot.ApplicationHost\bin\...`, fallback без переменной окружения может подхватить **dev-сборку Host из репозитория**, а не Host из пакета. В папке dev-сборки `bin` Host обычно нет комплекта Bridge по штатному относительному пути (см. ниже), и поведение пакета будет непредсказуемым. Поэтому для запуска именно пакета переменная `SOLIDPILOT_HOST_EXE` обязательна к предварительной установке.
3. **Поведение при отсутствии найденного Host:**
   - Если ни переменная, ни fallback не дали существующий `SolidPilot.ApplicationHost.exe`, `ResolveHostExecutablePath()` выбрасывает `FileNotFoundException` (`Не найден исполняемый файл SolidPilot.ApplicationHost.exe. Соберите Solution целиком ...`).
   - Это происходит **до** создания дочернего процесса (до `CreateProcess` и до создания Job Object). Процесс `SolidPilot.ApplicationHost.exe` не создаётся.
   - В WPF UI кнопка `Start Host` и связанные кнопки (`Ping` и др.) перехватывают исключение своими `try/catch`: ошибка пишется в технический журнал окна (`ОШИБКА запуска Host/IPC: ...`), статусы Host/IPC остаются незапущенными/отключёнными, само окно UI не падает и остаётся открытым.
4. **Как стартует Host и как находится Bridge после старта:**
   - `HostProcessManager` запускает найденный exe через `CreateProcess` с командной строкой `"<exePath>" --pipe "<pipeName>"` (`pipeName` в `MainWindow` равен `IpcDefaults.PipeName` — `SolidPilot.ApplicationHost.ipc.v1` — Host стартует с тем же именем pipe, поэтому UI подключается к нему напрямую без ручного указания порта/pipe). Рабочий каталог дочернего процесса устанавливается равным каталогу exe Host (`Path.GetDirectoryName(exePath)`), процесс помещается в Job Object с `KILL_ON_JOB_CLOSE` и наследует окружение процесса UI.
   - Путь к Bridge Host вычисляет сам от каталога собственного exe (`Environment.ProcessPath` через `BridgeProcessController.ResolveStandardBridgeExePathFromProcess()`): `<каталог exe ApplicationHost>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe`, и проверяет 5 обязательных файлов. Так как в пакете `SolidPilot.ApplicationHost.exe` лежит прямо в `<PackageRoot>`, Bridge корректно находится в `<PackageRoot>\integrations\solidworks\bridge\` (независимо от текущего рабочего каталога, откуда стартовали). Изменения/автоперезапуска Bridge в этом пакете не вводится: если пакет Bridge неполон или Bridge не поднялся, Host продолжает работать (AI Chat доступен), интеграция остаётся `unavailable` до перезапуска Host.

## 3. Обязательная предварительная настройка `SOLIDPILOT_HOST_EXE` для плоского пакета

При запуске UI из плоского package **до запуска `SolidPilot.UI.exe`** задайте переменную окружения `SOLIDPILOT_HOST_EXE` в окружении того процесса PowerShell, из которого будет запускаться UI.

Важные свойства этого способа:
- `$env:SOLIDPILOT_HOST_EXE = ...` изменяет переменную **только в окружении текущего процесса PowerShell** (область действия `Process`). Это **не** постоянная настройка системы или пользователя: методы изменения системных/пользовательских переменных (`[Environment]::SetEnvironmentVariable(..., 'User'/'Machine')`, `setx`, запись реестра) **не вызываются**, постоянные переменные Windows не изменяются.
- `Start-Process ".\SolidPilot.UI.exe"` по умолчанию (без ключа `-UseNewEnvironment`) запускает дочерний процесс с **наследованием окружения** вызывающего процесса PowerShell — дочерний процесс `SolidPilot.UI.exe` получает это значение `SOLIDPILOT_HOST_EXE`. Именно его `Environment.GetEnvironmentVariable("SOLIDPILOT_HOST_EXE")` и читает `HostProcessManager` уже внутри процесса UI.
- Переменная живёт только в окружении данного процесса PowerShell и процессов, которые из него унаследовали окружение. При закрытии этого окна PowerShell изменение в нём исчезает (другие уже открытые программы и новые окна PowerShell не затрагиваются). Для повторного запуска UI из **нового** окна PowerShell команду установки переменной нужно выполнить в нём снова (один раз на сессию PowerShell — при повторных запусках/остановках UI внутри одной и той же сессии переменная уже задана).
- Переменная задаётся **один раз перед первым запуском UI** в пакете; запускать `SolidPilot.ApplicationHost.exe` вручную отдельно не требуется — UI сам стартует этот Host кнопкой `Start Host` и завершает управляемый им Host при закрытии/кнопке `Shutdown Host` по своим штатным правилам.

## 4. Пример штатного запуска из PowerShell

Сначала откройте обычный Windows PowerShell (5.1 или новее) и перейдите в корень развёрнутого пакета (пример ниже — для стандартного пути сборки пакета):

```powershell
# 1. Переходим в каталог пакета (рабочий каталог должен быть корнем пакета для Resolve-Path ".\...")
Set-Location "C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot"

# 2. Задаём переменную окружения ТОЛЬКО в окружении этого процесса PowerShell.
#    UI унаследует её при запуске через Start-Process (без -UseNewEnvironment).
$env:SOLIDPILOT_HOST_EXE = (Resolve-Path ".\SolidPilot.ApplicationHost.exe").Path

# 3. Запускаем UI из пакета. UI найдёт Host по SOLIDPILOT_HOST_EXE; кнопка "Start Host" запустит этот Host.
Start-Process ".\SolidPilot.UI.exe"
```

Проверка корректности примера относительно реального кода:
- После `Set-Location` в корень пакета выражение `(Resolve-Path ".\SolidPilot.ApplicationHost.exe").Path` возвращает полный путь вида `C:\...\SolidPilot\SolidPilot.ApplicationHost.exe` (проверено на реальном собранном пакете, файл существует). Это ровно тот формат абсолютного пути, который проверяет `ResolveHostExecutablePath()` через `File.Exists(overridePath)` и преобразует через `Path.GetFullPath(overridePath)`.
- Если пакет развёрнут в другом месте (например `D:\Apps\SolidPilot`), достаточно подставить в `Set-Location` путь к его корню — дальше строки примера не меняются (пути вычисляются относительно текущего каталога пакета, даже если в пути есть пробелы).
- Эквивалентный вариант без смены рабочего каталога PowerShell (полная ссылка на переменную внутри той же строки, без жёстко вшитого пути):

```powershell
$pkg = "C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot"
$env:SOLIDPILOT_HOST_EXE = (Resolve-Path (Join-Path $pkg "SolidPilot.ApplicationHost.exe")).Path
Start-Process -FilePath (Join-Path $pkg "SolidPilot.UI.exe") -WorkingDirectory $pkg
```

После запуска окна UI нажмите **Start Host** (или сразу **Ping**, который вызывает тот же путь обеспечения подключения): UI запустит `<PackageRoot>\SolidPilot.ApplicationHost.exe` с штатным pipe, подключится к нему, а Host при настроенном и неизменном штатном пути Bridge попробует поднять Bridge из `<PackageRoot>\integrations\solidworks\bridge\` (при его штатной недоступности или сбое AI Chat продолжит работать с диагностикой интеграции).

Проверить, что переменная действительно видна текущему процессу PowerShell (без запуска чего-либо), можно командой:
`$env:SOLIDPILOT_HOST_EXE` — она выводит полный путь к `SolidPilot.ApplicationHost.exe` только внутри этой сессии PowerShell.
