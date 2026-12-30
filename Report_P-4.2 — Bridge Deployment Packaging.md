# Report P-4.2 — Bridge Deployment Packaging

**Дата:** 2026-12-30.
**Рабочий каталог репозитория:** `C:\Users\v.belov\source_work\SwPilot\work`.
**Ветка:** `main`.
**Локальное место пакета:** `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` (папка `artifacts/` находится в `.gitignore`, строка 64 — подтверждено `git check-ignore -v`).

---

## A. Baseline

### Исходный HEAD и состояние Git (зафиксированы до любых изменений)
- Исходный `HEAD`: **`e6cce46d17dd61e83c018ede9b4210159ec1ca90`** (`e6cce46 P-4.1.1`, коммит пользователя; родитель `09946d5 P-4.1`).
- Исходная ветка: `main`.
- Исходный `git status --short`: **пустой вывод (рабочее дерево полностью чистое, untracked-файлов вне игнорируемых не было)**.

### Инструменты
- `dotnet --version`: **`11.0.101`** (путь `C:\Program Files\dotnet\dotnet.exe`); `dotnet --list-sdks` содержит одну версию SDK — `11.0.101 [C:\Program Files\dotnet\sdk]`.
- `dotnet --info` (MSBuild внутри SDK): `18.12.4-1.26569.104+d203efbcc`; runtime identifier машины `win-x64`; `global.json` в репозитории **нет** (`global.json file: Not found`).
- Установленные рантаймы (`dotnet --list-runtimes` / `dotnet --info`): среди прочих `Microsoft.NETCore.App 10.0.16` и `Microsoft.WindowsDesktop.App 10.0.16` — framework-dependent приложения `net10.0` могут исполняться на установленном .NET 10 runtime.
- Visual Studio MSBuild (`C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe -version`): **`18.13.2.60702`**.

### Фактические build/publish mechanisms, обнаруженные при полной локальной разведке (§2)
Проверены все локальные файлы вне `.git`/`bin`/`obj`/`.vs`/`packages` (результаты Python-обхода каталога, а не только Git-tracked списка):
- **`.sln`** — 2 файла: `SolidPilot.sln` (4 основных проекта) и исторический/референсный `_reference/mcp-server-solidworks/execution/solidworks/SolidworksExecution.sln` (не используется).
- **`.csproj`** — 9 файлов:
  - 4 основных Solution: `src/SolidPilot.Contracts/SolidPilot.Contracts.csproj` (`netstandard2.0`), `src/SolidPilot.Core/SolidPilot.Core.csproj` (`net10.0`), `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` (`net10.0` Exe, `Microsoft.Data.Sqlite` 10.0.16, ссылки на `Contracts`/`Core`), `src/SolidPilot.UI/SolidPilot.UI.csproj` (**классический non-SDK WPF проект** `v4.8`, `<LangVersion>7.3`, `<Deterministic>true</Deterministic>`, явный список `<Compile>`, `ProjectReference` только на `Contracts`);
  - внешние вне `.sln`: `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj` (SDK-style `net10.0` Exe, `AssemblyName=SolidPilot.Pil.Bridge`, только `ProjectReference` на `Contracts`, без NuGet), `integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj` и 2 тестовых runner `.csproj` (`Pil.G1.Contracts.Tests`, `Pil.G6.AddIn.Tests`);
  - референсный `_reference/.../SolidworksExecution.csproj` — только референсный код, не затрагивался.
- **`*.pubxml`, `*.props`, `*.targets`, `*.ps1`, `*.cmd`, `*.bat` — 0 файлов каждого типа во всём локальном репозитории.** Никаких publish profiles (`PublishProfile`), `Directory.Build.props`/`Directory.Build.targets` или готовых скриптов сборки/публикации/упаковки в репозитории **не существует**.
- **Как публикуется Host:** отдельного publish mechanism или профиля для Host нет. В существующем коде UI `src/SolidPilot.UI/Ipc/HostProcessManager.cs` метод `ResolveHostExecutablePath()` ищет `src/SolidPilot.ApplicationHost/bin/<Debug|Release>/net10.0/SolidPilot.ApplicationHost.exe` при движении вверх по каталогам от `AppDomain.BaseDirectory`, либо использует существующую переменную окружения **`SOLIDPILOT_HOST_EXE`** (`HostProcessManager.cs:750–790`). То есть фактически Host до P-4.2 формировался через `dotnet build`/`MSBuild` в дерево `bin`, а не через штатную публикацию пакета. Для SDK-style `ApplicationHost.csproj` стандартный штатный механизм — `dotnet publish` по пути к `.csproj` (framework-dependent `net10.0`).
- **Как публикуется Bridge:** по документам и отчётам G-5/P-4 (`Report_G-5` строка 195, `Report_P-4` строка 179, `_V1.md` F.6.2) — команда **`dotnet publish integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj -c Release --ignore-failed-sources --disable-build-servers`**, без `-r` и без `--self-contained` (framework-dependent deployment), с выходом по умолчанию в `integrations/solidworks/bridge/bin/Release/net10.0/publish/`.
- **Полный существующий Bridge publish output (проверено до начала работ на реальной папке `publish`):** 7 файлов — `SolidPilot.Pil.Bridge.exe`, `SolidPilot.Pil.Bridge.dll`, `SolidPilot.Pil.Bridge.runtimeconfig.json`, `SolidPilot.Pil.Bridge.deps.json`, `SolidPilot.Contracts.dll`, а также `.pdb`-файлы `SolidPilot.Pil.Bridge.pdb` и `SolidPilot.Contracts.pdb`. Других файлов и подкаталогов (никаких локализаций `.resources.dll`, `Microsoft.Data.Sqlite.dll`, `hostfxr.dll` и т.д.) в Bridge publish нет.

### Выявленные существующие соглашения
1. **Путь Bridge от каталога exe Host:** `BridgeProcessController.BuildStandardBridgeExePath(hostExeDirectory)` (`BridgeProcessController.cs:90–101`) строит `<каталог exe ApplicationHost>/integrations/solidworks/bridge/SolidPilot.Pil.Bridge.exe` с проверкой, что путь не выходит за пределы каталога Host. `ResolveStandardBridgeExePathFromProcess()` (`:103–111`) берёт `Environment.ProcessPath` (именно исполняемый файл **Host**, не UI). Следовательно, в пакете `SolidPilot.ApplicationHost.exe` обязан лежать прямо в `<PackageRoot>/`, чтобы Bridge лежал по точному контрактному пути `<PackageRoot>/integrations/solidworks/bridge/`.
2. **Пять обязательных файлов Bridge:** `BridgeProcessController.RequiredPublishFiles` (`:24–31`) содержит ровно 5 имён (см. список ниже). Host проверяет их через `GetMissingPublishFiles` в штатном режиме запуска.
3. **Соглашение каталогов `artifacts` и `publish`:** в `.gitignore` уже есть правила `artifacts/` (строка 64) и `publish/` (строка 181); на старте каталога `artifacts/` на диске не было. Нормативный `Report_P-3` (строка 157) и `Report_P-4` прямо предупреждают: **не размещать файлы Bridge в папке `bin` сборки Host**, потому что существующие тесты G-4/G-5 в штатном режиме ожидают там отсутствие Bridge (проверка `bridge_publish_incomplete`). Поэтому существующие `bin`/`obj`/`publish` папки проектов нельзя использовать как общий пакетный каталог — пакет должен строиться в отдельный собственный каталог (`artifacts/...` — уже gitignored) и не засорять общий `publish`.
4. **Framework-dependent deployment:** нормативный `_V1.md` F.6.2 и задание §3 требуют сохранить Bridge как framework-dependent .NET 10 приложение (запуск на установленном `Microsoft.NETCore.App` 10.x) — self-contained не допускается.

---

## B. Implementation

### Созданные и изменённые файлы
- **Создан 1 файл скрипта:** `scripts/New-SolidPilotDeploymentPackage.ps1` (папки `scripts/` в репозитории ранее не было; файл на 100% состоит из ASCII без BOM — безопасен для парсинга Windows PowerShell 5.1 и `Parser::ParseFile` проверок; проверка синтаксиса через `[System.Management.Automation.Language.Parser]::ParseFile` давала 0 ошибок до запусков). В конце итоговой проверки к этому списку добавился сам файл отчёта `Report_P-4.2 — Bridge Deployment Packaging.md`.
- **Изменено существующих исходных файлов: 0.** Не менялись `.csproj`, `.sln`, `.cs` исходники Host/UI/Bridge/AddIn, `BridgeProcessController.cs`, `Program.cs`, `_V1.md`, `PROGRESS.md`, `CLAUDE.md`, `.gitignore`. Новых проектов и NuGet-пакетов не добавлено.
- **Сгенерированные выходы:** только в игнорируемом `.gitignore` каталоге `artifacts/` (`artifacts/package/SolidPilot` — сам пакет; `artifacts/package/.SolidPilot.solidpilot-package.marker` — маленький файл-маркер владения в соседнем родительском каталоге, чтобы внутри корня пакета не лежал служебный файл упаковщика; пустой `artifacts/package/_staging` после завершения).

### Выбранный механизм и обоснование
- Поскольку готовых скриптов и `.pubxml` в репозитории нет, минимальный безопасный механизм — **один самодостаточный PowerShell-скрипт** (Windows PowerShell 5.1 встроен в целевую ОС Windows, не требует ни Python-зависимостей, ни новых NuGet, ни проектов сборки), который оркестрирует **штатные инструменты**:
  - Host: `dotnet publish` по пути к `src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj` с `-c Release --ignore-failed-sources --disable-build-servers` и явным `-o` в уникальный временный staging-каталог текущего запуска (`artifacts/package/_staging/<новый GUID N>/host-publish`). Это даёт **фактический полный publish output Host** (`dotnet publish` сам формирует состав, включая native runtime `runtimes/...` для SQLite), не трогая общий `bin` Host.
  - Bridge: та же штатная `dotnet publish` по `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj -c Release --ignore-failed-sources --disable-build-servers -o <...>/bridge-publish` — без `-r` и без self-contained параметров, framework-dependent `net10.0`. Дополнительно скрипт проверяет, что `runtimeconfig.json` имеет `runtimeOptions.tfm` с `net10.0` и что в папке нет файлов self-contained runtime (`hostfxr.dll`, `hostpolicy.dll`, `coreclr.dll`).
  - `SolidPilot.UI.exe` (указан в структуре `<PackageRoot>/` в §4.2 задания): собирается штатным Visual Studio MSBuild (`MSBuild.exe src/SolidPilot.UI/SolidPilot.UI.csproj /t:Build /p:Configuration=Release /m:1 /nologo /v:minimal` — `.csproj` WPF `net48` классический, не переводился на SDK и не менялся) и файлы верхнего уровня его `bin/Release` аккуратно сливаются в корень пакета. При совпадении имён (`SolidPilot.Contracts.dll`, `SolidPilot.Contracts.pdb`) с файлами из Host publish скрипт сравнивает SHA-256: при одинаковом хэше оставляет одну общую копию; при разных хэшах — **прерывает выполнение с exit 1, а не перезаписывает сборку Host**. Поведение WPF UI, архитектура Host и способ установки не изменялись.
- Отказ от `MSBuild -t:Publish` для Host и от публикации Bridge в его `bin` выбран осознанно: изолированные `-o` папки текущего запуска гарантируют чистый входной состав `publish` без старых файлов от прошлых сборок, не заражают `bin` Host и позволяют честно считать SHA-256 «исходный publish ↔ staged package» именно между свежим результатом `dotnet publish` и пакетом.

### Точная команда запуска
Из рабочего каталога `C:\Users\v.belov\source_work\SwPilot\work`:
```
powershell.exe -NoProfile -File "scripts/New-SolidPilotDeploymentPackage.ps1"
```
(или внутри текущей сессии PowerShell: `& .\scripts\New-SolidPilotDeploymentPackage.ps1`).

**Важно по политике выполнения PowerShell:** скрипт намеренно запускается **без `-ExecutionPolicy Bypass`** — политика выполнения системы не менялась и не обходилась (проверено `Get-ExecutionPolicy -List`: `CurrentUser = RemoteSigned`, остальные `Undefined`; локальный скрипт исполняется штатно). Обход политики не требуется.

Дополнительные параметры скрипта (опционально, не требуются при штатном запуске): `-Configuration Release|Debug` (по умолчанию `Release`) и `-PackageRoot <путь>` (по умолчанию `<RepoRoot>\artifacts\package\SolidPilot`; используется только для изолированных проверок безопасности и всё равно проходит все защитные проверки путей).

### Структура результата (фактическая, проверенная)
Корень пакета — `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot`:
- `<PackageRoot>/SolidPilot.ApplicationHost.exe`, `.dll`, `.deps.json`, `.runtimeconfig.json` и все остальные файлы фактического `dotnet publish` Host (35 файлов, включая подкаталоги `runtimes/...` с нативными библиотеками `e_sqlite3` под разные ОС — состав не урезался);
- `<PackageRoot>/SolidPilot.UI.exe` и `SolidPilot.UI.pdb` (файлы `SolidPilot.Contracts.dll`/`.pdb` совпали с Host-копиями по SHA-256 — положена одна копия);
- `<PackageRoot>/bridge-publish-manifest.sha256` — manifest Bridge (SHA-256 + относительные пути);
- `<PackageRoot>/integrations/solidworks/bridge/` — **все 7 файлов** полного Bridge publish output без единого изменения или фильтрации (5 обязательных + 2 `.pdb`).

Всего в `<PackageRoot>` **45 файлов** (35 Host + 7 Bridge + `SolidPilot.UI.exe` + `SolidPilot.UI.pdb` + manifest; общие `Contracts.dll`/`.pdb` не дублировались). Полное дерево приведено в разделе C.

### Способ проверки пяти обязательных файлов (источник истины без правки Host)
Скрипт **не дублирует список вслепую**: функция `Get-HostRequiredFilesFromSource` читает исходник `src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs` и извлекает имена из объявления массива `RequiredPublishFiles` (regex поддерживает и `= { ... }`, и `= new[] { ... }`). Распарсенный список проверяется:
- количество строго равно **5**;
- поблочное совпадение с эталонным списком из 5 имён в скрипте (комментарий в скрипте явно документирует, что список должен оставаться синхронизированным с `RequiredPublishFiles` в `BridgeProcessController.cs`) — при любом расхождении или если у `RequiredPublishFiles` стало != 5 элементов скрипт останавливается с exit 1 и требует ревизии синхронизации, а не молча проверяет устаревший список.

Затем проверяется физическое наличие каждого из 5 файлов именно в `<PackageRoot>/integrations/solidworks/bridge/`.

### Способ проверки SHA-256 и manifest (без изменения Host runtime)
- SHA-256 считается через `Get-FileHash -Algorithm SHA256` (hex в lowercase) — только на стадии подготовки пакета; **никакого runtime checksum verification в Host не добавлялось** (`BridgeProcessController.cs` и `Program.cs` побайтово неизменны).
- Проверка целостности Bridge включает две части:
  1. Сравнение множеств относительных путей исходной папки `$bridgePub` и staged `$pkgBridgeDir` (0 отсутствующих и 0 лишних файлов — гарантия полного output, а не только 5 файлов).
  2. Сравнение SHA-256 каждого из файлов между исходным publish и staged копией. Каждое несовпадение выводится в stderr (`SHA-256 MISMATCH: <rel> source=... staged=...`), а после проверки всех файлов при `mismatches.Count > 0` скрипт выбрасывает ошибку и завершается с **exit 1** (fail-fast по итогам полного перечня несовпадений).
- Manifest `<PackageRoot>/bridge-publish-manifest.sha256` формируется в стандартном формате `sha256sum` (`<lowercase-hex>  <относительный путь от PackageRoot с / через />`), пути отсортированы строго `[StringComparer]::Ordinal`, кодировка **UTF-8 без BOM**, переводы строк **LF** — без даты и без абсолютных путей, поэтому при идентичном составе файл manifest побайтово повторяем и дополнительно проверяется внешней утилитой `sha256sum -c`.
- Runtime-проверки пакета выполняются исключительно статически по файлам: Host не запускался, Bridge не запускался (см. D).

### Повторный запуск и безопасность удаления (§4.4)
- Fail-fast: `$ErrorActionPreference = 'Stop'`; после каждого внешнего процесса проверяется `$LASTEXITCODE` (любой ненулевой код `dotnet publish` или `MSBuild` → throw → итоговый `exit 1`). `exit` вынесен за `try/catch/finally`, поэтому очистка staging-каталога в `finally` исполняется при любом исходе.
- Границы путей (`Assert-SafePackagePath`):
  - запрещены корни дисков, сам корень репозитория, корень `artifacts`, `artifacts\package`, `src`, `integrations`, `.git`, `%TEMP%` целиком, `%USERPROFILE%`, `%LOCALAPPDATA%` и `%LOCALAPPDATA%\SolidPilot`;
  - запрещены любые пути, содержащие сегменты `\src\`, `\bin\`, `\obj\`, `\.git\`, `\packages\` (защита исходников и build/publish папок от случайной передачи через `-PackageRoot`);
  - целевой путь разрешён только строго внутри `<RepoRoot>\artifacts\...` или строго внутри `%TEMP%\...` (для изолированных тестов), и его имя последнего уровня не должно быть зарезервированным (`artifacts`, `package`, `_staging`, `publish`, `bin`, `obj`, `src`).
- Защита от удаления чужих данных (`Reset-OwnedPackageDirectory`):
  - пустой существующий каталог разрешён без удаления;
  - **непустой** существующий каталог очищается **только** при наличии соседнего файла-маркера владения `.<leaf>.solidpilot-package.marker` в родительском каталоге с точным совпадением строкового содержимого маркера. Если маркера нет или текст не совпадает — скрипт выбрасывает ошибку `REFUSING TO CLEAN non-empty PackageRoot...` и завершается с **exit 1**, не удаляя ничего;
  - очистка удаляет только непосредственных потомков проверенного целевого каталога (по полному литеральному пути `-LiteralPath`), никогда родительские папки `artifacts` или `artifacts\package` и никогда общие `bin`/`obj`/`publish`.
- Временный staging создаётся в собственном подкаталоге с уникальным именем нового GUID на каждый запуск; в `finally` удаляется **только этот конкретный GUID-подкаталог** после проверки, что он начинается с полного пути `artifacts\package\_staging\` — общий `_staging` и другие параллельные задачи не затрагиваются.

---

## C. Validation

Все проверки выполнялись локально. Полные stdout/stderr-логи и снимки SHA-256 сохранены в отдельном временном каталоге вне репозитория: **`%LOCALAPPDATA%\Temp\sp-p42-logs\`** (`pkg-run1.log`, `pkg-run2.log`, `pkg-run3-with-sibling.log`, `safety-s1.log`, `safety-s2.log`, `safety-s3.log`, `pkg-hashes-run1.json`, `pkg-hashes-run2.json`, `manifest-run1.sha256`).

### Версии инструментов (зафиксированы)
- Рабочий каталог выполнения команды: `C:\Users\v.belov\source_work\SwPilot\work`.
- `dotnet` SDK: **`11.0.101`** (`C:\Program Files\dotnet\dotnet.exe`), MSBuild в составе .NET SDK: `18.12.4-1.26569.104`.
- Visual Studio MSBuild (`vswhere` либо резервный путь `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe`): **`18.13.2.60702`**.
- Версия `Microsoft.NETCore.App` рантайма на машине (для framework-dependent `net10.0`): `10.0.16` (также установлены другие рантаймы 8/10/11).

### Точная команда подготовки package и фактические коды завершения
```
cd C:\Users\v.belov\source_work\SwPilot\work
powershell.exe -NoProfile -File "scripts/New-SolidPilotDeploymentPackage.ps1"
```
Фактические коды завершения и результаты:
- Первичные отладочные запуски (до финальной версии скрипта): 1-й упал на парсинге строки PowerShell из-за `$i:` в двойных кавычках (exit `1`, никаких пакетных каталогов ещё не очищалось); после исправления синтаксиса 2-й упал на первичном regex `new[]` для `RequiredPublishFiles` (exit `1`, уже после публикации и копирования во временный package — файлы исходников не пострадали); regex исправлен под фактическую короткую инициализацию массива C#. Эти промежуточные неудачи полностью устранены, ниже — итоги финального скрипта.
- **Финальный запуск №1** (`pkg-run1.log`): **exit code = `0`**.
- **Финальный запуск №2** (повторный, сразу после №1, `pkg-run2.log`): **exit code = `0`**, в логе подтверждена ветка повторной очистки `Ownership marker verified; cleaning ONLY contents of owned package folder: ...\artifacts\package\SolidPilot`.
- **Финальный запуск №3** (повторный в ходе теста соседнего файла, `pkg-run3-with-sibling.log`): **exit code = `0`**.

Результаты публикаций (внутри успешных прогонов скрипта):
- **Host `dotnet publish`** (`src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --ignore-failed-sources --disable-build-servers -o <staging>/host-publish`): **`exit code = 0`**, публикация прошла, все 4 ключевых файла Host (`SolidPilot.ApplicationHost.exe`, `.dll`, `.deps.json`, `.runtimeconfig.json`) на месте; фактический набор — **35 файлов** (полный publish с `runtimes`).
- **Bridge `dotnet publish`** (`integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj -c Release --ignore-failed-sources --disable-build-servers -o <staging>/bridge-publish`): **`exit code = 0`**, `runtimeconfig.json` `tfm = net10.0` (framework-dependent подтверждён, файлов `hostfxr.dll`/`hostpolicy.dll`/`coreclr.dll` нет); фактический набор — **7 файлов**.
- **UI VS MSBuild** (`SolidPilot.UI.csproj /t:Build /p:Configuration=Release`): **`exit code = 0`**, `SolidPilot.UI.exe` собран в `src/SolidPilot.UI/bin/Release/`.

### Полный список файлов Bridge publish output и проверка 5 обязательных файлов
Все **7 файлов** Bridge publish output (присутствуют в исходном `bridge-publish` и скопированы в `<PackageRoot>/integrations/solidworks/bridge/`). Размеры и SHA-256 из проверенного manifest:

| Файл в Bridge publish | Размер (байт) | SHA-256 | Из 5 обязательных (`RequiredPublishFiles`) |
|---|---:|---|---|
| `SolidPilot.Pil.Bridge.exe` | 162 816 | `9ed5735aa58deccc6985971d4795a8a875b041cce0c53c857dc48f50c17bcf0f` | Да (проверка: присутствует, OK) |
| `SolidPilot.Pil.Bridge.dll` | 28 160 | `999fbe641797a4ed5f948af3d41f83bb3e5c7d31070b56ea9e8ec13869bea9b6` | Да (OK) |
| `SolidPilot.Pil.Bridge.runtimeconfig.json` | 342 | `c230a317a54dd960bcbeb5f347f52e18dc665a26f7efda2159fced9a5ac7e097` | Да (OK) |
| `SolidPilot.Pil.Bridge.deps.json` | 876 | `afc86aad66b9793e94f805922a1f65a0ad9d9355cd85291a9c41799880e4a4b6` | Да (OK) |
| `SolidPilot.Contracts.dll` | 116 224 | `2e52a98bd0c98f91f32035a80938a7f888b0874469243f89d33a7ebf6876f981` | Да (OK) |
| `SolidPilot.Contracts.pdb` | 39 560 | `f5859a3edecad6a64bbd916970f4af372d50d76bf7d6d6d82842419d536e4b6e` | Нет (доп. файл публикации, скопирован полным набором) |
| `SolidPilot.Pil.Bridge.pdb` | 15 720 | `d0aab93efc0bcf97f93d418934fc1d1806072657b013f2d2b892e27d0cccada9` | Нет (доп. файл публикации, скопирован полным набором) |

Проверка пяти обязательных файлов в скрипте: список взят из `BridgeProcessController.RequiredPublishFiles` и сверен с эталоном; все 5 присутствуют в целевом каталоге (`Required Bridge file present: ...` для каждого из 5 в `pkg-run1.log`).

Проверка относительного расположения: в скрипте вычислен путь к `SolidPilot.ApplicationHost.exe` внутри пакета (`C:\...\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`), его каталог — `<PackageRoot>`; вычисленный от него путь `integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe` совпал с фактическим staged путём (`OrdinalIgnoreCase` `True`), и он не выходит за пределы `<PackageRoot>` (лог строка `Relative layout verified: ...`).

### Результаты SHA-256 verification
1. Встроенная в скрипт сверка SHA-256 всех 7 файлов исходного `dotnet publish` Bridge против скопированных в пакет: **`SHA-256 verified equal for ALL 7 Bridge files (0 mismatches; file-set match: 0 missing, 0 extra)`**.
2. Независимая внешняя проверка manifest утилитой из Git Bash `(cd "artifacts/package/SolidPilot" && sha256sum -c bridge-publish-manifest.sha256)`:
   - все 7 файлов вывели `OK`, итоговый **`sha256sum -c exit = 0`**.
   Полный текст manifest `bridge-publish-manifest.sha256` (UTF-8 без BOM, LF, 880 байт):
   ```
   2e52a98bd0c98f91f32035a80938a7f888b0874469243f89d33a7ebf6876f981  integrations/solidworks/bridge/SolidPilot.Contracts.dll
   f5859a3edecad6a64bbd916970f4af372d50d76bf7d6d6d82842419d536e4b6e  integrations/solidworks/bridge/SolidPilot.Contracts.pdb
   afc86aad66b9793e94f805922a1f65a0ad9d9355cd85291a9c41799880e4a4b6  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.deps.json
   999fbe641797a4ed5f948af3d41f83bb3e5c7d31070b56ea9e8ec13869bea9b6  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll
   9ed5735aa58deccc6985971d4795a8a875b041cce0c53c857dc48f50c17bcf0f  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.exe
   d0aab93efc0bcf97f93d418934fc1d1806072657b013f2d2b892e27d0cccada9  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.pdb
   c230a317a54dd960bcbeb5f347f52e18dc665a26f7efda2159fced9a5ac7e097  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.runtimeconfig.json
   ```
   SHA-256 самого файла manifest: **`4bc74382838fbd93092fb799eb513ec0c159ba47d674b699ce584d85228c126f`**.

### Фактическая структура deployment package (все 45 файлов, относительные пути и размеры)
```
     177504  Microsoft.Data.Sqlite.dll
       5120  SQLitePCLRaw.batteries_v2.dll
      51200  SQLitePCLRaw.core.dll
      36864  SQLitePCLRaw.provider.e_sqlite3.dll
      10926  SolidPilot.ApplicationHost.deps.json
     348160  SolidPilot.ApplicationHost.dll
     162816  SolidPilot.ApplicationHost.exe
      81900  SolidPilot.ApplicationHost.pdb
        342  SolidPilot.ApplicationHost.runtimeconfig.json
     116224  SolidPilot.Contracts.dll
      39560  SolidPilot.Contracts.pdb
      49664  SolidPilot.Core.dll
      24232  SolidPilot.Core.pdb
     106496  SolidPilot.UI.exe
     171520  SolidPilot.UI.pdb
        880  bridge-publish-manifest.sha256
     116224  integrations/solidworks/bridge/SolidPilot.Contracts.dll
      39560  integrations/solidworks/bridge/SolidPilot.Contracts.pdb
        876  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.deps.json
      28160  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll
     162816  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.exe
      15720  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.pdb
        342  integrations/solidworks/bridge/SolidPilot.Pil.Bridge.runtimeconfig.json
    1325858  runtimes/browser-wasm/nativeassets/net9.0/e_sqlite3.a
     941852  runtimes/linux-arm/native/libe_sqlite3.so
    1486240  runtimes/linux-arm64/native/libe_sqlite3.so
    1321572  runtimes/linux-armel/native/libe_sqlite3.so
    1716384  runtimes/linux-mips64/native/libe_sqlite3.so
    1336708  runtimes/linux-musl-arm/native/libe_sqlite3.so
    1464688  runtimes/linux-musl-arm64/native/libe_sqlite3.so
    1025688  runtimes/linux-musl-riscv64/native/libe_sqlite3.so
    1703696  runtimes/linux-musl-s390x/native/libe_sqlite3.so
    1463336  runtimes/linux-musl-x64/native/libe_sqlite3.so
    1867968  runtimes/linux-ppc64le/native/libe_sqlite3.so
    1026016  runtimes/linux-riscv64/native/libe_sqlite3.so
    1632392  runtimes/linux-s390x/native/libe_sqlite3.so
    1455640  runtimes/linux-x64/native/libe_sqlite3.so
    1536620  runtimes/linux-x86/native/libe_sqlite3.so
    1712864  runtimes/maccatalyst-arm64/native/libe_sqlite3.dylib
    1737880  runtimes/maccatalyst-x64/native/libe_sqlite3.dylib
    1714256  runtimes/osx-arm64/native/libe_sqlite3.dylib
    1737920  runtimes/osx-x64/native/libe_sqlite3.dylib
    1831936  runtimes/win-arm64/native/e_sqlite3.dll
    2008576  runtimes/win-x64/native/e_sqlite3.dll
    1565184  runtimes/win-x86/native/e_sqlite3.dll
```
Суммарный объём всех 45 файлов: **35 360 380 байт**. Наличие полного `runtimes/...` дерева — фактический результат штатного `dotnet publish` Host (framework-dependent без указания `-r` всё равно публикует runtime native assets пакета `Microsoft.Data.Sqlite`/`SQLitePCLRaw` — список не обрезался, по требованию §4.1 использован фактический publish output).

### Результаты повторного запуска и проверок безопасности очистки
- **Повторяемость (сравнение независимыми снимками SHA-256 всех файлов пакета между прогоном №1 и прогоном №2):**
  - количество файлов: **45 в прогоне №1** и **45 в прогоне №2**; набор относительных путей одинаков (`same file set: True`);
  - файлов с отличающимся SHA-256 между прогоном №1 и прогоном №2: **0 из 45** (все 45 файлов, включая DLL/EXE/PDB, `deps.json` и нативные библиотеки `runtimes`, оказались побайтово одинаковыми в этих двух запусках на этой машине);
  - manifest побайтово идентичен (`manifest byte-identical: True`), SHA-256 manifest в обоих прогонах = `4bc74382838fbd93092fb799eb513ec0c159ba47d674b699ce584d85228c126f` (в прогоне №3 тоже остался `4bc743...`).
  - Оговорка по детерминизму: это **эмпирически наблюденная повторяемость двух/трёх последовательных локальных запусков** на данной версии SDK (`11.0.101`) и MSBuild (`18.13.2.60702`) без изменения исходников — не доказательство детерминированности сборки на другой машине, с другим путём распаковки или после очистки глобального кэша NuGet.
- **Проверки безопасности удаления и незатрагивания чужих данных (фактические команды и коды завершения):**
  1. **Тест S1 — чужой непустой каталог без маркера владения:** создана новая временная папка `%TEMP%\sp-p42-foreign-2bc7a36fee1c4fccbfb92703802e084d` с файлом `precious.txt` (содержимое `DO-NOT-DELETE`). Запуск скрипта с `-PackageRoot` на неё → **exit code = `1`**, вывод `REFUSING TO CLEAN non-empty PackageRoot without ownership marker ... No files were deleted`. Проверка после: `precious.txt` существует и содержимое неизменно (**сохранён: YES**). После проверки тестовая папка удалена нами точечно.
  2. **Тест S2 — передача родительского каталога `artifacts/package`:** запуск с `-PackageRoot "artifacts/package"` → **exit code = `1`** (отказан до любой очистки защитной проверкой пути). SHA-256 manifest существующего пакета до и после — **одинаков (`package manifest unchanged: YES`)**.
  3. **Тест S3 — передача корня репозитория `"."`:** запуск с `-PackageRoot "."` → **exit code = `1`** (отказ защитной проверкой); `SolidPilot.sln` и исходники на месте (`YES`).
  4. **Тест S4 — посторонний соседний файл рядом с пакетом:** создан файл `artifacts/package/SIBLING-DO-NOT-TOUCH.txt` (не внутри пакета, а в родительской папке рядом с `SolidPilot`). Обычный запуск без параметров → **exit code = `0`**, пакет пересоздан, а соседний файл остался нетронутым (`SIBLING` на месте). После проверки этот тестовый файл нами удалён.
  5. **Очистка временного staging:** каталог `artifacts/package/_staging` после всех прогонов (включая падения ранних версий) пуст — 0 оставшихся GUID-подкаталогов.
  6. **Отсутствие заражения общих `bin`/`publish` папок Host:** в `src/SolidPilot.ApplicationHost/bin/Release/net10.0/` **нет ни одного файла Bridge** (`SolidPilot.Pil.Bridge.exe` отсутствует) — штатные условия существующих тестов G-4/G-5 про сохранение недоступности Bridge в дереве сборки не нарушены. Стандартная папка `integrations/solidworks/bridge/bin/...` скриптом для очистки не использовалась и не удалялась.

---

## D. Limitations

1. **Никакого запуска исполняемых файлов из пакета:** `SolidPilot.ApplicationHost.exe`, `SolidPilot.UI.exe` и упакованный `SolidPilot.Pil.Bridge.exe` **не запускались** в этом этапе. В соответствии с §6 («Не запускай реальные SOLIDWORKS/Bridge integration tests», «Выполняй только необходимые тесты») не проводились:
   - live тестирование в SOLIDWORKS, COM, реестр или production Windows Credential Manager (не выполнялись);
   - реальный запуск Bridge в производственной/штатной среде, подъём T1/T2 труб и проверка жизненного цикла Host ↔ Bridge внутри пакета (не проверялся);
   - запуск Host из `<PackageRoot>` (не запускался — чтобы Host при старте не инициализировал SQLite и не поднимал Named Pipes; боевой SQLite файл не открывался и не менялся, проверены только внешние метаданные `Length = 36864`, `LastWriteTimeUtc = 2026-12-26T11:08:07.2462756Z`).
   Проверка корректности пакета — **на уровне файлов, SHA-256, manifest и статической структуры путей** относительно кода существующего `BridgeProcessController` (`BuildStandardBridgeExePath`), но не работоспособности запуска пакета вживую.
2. **Обнаружение Host самим UI без переменной окружения в плоском пакете (свойство существующего кода UI, который менять запрещено §5):** `HostProcessManager.ResolveHostExecutablePath()` ищет только вверх от каталога UI по пути `src/SolidPilot.ApplicationHost/bin/<config>/net10.0/SolidPilot.ApplicationHost.exe` либо читает переменную окружения **`SOLIDPILOT_HOST_EXE`** (`HostProcessManager.cs:750–790`). Поскольку в структуре пакета по §4.2 и Host output, и `SolidPilot.UI.exe` лежат в одном плоском `<PackageRoot>/` без подкаталога `src/...`, автоматический поиск Host внутри UI без переменной окружения в таком пакете этот путь `src/...` не найдёт. Для запуска UI с кнопкой «Start Host» на плоском пакете нужно использовать **уже существующую поддерживаемую** переменную окружения `SOLIDPILOT_HOST_EXE` = `<PackageRoot>\SolidPilot.ApplicationHost.exe` (либо запускать `SolidPilot.ApplicationHost.exe` вручную до UI). Мы не меняли UI и не добавляли launcher/`.cmd`-обёртки (по §5 запрещены новый механизм запуска и изменение UI). Это ограничение запуска — не скрипта подготовки пакета, а существующего UI поиска Host.
3. **Framework-dependent runtime не входит в пакет:** Bridge (и Host) являются framework-dependent приложениями `net10.0` — для их запуска на целевой машине должен быть установлен рантайм `Microsoft.NETCore.App` подходящей версии `10.x` (на машине проверки установлен `10.0.16`). Установщик рантайма и installer не входят в задачу (по §5).
4. **AddIn DLL в пакет не включалась:** структура §4.2 задаёт только Host/UI файлы и `integrations/solidworks/bridge/`. Размещение/регистрация `SolidPilot.Pil.SolidWorksAddIn.dll` в SOLIDWORKS в объём этой задачи не входит и не выполнялась.
5. **Полная кросс-машинная детерминированность сборки не заявляется:** совпадение хэшей 45/45 файлов и manifest показано для повторных запусков на одной машине и одном SDK без изменений кода между ними (см. C).
6. **Политика выполнения PowerShell при переносе скрипта:** если пользователь будет запускать скрипт из папки, скачанной из интернета (с NTFS Mark-of-the-Web), при политике `RemoteSigned` потребуется доверие/разблокировка файла самим пользователем — мы политику не меняли.

---

## E. Final status

### Итоговый `git status --short`
```
?? scripts/New-SolidPilotDeploymentPackage.ps1
```
После создания этого отчёта в `git status --short` дополнительно появляется одна строка:
`?? "Report_P-4.2 — Bridge Deployment Packaging.md"` (проверяется отдельной командой после записи файла — см. вывод проверки ниже в конце работы). Папка `artifacts/` (сгенерированный пакет, маркер владения, `_staging`) покрыта `.gitignore` и в `git status` **не отображается** (подтверждено `git status` и `git check-ignore -v`). Никаких изменённых (`M`) отслеживаемых файлов нет — `git diff` пуст вообще по всему репозиторию.

### Список созданных и изменённых файлов
- **Изменённые существующие файлы:** **нет (0 файлов)** — все tracked файлы побайтово равны `HEAD`.
- **Созданные файлы (не считая gitignored `artifacts/`):**
  1. `scripts/New-SolidPilotDeploymentPackage.ps1` — воспроизводимый скрипт стадии подготовки deployment package.
  2. `Report_P-4.2 — Bridge Deployment Packaging.md` — этот отчёт в корне репозитория.
- **Gitignored выходные артефакты (не являются исходниками для коммита):**
  - `artifacts/package/SolidPilot/` (45 файлов готового пакета);
  - `artifacts/package/.SolidPilot.solidpilot-package.marker` (маркер владения для безопасной повторной очистки пакета);
  - пустой каталог `artifacts/package/_staging/`.
- **Вне репозитория:** логи прогонов и снимки хэшей в `%LOCALAPPDATA%\Temp\sp-p42-logs\`.

### Подтверждение неизменности защищённых компонентов
- Проверено командой `git diff --exit-code` (вернула `0`, пусто) для:
  - `src/SolidPilot.ApplicationHost/Integration/BridgeProcessController.cs` (Host resolver, фиксированный путь Bridge, `RequiredPublishFiles`, lifecycle) — **не менялся**;
  - `src/SolidPilot.ApplicationHost/Program.cs` — **не менялся**;
  - `src/SolidPilot.UI/` (UI и `HostProcessManager`) и `src/SolidPilot.Contracts/` (UI IPC, framing, security contracts, crypto) и `src/SolidPilot.Core/` — **не менялись**;
  - `integrations/solidworks/` целиком (`Bridge` relay/lifecycle `.cs`, `.csproj`, AddIn, тесты) — **не менялось**;
  - `SolidPilot.sln`, `Этап 0. Подготовка Integration Foundation_V1.md` (D.1.6, P-1, P-3.1) — **не менялись**;
  - результаты и решения P-4.1.1 (код AddIn, `Contracts.Security`) — не менялись ни в одной строке.
- Runtime checksum verification в Host не добавлялся (хэши проверяются только в packaging script на стадии сборки пакета).

### Подтверждение отсутствия новых проектов/NuGet и commit/push
- **Новые проекты (`.csproj`/`.sln`) и NuGet-пакеты (`PackageReference`) НЕ добавлялись** — проверено отсутствием новых `.csproj`/`.sln` и пустым `git diff` по всем `.csproj` и `.sln`.
- **Commit, push, merge и любые remote Git операции не выполнялись.** Пользователь синхронизирует и коммитит самостоятельно.
- Локальное состояние после работ: ветка `main`, локальный `HEAD` остался `e6cce46d17dd61e83c018ede9b4210159ec1ca90` (`e6cce46 P-4.1.1`).
- По правилу остановки §8 задача после отчёта останавливается: **P-5 не начинается, дополнительных архитектурных изменений не делается, commit/push не выполняется. Завершение задачи не означает автоматического принятия P-4.2 — ожидается независимая проверка и отдельное решение пользователя.**
