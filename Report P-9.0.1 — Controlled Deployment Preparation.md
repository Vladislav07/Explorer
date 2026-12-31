# Report P-9.0.1 — Controlled Deployment Preparation

Этап: **P-9.0.1 — Controlled Deployment Preparation**.
Цель: подготовить актуальные Release-артефакты ApplicationHost, PIL Bridge и SOLIDWORKS AddIn и отдельный изолированный deployment package с манифестами, версиями и инструкцией — **без установки и без замены установленных компонентов**, без нарушения состояния Pairing/БД/CM/реестра/SOLIDWORKS и без Git commit/push.

Категории достоверности выводов (строго по §10 постановки):
- **Verified** — непосредственно подтверждено фактически выполненными в этом этапе сборками, чтением файлов, вычислением хэшей, чтением метаданных PE и изолированными исполнительными проверками.
- **Reported** — основано на предыдущем локальном отчёте (в том числе P-9.0, P-8, P-8.6), но в этом этапе не проверено повторно через соответствующий запрещённый ресурс.
- **Unknown** — не удалось подтвердить в рамках ограничений этого этапа.

---

## 1. Executive Summary

- **Итог этапа:** цели подготовки Release-артефактов и отдельного deployment package **достигнуты** (`Verified`). Подготовленные артефакты и пакет собраны из чистого дерева ветки `main` на коммите **`72e59cbeee5ca6baa35a49bfddf8a5df851475db`** (`P-9`, включает исходники логгеров уровня `4cd7274` `P-8.6.4.2` и исходники наблюдаемости P-8.6). На момент сборки незакоммиченных изменений не было (`git status --short` пуст до и после сборок — `Verified`).
- **Сборки (`Verified`):** штатные Release-сборки (`dotnet publish -c Release` для ApplicationHost и Bridge, `dotnet build -c Release` для AddIn) и штатный скрипт пакета `New-SolidPilotDeploymentPackage.ps1 -Configuration Release` завершились с **`ExitCode = 0`, `Предупреждений: 0` / `0 Warning(s)` и `Ошибок: 0` / `0 Error(s)`** (логи проверены grep на `warning|предупрежд|error|ошибк` — 0 совпадений, а повторные сборки с `-clp:Summary` дали явные строки `Предупреждений: 0`, `Ошибок: 0`).
- **Соответствие исходному коду — доказано шире, чем поиском строк (`Verified`):**
  1. Все ключевые DLL и EXE нового комплекта имеют `ProductVersion` (`InformationalVersion`) **`1.0.0+72e59cbeee5ca6baa35a49bfddf8a5df851475db`** — точный коммит `HEAD` при чистом дереве.
  2. Принудительная повторная пересборка (для Host/Bridge `-p:NoIncremental=true` с обновлённым временем записи файлов `16:03:49–51Z` UTC; для AddIn `dotnet build --no-incremental`) дала **побайтово те же SHA-256** основных DLL — подтверждена детерминированная компиляция зафиксированного дерева исходников.
  3. DLL пакетного Host, DLL и EXE пакетного Bridge из независимого staging штатного скрипта пакета **побайтово совпадают** с нашими отдельными локальными сборками `dotnet publish` (`equal = True`).
  4. Все **116** исходных `.cs`/`.csproj`/`.sln`/`.ps1` файлов по SHA-256 до и после всех сборок **не изменились** (`CHANGED = 0`); ни один файл исходного кода ассистентом не редактировался.
  5. В дополнение к этому проверены бинарные маркеры (все 3 DLL содержат типы логгеров, 5/5 маркеров механизмов P-8.6.4–P-8.6.4.2 и все события P-8.6) и **исполнены изолированные smoke-тесты логгеров** из DLL пакета — все 3 прошли с `ExitCode = 0` и корректной записью строк в 3 отдельных тестовых файла в `%TEMP%`.
- **Подготовленный пакет (`Verified`):** находится в изолированном каталоге сборочных результатов **`C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package`** (не в `Program Files`). Всего **50 файлов**: комплект Host publish (включая зависимости и `runtimes`), Bridge publish (ровно 7 штатных файлов), UI Release, папка `addin/` с комплектом из 2 DLL одной сборки AddIn, манифест скрипта `bridge-publish-manifest.sha256` (`7/7` совпадений) и добавленные манифест/метаданные/инструкция: `package-full-manifest.sha256` (SHA-256 для всех 49 остальных файлов пакета, пересчёт `mismatches = 0`, `unlisted = []`), `package-build-info.json` (сведения о версиях и `commitSha`) и `DEPLOYMENT-INSTRUCTIONS.md`. Секретов, токенов, файлов БД, файлов журналов и секретных конфигураций в пакете нет (`Verified`).
- **Неприкосновенность пользовательской среды (`Verified`):**
  - `C:\Program Files\SolidPilot\Integration\` **не изменялась** — содержит те же 2 файла с прежними хэшами и прежним временем изменения (`SolidPilot.Pil.SolidWorksAddIn.dll` `ae7e2f6e…8c710` от `2026-12-30T09:12:35Z`, `SolidPilot.Contracts.dll` `b9e67c45…60f6` от `09:12:28Z`, количество элементов = 2, Bridge DLL там отсутствует).
  - Прежний пакет `artifacts\package\SolidPilot` **не перезаписывался и побайтово неизменен** (`OLD_PACKAGE_UNCHANGED = True` по всем 45 файлам до и после работы скрипта).
  - Не выполнялись: Pairing, Authentication, обращения к CM, чтение/запись production DB или P-8 DB (тестовых SQLite БД тоже не создавалось — проверено отсутствием `guard-unused.db`), чтение/запись реальных диагностических журналов, обращения к реестру, COM-тесты, запуск SOLIDWORKS, запуск процессов ApplicationHost/Bridge/UI, генерация секретов/грантов/`AdapterId`. Состояние Pairing не тронуто.
  - Git: ветка `main`, локальный `HEAD` остался `72e59cbeee5ca6baa35a49bfddf8a5df851475db`; коммиты, `git add` и `push` не выполнялись; GitHub/remote не проверялся. В репозитории создан только новый файл отчёта `Report P-9.0.1 — Controlled Deployment Preparation.md` (папка `artifacts/` игнорируется `.gitignore`, как и `bin`/`obj` — `Verified` пустым `git status --short`).

---

## 2. Initial Repository State

Состояние зафиксировано **до начала сборок** (§2 постановки). Все значения ниже — `Verified`.

| Показатель (до начала работ) | Значение | Категория |
|---|---|---|
| Ветка | `main` (`git branch --show-current`) | Verified |
| Локальный `HEAD` на старте | `72e59cbeee5ca6baa35a49bfddf8a5df851475db` — короткий `72e59cb`, сообщение `P-9` (коммит пользователя, включает отчёт P-9.0; следующий за ним в истории — `d6ffed2` `P-8.6.5`, далее `4cd7274` `P-8.6.4.2`) | Verified |
| Состояние Git working tree на старте | Чистое: `git status --short` вернул пустую строку | Verified |
| Наличие незакоммиченных изменений, способных повлиять на сборку | **Отсутствуют полностью** (`0` изменённых, `0` untracked файлов) — влиять на сборку нечему; ни один пользовательский файл не удалялся и не перезаписывался | Verified |
| Репозиторий / правило GitHub | Идентификатор `Vladislav07/Explorer`; работа строго с локальной копией. Remote URL, статус GitHub и синхронизация не проверялись. Поздняя публикация коммитов пользователем расхождением с более ранним локальным отчётом не считается | Verified |
| Исходные SHA-256 релевантных файлов | До сборки рассчитаны и записаны в изолированный файл `%TEMP%\SolidPilot-P901-Isolated\prebuild-source-sha256.json` хэши **116 файлов**: всех `.cs`, `.csproj` в `src` и `integrations` (без `bin`/`obj`/`_reference`), всех `.ps1` в `scripts` и корневого `SolidPilot.sln` | Verified |
| Исходные хэши ключевых файлов до сборки | `DiagnosticLogger.cs` = `50a31a0dc1dbb95fc6995318287d77d9c1a0a6831080aec39dfcc122649fa275`; `BridgeRelay.cs` = `a09338cd153e227b9cbb9589d1848c2cf2fd6215717195f4d22d6887c034ce6c`; `AddInPipeServer.cs` = `2f9affcf78f5066ddfdb2f38d8d70bc8d658f5acc57368e9a3949fe2487ccaba`; `bridge/Program.cs` = `a45918b857fb20521a411beb15a073b7d411fbadd39dec180cfeb6f0cf0ba00a`; `SolidPilot.sln` = `d348da012c908fe8d7a938fce797d20153b964d9cea0819eb8d00d74bec5c2c4`; `scripts/New-SolidPilotDeploymentPackage.ps1` = `b1002d20743d69020b175934d2f389dc465011d4468fcf4336e06b1a93fc556b` | Verified |
| Контроль после всех сборок и скрипта пакета | Пересчёт всех 116 хэшей по `prebuild-source-sha256.json`: **`FINAL_SOURCE_FILES_CHANGED = 0`, `MISSING = 0`**. `git status --short` остался пустым, `HEAD` остался `72e59cbeee5ca6baa35a49bfddf8a5df851475db` | Verified |
| Исходные SHA-256 установленных файлов (до этапа, перепроверены и в конце) | `C:\Program Files\SolidPilot\Integration\SolidPilot.Pil.SolidWorksAddIn.dll` = `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710`; `SolidPilot.Contracts.dll` = `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` — совпадают с инвентаризацией P-9.0 и не изменились к концу P-9.0.1 | Verified |
| Исходные версии проектов и конфигурации сборки | TFM и свойства `.csproj` зафиксированы до сборки чтением всех `.csproj` (см. §3); ни один `.csproj` не редактировался (SHA-256 `.csproj` входят в 116 файлов контроля). Версии бинарников из старых сборок до начала этапа зафиксированы в отчёте P-9.0 (`Reported` для таблиц P-9.0 — сняты там инструментально, в P-9.0.1 не перезаписывались анализом старых хэшей на новые) | Verified |

---

## 3. Build Configuration

Все выводы раздела — `Verified` по прочитанным `.csproj`, `.sln` и фактическим инструментам сборки.

- **Состав решения и проекты вне `.sln`:**
  - `SolidPilot.sln` — 4 основных проекта: `SolidPilot.Contracts` (`netstandard2.0`, C# 7.3), `SolidPilot.Core` (`net10.0`), `SolidPilot.ApplicationHost` (`net10.0`, `Exe`, единственный NuGet `Microsoft.Data.Sqlite 10.0.16`, ссылки на `Contracts` и `Core`), `SolidPilot.UI` (`net48` WPF, non-SDK `.csproj`, C# 7.3, `<Deterministic>true</Deterministic>`, ссылка на `Contracts`).
  - Вне `.sln` (собраны отдельными командами из их `.csproj`): `integrations\solidworks\bridge\SolidPilot.Pil.Bridge.csproj` (`net10.0` `Exe`, ссылка только на `Contracts`, 0 NuGet) и `integrations\solidworks\addin\SolidPilot.Pil.SolidWorksAddIn.csproj` (SDK-style `net48`, C# 7.3, ссылка только на `Contracts`, Interop `sldworks`/`swpublished` с `EmbedInteropTypes=true` и `Private=false`).
- **Конфигурация сборки:** строго `Release` (`-Configuration Release` в скрипте пакета, `-c Release` в прямых `dotnet publish` и `dotnet build`). В пакет Debug-файлы не копировались (проверка `DEBUG_OR_SCRIPT_FILES_IN_PKG = []` — 0 путей `\debug\` и 0 файлов `.csproj`/`.ps1` внутри пакета). Папки `obj`/`bin` и `artifacts/` находятся под `.gitignore`.
- **Инструменты сборки и отсутствие переопределений:**
  - `dotnet --version` = **`11.0.101`**; `dotnet --list-sdks` показал единственный установленный SDK — **`11.0.101 [C:\Program Files\dotnet\sdk]`**. Файл `global.json` в корне **отсутствует** (`Verified` — SDK не пиновался).
  - `Directory.Build.props` в корне **отсутствует**; в `.csproj` явные теги `<Version>`/`<AssemblyVersion>` не заданы (автогенерация `1.0.0.0` и `AssemblyInformationalVersion = 1.0.0+<HEAD commit>`).
  - MSBuild Visual Studio для WPF UI в скрипте пакета определяется через `vswhere` — фактический путь на этой машине: `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe` (`Verified` вызовом `vswhere -find` только для чтения пути и успешным этапом 3 скрипта).
  - Флаги штатных команд сборки: `--disable-build-servers` (передано в наших `dotnet publish`/`dotnet build`, а скрипт пакета дополнительно использует свои `--ignore-failed-sources --disable-build-servers` из исходного кода скрипта — скрипт не редактировался). Сеть/удалённые источники не использовались — восстановление вывело `Все проекты обновлены для восстановления.` из существующих локальных NuGet-кэшей (`Reported` поведения NuGet из лога, само отсутствие новых пакетов подтверждено неизменностью `.csproj`).
  - Установленный общий runtime .NET на машине: **`Microsoft.NETCore.App` `10.0.16`** (проверено в P-9.0 списком каталога `C:\Program Files\dotnet\shared\Microsoft.NETCore.App` — `Verified` там, сохраняется и сейчас).
- **Новые проекты и зависимости:** не добавлялись; публичные контракты, протокол PIL, Pairing, криптография и модель авторизации не менялись (`Verified` отсутствием изменений в 116 файлах и чистым `git status`). Единственные созданные ассистентом `.cs`/`.csproj` — два тестовых smoke-harness **вне репозитория**, в каталоге `%TEMP%\SolidPilot-P901-Isolated\smoke\` (не входят в `.sln` и в пакет не включаются).

---

## 4. ApplicationHost Release Artifact

Все факты ниже — `Verified` (фактически выполненная сборка, чтение метаданных и хэшей файлов, исполнительный smoke-тест логгера из DLL пакета).

- **Команды сборки и результаты:**
  1. Штатная публикация: `dotnet publish src/SolidPilot.ApplicationHost/SolidPilot.ApplicationHost.csproj -c Release --disable-build-servers` → `ExitCode = 0`, в логе `build-logs\host-publish.log` 0 строк с `warning`/`предупрежд`/`error`/`ошибк`. Собраны `Contracts` → `Core` → `ApplicationHost` и выполнен publish.
  2. Контрольная принудительная пересборка без инкрементального пропуска: `dotnet publish ... -c Release --disable-build-servers -p:NoIncremental=true -clp:Summary` → `ExitCode = 0`, в логе явная сводка **`Предупреждений: 0`, `Ошибок: 0`**, новое время записи `SolidPilot.ApplicationHost.dll` `2026-12-31T16:03:49Z` (первая сборка записала DLL около `16:03:07Z` — точное время первой сборки около 16:03 UTC по mtime файлов), при этом **SHA-256 до и после пересборки идентичен** (`HASH_EQUAL = True`).
  3. (Прозрачность истории итераций: первая попытка повторной сборки с флагом `dotnet publish --no-incremental` завершилась `ExitCode = 1` `MSB1001 неизвестный ключ` на этапе разбора аргументов CLI — компиляция при этом **не** запускалась, файлы не перезаписывались; попытка не учитывается как успешная или как тест детерминизма. Для реальной проверки использована корректная форма `-p:NoIncremental=true` выше.)
- **Фактические пути итогового артефакта:**
  - Папка штатной локальной публикации Release (сохранена полностью): `C:\Users\v.belov\source_work\SwPilot\work\src\SolidPilot.ApplicationHost\bin\Release\net10.0\publish\` — в корне **13 файлов**, плюс каталог `runtimes\` (22 подпапки платформ, суммарно **22 native-файла** `e_sqlite3`/`libe_sqlite3`; в `runtimes\win-x64\native\e_sqlite3.dll` присутствует, размер `2 008 576` байт) — всего **35 файлов** в дереве publish.
  - Главный артефакт в папке публикации: `src\SolidPilot.ApplicationHost\bin\Release\net10.0\publish\SolidPilot.ApplicationHost.dll` (и apphost `SolidPilot.ApplicationHost.exe` рядом).
  - Копия в подготовленном пакете: `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package\SolidPilot.ApplicationHost.dll` (и `.exe` в корне пакета — пакетный layout Host). **Побайтовое сравнение пакетной DLL с локальной `publish` DLL: `equal = True`** (SHA-256 одинаков).
- **Версии и SHA-256 ключевых файлов Host (`Verified` чтением PE и хэшей):**

| Файл | Размер (байт) | AssemblyVersion | FileVersion | ProductVersion | SHA-256 |
|---|---:|---|---|---|---|
| `publish\SolidPilot.ApplicationHost.dll` и пакетный `SolidPilot.ApplicationHost.dll` | 356 352 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cbeee5ca6baa35a49bfddf8a5df851475db` | `9053ae8c8c78853ac9e06b6e7b8cc8aa20a0445c903260720dd0eb6585fb5fdb` |
| `publish\SolidPilot.ApplicationHost.exe` и пакетный `SolidPilot.ApplicationHost.exe` | 162 816 | (apphost PE) | `1.0.0.0` | `1.0.0+72e59cb...` | `eaa9c4dd70355b2c7ba5a91d360d1362bd3c3d0a3b22a88482165a7710451a87` |
| `publish\SolidPilot.Core.dll` и пакетный `SolidPilot.Core.dll` | 49 664 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `2c71e73adf3ff97759c4b80d1a9e6627fb3decdd4a5d8cf787aa73de436cb676` |
| `SolidPilot.ApplicationHost.deps.json` (publish / пакет — проверить: пересобран одинаково; ниже указан SHA-256 файла publish) | 10 926 (publish) | — | — | — | `f4b40c5ff444b21f2869d3f940a3d3ae44ec622eb20320847c833cc010be4b83` |
| `SolidPilot.ApplicationHost.runtimeconfig.json` | 342 | — | — | — | `c230a317a54dd960bcbeb5f347f52e18dc665a26f7efda2159fced9a5ac7e097` |

- **Runtime-конфигурация (`Verified`):** `SolidPilot.ApplicationHost.runtimeconfig.json` содержит `"tfm": "net10.0"`, `"framework": { "name": "Microsoft.NETCore.App", "version": "10.0.0" }` — framework-dependent публикация, `coreclr.dll`/`hostfxr.dll`/`hostpolicy.dll` в папке нет; на машине стоит общий runtime `10.0.16` (совместимый патч-уровень 10.0.x). При этом в папке публикации лежат зависимости NuGet `Microsoft.Data.Sqlite.dll` (`177 504` B, `AssemblyVersion = 10.0.16.0`, `FileVersion = 10.0.1626.57010`, `ProductVersion = 10.0.16`, SHA-256 `c15fa4fed97d04389bc05b113666f3750034e5c56a2e7cf2baac6a89d0b9fc24`), `SQLitePCLRaw.batteries_v2.dll` (`2.1.14`), `SQLitePCLRaw.core.dll` (`2.1.14`), `SQLitePCLRaw.provider.e_sqlite3.dll` (`2.1.14`) и полный набор `runtimes`.
- **Диагностические события P-8.6 и исправления P-8.6.4.2:**
  - В байтах пакетного `SolidPilot.ApplicationHost.dll` присутствуют тип `DiagnosticLogger`, все **5/5** ASCII-маркеров механизмов P-8.6.4–P-8.6.4.2 и **8/8** UTF-16 маркеров (7 событий `pil_*` + имя файла `host-diagnostics.log`) — `Verified`.
  - Соответствие коду подтверждено не строками, а комбинацией чистого коммита `72e59cb` (`ProductVersion` совпадает с SHA этого коммита), побайтовой идентичностью после принудительной пересборки и побайтовым совпадением с независимым staging пакета (`Verified`).
  - Исполнительный smoke-тест логгера из пакетной `SolidPilot.ApplicationHost.dll` — `PASS` (см. разделы 8 и 11: реальная запись в тестовый `host-diagnostics.log`, `FlushDiagnostics(5000) = Success`, 2 записи по 5 полей, живой поток writer).

---

## 5. Bridge Release Artifact

Все факты ниже — `Verified`.

- **Команды сборки и результаты:**
  1. `dotnet publish integrations/solidworks/bridge/SolidPilot.Pil.Bridge.csproj -c Release --disable-build-servers` → `ExitCode = 0`, 0 строк предупреждений/ошибок в `build-logs\bridge-publish.log`.
  2. Принудительная повторная пересборка `dotnet publish ... -p:NoIncremental=true -clp:Summary` → `ExitCode = 0`, явная сводка `Предупреждений: 0`, `Ошибок: 0`, новое время записи DLL `2026-12-31T16:03:51Z`, **SHA-256 до и после идентичен** (`ce01b615...` = `ce01b615...`).
  3. Штатный скрипт пакета выполнил дополнительно свой чистый `dotnet publish` Bridge в отдельный staging `artifacts\package\_staging\26bd2a9a30e0484485ca618bdbe072ae\bridge-publish` (с `--ignore-failed-sources --disable-build-servers`) и проверил побайтовое равенство хэшей и состава со стейджинг-копией пакета (7 файлов, 0 расхождений). Staging-папка конкретного GUID в `finally` скриптом очищена (проверим наличие корня `_staging` в разделе 12 — `finally` скрипта гарантирует удаление его GUID-папки по коду, `Reported`/`Verified` проверим при необходимости; сам пакет и 7 файлов Bridge проверены инструментально).
- **Фактические пути итогового артефакта:**
  - Папка локального `publish` проекта: `integrations\solidworks\bridge\bin\Release\net10.0\publish\SolidPilot.Pil.Bridge.dll` (в этой локальной папке фактически 8 файлов — там остался старый посторонний `SolidPilot.Contracts.deps.json` от прошлого этапа; см. раздел 12 — **для пакета этот мусор не использовался**).
  - Артефакт в подготовленном пакете: **`artifacts\p901-release-package\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.dll`** — находится в правильном относительном расположении относительно пакетного `SolidPilot.ApplicationHost.exe` (`BuildStandardBridgeExePath` и `ExpectedClientImagePath` проверены скриптом пакета и Host кодом).
  - Пакетная `SolidPilot.Pil.Bridge.dll` побайтово равна нашей отдельной `publish` DLL (`equal = True`), `SolidPilot.Pil.Bridge.exe` тоже побайтово равен (`equal = True`).
  - **В папке Bridge нового пакета ровно 7 файлов** (без лишнего `Contracts.deps.json`): `SolidPilot.Contracts.dll`, `SolidPilot.Contracts.pdb`, `SolidPilot.Pil.Bridge.deps.json`, `SolidPilot.Pil.Bridge.dll`, `SolidPilot.Pil.Bridge.exe`, `SolidPilot.Pil.Bridge.pdb`, `SolidPilot.Pil.Bridge.runtimeconfig.json`. Все **5 обязательных файлов** `BridgeProcessController.RequiredPublishFiles` присутствуют (`Verified`).
- **Версии и SHA-256 Bridge (`Verified`):**

| Файл | Размер (байт) | AssemblyVersion | FileVersion | ProductVersion | SHA-256 |
|---|---:|---|---|---|---|
| `integrations\solidworks\bridge\bin\Release\net10.0\publish\SolidPilot.Pil.Bridge.dll` и пакетный `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll` | 40 960 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cbeee5ca6baa35a49bfddf8a5df851475db` | `ce01b615759c4afc3d87545a654934ad9dc800bb2b3f69e24ccf7ab9dc2d7c23` |
| `SolidPilot.Pil.Bridge.exe` (пакетный / publish — одинаковы) | 162 816 | (apphost PE) | `1.0.0.0` | `1.0.0+72e59cb...` | `30589fafe1039e672d2fc98fb0dfeffff6b431ddb3fafd51f3234c86abb182cb` |
| `SolidPilot.Pil.Bridge.deps.json` | 876 | — | — | — | `afc86aad66b9793e94f805922a1f65a0ad9d9355cd85291a9c41799880e4a4b6` |
| `SolidPilot.Pil.Bridge.runtimeconfig.json` | 342 | — | — | — | `c230a317a54dd960bcbeb5f347f52e18dc665a26f7efda2159fced9a5ac7e097` |

- **Содержимое логирования:** пакетная `SolidPilot.Pil.Bridge.dll` содержит тип `BridgeDiagnostics`, строку `bridge-diagnostics.log`, 5/5 маркеров попыток/`WriterThreadStarter` и **8/8** проверенных имён событий Bridge (`bridge_process_started`, `bridge_connecting_addin`, `bridge_t2_connected`, `bridge_t1_connected`, `bridge_running`, `bridge_stopping`, `bridge_exit_reason`, `bridge-diagnostics.log` — `Verified` поиском байтов PE). `runtimeconfig.json` — `net10.0` / `Microsoft.NETCore.App 10.0.0` (framework-dependent, идентичен по хэшу runtimeconfig Host). Исполнительный smoke-тест логгера пакетного Bridge — `PASS` (`ExitCode = 0`, разделы 8 и 11).

---

## 6. SOLIDWORKS AddIn Release Artifact

Все факты ниже — `Verified`.

- **Команда сборки и результаты:**
  - `dotnet build integrations/solidworks/addin/SolidPilot.Pil.SolidWorksAddIn.csproj -c Release --disable-build-servers` → `ExitCode = 0`.
  - Повторная `dotnet build ... -c Release --disable-build-servers --no-incremental -clp:Summary` → `ExitCode = 0`, явная сводка **`Предупреждений: 0`, `Ошибок: 0`** (`Сборка успешно завершена.`), новое время записи DLL `2026-12-31T16:03:14Z`, **SHA-256 до и после идентичен** (`4422e300...`). Сборка при этом выполнилась за ~0,95–1,44 с на актуальном `obj` — компилятор CSC действительно пересобрал DLL с `-no-incremental`, что подтверждено изменением времени записи файла и прежним детерминированным хэшем.
- **Фактические пути итогового артефакта и полного build output:**
  - Папка полного build output Release: `integrations\solidworks\addin\bin\Release\net48\` — сохранена полностью, содержит **ровно 4 файла**: `SolidPilot.Pil.SolidWorksAddIn.dll`, `SolidPilot.Pil.SolidWorksAddIn.pdb`, `SolidPilot.Contracts.dll`, `SolidPilot.Contracts.pdb`.
  - Главная DLL: `integrations\solidworks\addin\bin\Release\net48\SolidPilot.Pil.SolidWorksAddIn.dll`.
  - Копия в подготовленном пакете для будущего размещения: **`artifacts\p901-release-package\addin\`** — в эту папку нами положен готовый парный комплект из **2 файлов одной сборки AddIn** (`SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll`) без `.pdb` и без каких-либо лишних файлов — именно 2 файла этой папки предназначены для будущего (не выполняемого сейчас) копирования в `C:\Program Files\SolidPilot\Integration\`. Хэши DLL в `addin\` пакета побайтово равны хэшам в `bin\Release\net48` AddIn.
- **Версии и SHA-256 AddIn (`Verified`):**

| Файл | Размер (байт) | AssemblyVersion | FileVersion | ProductVersion | SHA-256 |
|---|---:|---|---|---|---|
| `SolidPilot.Pil.SolidWorksAddIn.dll` (bin AddIn и пакетный `addin\`) | 99 840 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cbeee5ca6baa35a49bfddf8a5df851475db` | `4422e3008ce251bfd21d54133ba0345367c30b5717bb25936bf63e668131ca1b` |
| `addin\SolidPilot.Contracts.dll` (и `bin` AddIn, и все 3 копии в пакете) | 116 224 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7` |

- **Соответствие целевой платформе SOLIDWORKS 2019 SP5 x64 и ограничениям (`Verified`):**
  - TFM — `net48` (.NET Framework 4.8), C# 7.3; в `.csproj` `ComVisible = false` на уровне сборки, точка входа `SwAddinEntry` с явными атрибутами `CLSID = C44D1D03-1DD1-4D2B-9C12-495F3E768E68`, `ProgID = SolidPilot.SolidWorks.AddIn` (`SwAddinEntry.cs:18–22`).
  - **Битность PE:** чтение CLI-заголовка PE файла DLL показало `machine = 0x14c`, `CorFlags = 0x1` — `ILONLY = true`, **`32BITREQUIRED = false`**, **`32BITPREFERRED = false`**. Следовательно, управляемая DLL — AnyCPU IL-only без флага принудительной 32-битности и штатно загружается в **64-битный** процесс SOLIDWORKS 2019 SP5 x64.
  - **Interop SOLIDWORKS 2019:** `FileVersionInfo` файлов `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist\SolidWorks.Interop.sldworks.dll` и `SolidWorks.Interop.swpublished.dll` дал **`27.5.1.4`** (и `swconst` `27.5.1.4`); ресурс версии `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe` — **`27.5.1.0004`** (чтение только метаданных файлов, процесс не запускался и не опрашивался — соответствует SOLIDWORKS 2019 SP5). В проекте `EmbedInteropTypes = true` и `Private = false` — во всех папках выхода AddIn и пакета **отсутствуют** файлы `SolidWorks.Interop.*.dll` (не требуются рядом с AddIn), при этом встроенные пространства имён `SolidWorks.Interop.sldworks`, `SolidWorks.Interop.swpublished` и интерфейс `ISwAddin` присутствуют в байтах DLL AddIn (`Verified` маркерами PE). Это исключает необходимость отдельного копирования `Interop DLL` и предотвращает ошибку загрузки из-за отсутствия файлов Interop в `Program Files`.
  - **Неизменность COM-идентификаторов и реестра:** CLSID и ProgID не менялись (исходники `SwAddinEntry.cs` входят в неизменные 116 файлов SHA-256, `git diff` пуст). Регистрация AddIn в Registry **не выполнялась**, реестр вообще не вызывался. Для будущего копирования в уже зарегистрированную папку с теми же именами DLL правка реестра не нужна (сам путь COM-загрузки в реестре в этом этапе не читался — `Unknown` по запрету; папка установки подтверждена в P-9.0 и P-8).
  - **Логирование:** в байтах пакетного `SolidPilot.Pil.SolidWorksAddIn.dll` присутствуют тип `AddInDiagnostics`, строка `addin-diagnostics.log`, 5/5 маркеров механизмов P-8.6.4–P-8.6.4.2 и **12/12** UTF-16 маркеров (все 11 событий AddIn + имя файла журнала). Исполнительный smoke-тест логгера AddIn из пакетной DLL под настоящим .NET Framework 4.8 — `PASS` (`ExitCode = 0`, см. разделы 8 и 11).

---

## 7. Contracts and Dependency Compatibility

Все факты раздела — `Verified` (если не помечено иное).

- **Побайтовая согласованность `Contracts.dll` между всеми тремя компонентами (`Verified`):**
  - SHA-256 файла `SolidPilot.Contracts.dll` во **всех трёх** местах нового пакета **одинаковый**:
    - `<PackageRoot>\SolidPilot.Contracts.dll` (рядом с Host) = `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7`;
    - `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Contracts.dll` (рядом с Bridge) = тот же `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7`;
    - `<PackageRoot>\addin\SolidPilot.Contracts.dll` (комплект AddIn) = тот же `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7`.
    Проверка `CONTRACTS_3_COPIES_ALL_EQUAL = True`. Все три файла также равны `Contracts.dll` из независимых локальных `publish` Host, `publish` Bridge и `bin` AddIn.
  - Скрипт пакета независимо подтвердил в логе сборки совпадение `SolidPilot.Contracts.dll` от сборки UI с `Host-staged` копией по SHA-256 (`UI file 'SolidPilot.Contracts.dll' identical to Host-staged copy (SHA-256 match) -- kept single copy`). Значит Host, Bridge, AddIn и UI используют **одну и ту же** побайтовую сборку `Contracts.dll` (`AssemblyVersion = 1.0.0.0`).
  - Это устраняет прежний `TD-04` (разные хэши `Contracts.dll` из разных коммитов сборки) в подготовленном пакете. При будущем копировании AddIn в `Program Files` нужно копировать **оба** файла из папки `addin\` нашего пакета (одновременно `SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll`) — тогда и у установленной AddIn будет та же побайтовая `Contracts.dll` (`308bc6a2...`), что у Host и Bridge.
  - Относительно старого пакета P-9.0: исходный код `src\SolidPilot.Contracts` не менялся с коммита `e6cce46` (проверено в P-9.0 через `git log`/`git diff` — `Verified` там), поэтому различие старого хэша `Contracts.dll` (`2e52a98b…` в старом пакете и `b9e67c45…` в установленной AddIn) с новым `308bc6a2…` вызвано вшитым `InformationalVersion` коммита сборки, а не изменением DTO/контрактов. Однако новый комплект обеспечивает полное побайтовое единство `Contracts` без опоры на косвенную совместимость разных сборок.

- **Соответствие версий зависимостей и конфигураций (`Verified`):**
  - **Host `SolidPilot.ApplicationHost.deps.json` и публикация:** зависимости строго соответствуют `.csproj` — `Microsoft.Data.Sqlite 10.0.16` (файл DLL с `AssemblyVersion = 10.0.16.0`, `FileVersion = 10.0.1626.57010`, `ProductVersion = 10.0.16`) и транзитивные `SQLitePCLRaw.core` / `provider.e_sqlite3` / `batteries_v2` версии `2.1.14` (`AssemblyVersion = 2.1.14.3207`), а также проектные `SolidPilot.Core` и `SolidPilot.Contracts` (`1.0.0.0`). Native-библиотеки поставляются в папке `runtimes` (`22` файла для 22 целевых платформ, включая `runtimes/win-x64/native/e_sqlite3.dll` размером `2 008 576` байт для Windows x64).
  - **Bridge `SolidPilot.Pil.Bridge.deps.json`:** список ключей `libraries` = ровно **`['SolidPilot.Pil.Bridge/1.0.0', 'SolidPilot.Contracts/1.0.0']`** — ни одного постороннего NuGet-пакета; в папке Bridge только DLL `Contracts` и свои файлы.
  - **AddIn:** ссылок на NuGet нет, проектная ссылка только на `Contracts` (`1.0.0.0`); Interop-зависимости встроены в DLL (`Private=false` — внешние файлы Interop не требуются).
  - **TFM и runtime:** `ApplicationHost.runtimeconfig.json` и `Bridge.runtimeconfig.json` — `tfm = net10.0`, framework `Microsoft.NETCore.App` `10.0.0` (framework-dependent; не self-contained — `coreclr.dll` и прочих файлов runtime в пакете нет). Установленный shared runtime `10.0.16` подходит (`Verified` наличие папки `10.0.16` в `C:\Program Files\dotnet\shared\Microsoft.NETCore.App`).
  - **Пути и ссылки:** пакетный `SolidPilot.ApplicationHost.exe` лежит в корне пакета, а `SolidPilot.Pil.Bridge.exe` — строго в `<PackageRoot>\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe` — штатный скрипт пакета явно проверил равенство этого пути ожидаемому `expectedBridgeExeFromHost` (строка лога `[16:06:40.085 UTC] Relative layout verified: HostDir=...p901-release-package -> BridgeExe=...\p901-release-package\integrations\solidworks\bridge\SolidPilot.Pil.Bridge.exe`). Это совпадает с логикой `BridgeProcessController.BuildStandardBridgeExePath` (`BridgeProcessController.cs:90–101`) и проверкой `ExpectedClientImagePath` в `Program.cs` Host.

---

## 8. Diagnostic Logging Verification

Проверка выполнена на трёх уровнях, чтобы не ограничиваться «наличием отдельных строк в бинарнике» (требование §4 постановки). Все выводы — `Verified`; реальные пользовательские журналы и журналы прежних прогонов **не читались и не проверялись**.

### 8.1. Уровень 1 — бинарные маркеры типов, полей механизмов и событий в DLL нового пакета
Проверены байты трёх главных DLL именно из папки нового пакета `artifacts\p901-release-package` (чтение файлов, без загрузки сборок):

| Проверяемая DLL пакета | Тип логгера в метаданных | 5 маркеров механизмов (`OpenAttempts`, `PendingAttemptCloses`, `WriterThreadStarter`, `_minDropAttemptSeq`, `_lastRegisteredAttemptSeq`) | Маркеры событий и имени файла журнала (UTF-16LE литералы) |
|---|---|---|---|
| `SolidPilot.ApplicationHost.dll` (корень пакета) | `DiagnosticLogger` — найден | **5/5** | **8/8** — все 7 событий `pil_*` (`pil_authentication_started`, `pil_authenticated`, `pil_authentication_failed`, `pil_ready_entered`, `pil_registration_result_sent`, `pil_ready_lost`, `pil_session_lost_unready`) и `host-diagnostics.log` |
| `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll` | `BridgeDiagnostics` — найден | **5/5** | **9/9** — все 8 событий Bridge (`bridge_process_started`, `bridge_connecting_addin`, `bridge_t2_connected`, `bridge_t1_connected`, `bridge_running`, `bridge_stopping`, `bridge_exit_reason`, `bridge_process_exited`) и имя файла `bridge-diagnostics.log` |
| `addin/SolidPilot.Pil.SolidWorksAddIn.dll` | `AddInDiagnostics` — найден | **5/5** | **12/12** — все 11 событий AddIn (`addin_handshake_started`, `addin_server_proof_verified`, `addin_server_proof_rejected`, `addin_authenticated`, `addin_authentication_failed`, `addin_registration_result_received`, `addin_source_state_sync`, `addin_ready_entered`, `addin_ready_lost`, `addin_suspended`, `addin_connection_ended`) и `addin-diagnostics.log` |

### 8.2. Уровень 2 — криптографическая/детерминированная связь бинарников с исходным кодом
- Сборка производилась при чистом Git `HEAD = 72e59cbeee5ca6baa35a49bfddf8a5df851475db` — без единого незакоммиченного файла, поэтому автоматическая `InformationalVersion` вшила в каждую DLL точный `72e59cb...` (у прежних сборок P-8.6.4.2 этот механизм вшил старый `HEAD f308171`, потому что правки были незакоммичены — теперь эта ловушка исключена).
- Все 116 файлов исходников, `.csproj`, `.sln` и скрипта пакета сохранили свои SHA-256 (`CHANGED = 0`) — ни сборка, ни скрипт пакета не правили исходный код.
- Две независимые сборки и пакетный staging дали **одинаковые байты** (`SHA-256` совпадает и после принудительной некомпилированно-принудительной сборки, и между локальной папкой `publish` и изолированным пакетом). Это доказывает детерминированную повторяемость сборки из зафиксированного исходного дерева на данной toolchain-цепочке.

### 8.3. Уровень 3 — исполнительные изолированные smoke-тесты логгеров из пакетных DLL
Выполнены 3 отдельных тестовых запуска логгеров, загруженных через `Assembly.LoadFrom` **из файлов нового пакета** (не из `bin` проектов и не через запуск `.exe` ApplicationHost/Bridge), каждый в собственном изолированном каталоге `%TEMP%\SolidPilot-P901-Isolated\smoke-logs\<Компонент>` с окружением только процесса:
`SOLIDPILOT_DIAGNOSTICS_DIR = <изолированный каталог компонента>`, `SOLIDPILOT_TEST_ISOLATION = 1`, `SOLIDPILOT_DB_PATH = <каталог>\guard-unused.db` (только guard-переменная — в коде harness нет обращений к SQLite/БД).

| Тестовый процесс harness | Исполняемый путь логгера и DLL | Фактический результат (`ExitCode = 0`) | Проверки содержимого и счётчиков |
|---|---|---|---|
| `SmokeHB.exe` (`net10.0` отдельный harness в `%TEMP%`) в режиме `Host` | `DiagnosticLogger.Write(string, string, int?, string)` и `FlushDiagnostics(5000)` на пакетной `SolidPilot.ApplicationHost.dll` | **`ExitCode = 0`**: `SMOKE_OK Host Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True` (два цикла `Write` + `Flush`, каждый `Flush` вернул `Success`) | В каталоге **только** `host-diagnostics.log` (`guard-unused.db` **не создан** — БД не открывалась); 2 строки, каждая ровно 5 полей через `\t`, UTC метка заканчивается `Z`, `cat=PIL`, `component=ApplicationHost; pid=<PID SmokeHB>`; имена событий `p901_host_smoke`/`p901_host_smoke_two` и маркеры присутствуют; `_writerStarted = true` и `_writerThread.IsAlive = true` |
| `SmokeHB.exe` в режиме `Bridge` (отдельный процесс) | `BridgeDiagnostics.Write(string, string, int?, string, string)` и `FlushPending(5000)` на пакетной `SolidPilot.Pil.Bridge.dll` | **`ExitCode = 0`**: `SMOKE_OK Bridge Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True` (оба `FlushPending` вернули `True`) | В каталоге **только** `bridge-diagnostics.log`; 2 строки по 5 полей, `cat=Bridge`, `component=Bridge; pid=<PID SmokeHB этого процесса>`, маркер `p901_bridge_smoke_ok` присутствует; writer жив (`_writerStarted = true`, `IsAlive = true`) |
| `SmokeAI.exe` (`net48` отдельный harness в `%TEMP%` под настоящим .NET Framework 4.8) | `AddInDiagnostics.WriteConnectionEvent(eventName, session=null, bridgePid=12345, reason, code, sessionIdOverride=null, extraDetail)` и `FlushPending(5000)` на пакетной `addin\SolidPilot.Pil.SolidWorksAddIn.dll` | **`ExitCode = 0`**: `SMOKE_OK AddIn Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True WriterPid=46908` (оба `FlushPending` вернули `True`) | В каталоге **только** `addin-diagnostics.log`; 2 строки по 5 полей, колонка 1 = точное имя события (`addin_smoke_test`, `addin_smoke_test_two`), `cat=PIL`, `status=-`, `component=AddIn; pid=46908` (PID самого процесса `SmokeAI.exe` — подтверждено правило «AddIn пишет PID своего хост-процесса»); `instanceId=-` при `session=null` не вызвало ошибок; `_writerStarted = true` и поток writer жив |

**Вывод по диагностике (`Verified`):** все три компонента в подготовленном Release-пакете действительно пишут в **три отдельных файла** с ожидаемыми именами и сопоставимым 5-полевым форматом, их логгеры исполняются без ошибок записи и Drop в штатном режиме, фоновый writer стартует и остаётся живым, реализация P-8.6.4.2 (`_writerStarted`/`_writerThread` после успешного старта, bounded очередь попыток) присутствует и работает. Пользовательские журналы при тестах не читались и не менялись; созданные smoke-тестами файлы логов остались только во временном каталоге `%TEMP%` и в пакет **не включались**.

---

## 9. Deployment Package Inventory

### 9.1. Расположение и способ подготовки
- **Фактический абсолютный путь подготовленного пакета (`Verified`):**
  `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package`
  - Это **новый отдельный каталог** внутри изолированной папки сборочных результатов `artifacts` (папка `artifacts/` находится под правилом `.gitignore` и не засоряет Git-дерево).
  - Установленные каталоги (`C:\Program Files\...`) **не использовались** ни как промежуточные каталоги сборки, ни как цель копирования.
  - Стандартный прежний пакет `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` **не перезаписывался** и не использовался как staging: после работы скрипта проверено, что все **45** его исходных файлов имеют прежние SHA-256 (`OLD_PACKAGE_UNCHANGED = True`, `Verified`). Каталог `artifacts\package\_staging` после завершения скрипта **пуст** (собственный staging-контур по GUID удалён скриптом в его `finally` — `Verified` чтением папки `_staging`).
- **Инструмент создания (`Verified`):** штатный неизменный скрипт репозитория `scripts\New-SolidPilotDeploymentPackage.ps1` (SHA-256 скрипта до и после сборок = `b1002d20743d69020b175934d2f389dc465011d4468fcf4336e06b1a93fc556b`), вызванный с параметрами:
  `-Configuration Release -PackageRoot "C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package"`.
  - Запуск выполнен штатным `powershell.exe -NoProfile -File` **без** флагов обхода политики выполнения. *(Прозрачно: первая попытка вызова включала `-ExecutionPolicy Bypass` и была остановлена классификатором прав доступа auto-mode ещё до запуска какого-либо процесса; после этого выполнен штатный запуск без обхода политики, который прошёл успешно — `PACKAGE_SCRIPT_EXIT = 0`, строка лога `=== P-4.2 Deployment Package staging COMPLETED SUCCESSFULLY (exit code 0) ===`.)*
  - Целевой `-PackageRoot` прошёл все встроенные в скрипт проверки `Assert-SafePackagePath` и `Assert-PackageRootReparseSafe` (путь строго внутри `<RepoRoot>\artifacts\`, лист `p901-release-package` не из запрещённых имён, reparse points отсутствуют, ownership marker для новой папки создан скриптом в `artifacts\` как `.p901-release-package.solidpilot-package.marker`).

### 9.2. Полный состав пакета (50 файлов) и проверки манифестов
Состав и хэши проверены инструментально в конце этапа (`Verified`):

| Группа файлов внутри `artifacts\p901-release-package` | Количество файлов | Содержание и проверки |
|---|---:|---|
| Корень пакета — файлы ApplicationHost publish | **35** (из них 13 файлов верхнего уровня корня + 22 файла в `runtimes\`) | Верхние 13: `SolidPilot.ApplicationHost.exe` (`162 816` B), `SolidPilot.ApplicationHost.dll` (`356 352` B), `SolidPilot.ApplicationHost.deps.json` (`10 926` B, SHA-256 `f4b40c5f...` — совпадает с локальным publish), `SolidPilot.ApplicationHost.runtimeconfig.json` (`342` B), `SolidPilot.ApplicationHost.pdb` (`84 924` B), `SolidPilot.Contracts.dll` (`116 224` B) и `.pdb`, `SolidPilot.Core.dll` и `.pdb`, `Microsoft.Data.Sqlite.dll` и 3 файла `SQLitePCLRaw.*.dll`. В `runtimes\` — **22 native-файла** SQLite (`e_sqlite3.dll` / `libe_sqlite3.so` / `libe_sqlite3.dylib` / `e_sqlite3.a` для разных ОС и архитектур, включая `runtimes\win-x64\native\e_sqlite3.dll` для целевой Windows x64; другие платформенные файлы — стандартный набор framework-dependent публикации `Microsoft.Data.Sqlite` без указания RID, они пассивны и не исполняются на Windows x64). Скриптом скопированы 35 файлов Host publish без изменений хэшей |
| Папка `integrations\solidworks\bridge\` | **7** | Ровно 7 штатных файлов Bridge publish из чистого staging скрипта (`SolidPilot.Pil.Bridge.exe`, `.dll`, `.deps.json`, `.runtimeconfig.json`, `.pdb`, `SolidPilot.Contracts.dll`, `SolidPilot.Contracts.pdb`) — без постороннего `SolidPilot.Contracts.deps.json`. Все 5 файлов `RequiredPublishFiles` на месте. `7/7` хэшей сверены скриптом и перепроверены нами по манифесту — `FINAL_BRIDGE_MANIFEST_OK = 7/7` |
| Два файла UI Release в корне | **2** | `SolidPilot.UI.exe` (`106 496` B, FileVer `0.0.0.0`, `ProductVersion` `0.0.0.0` из non-SDK проекта без `AssemblyInfo.cs`, SHA-256 `7615cd72b1d72e5b003448ac8f43ce3fc538ad470aa5e56fed9852bf75070f29` — байт-в-байт равен прежнему UI, т. к. исходники UI не менялись и включён `Deterministic`) и `SolidPilot.UI.pdb` (`171 520` B, SHA-256 `990b7d2f0cff7336089f699016e904b3c8ed54accfd3f2ef70bcdb0e61d5faa4`). Общие с Host `Contracts.dll`/`Contracts.pdb` скриптом объединены с проверкой равенства хэшей |
| Скриптовый манифест | **1** | `bridge-publish-manifest.sha256` (`880` B, 7 строк SHA-256 файлов папки Bridge), SHA-256 самого файла = `8ffe4858764e601fc5846010d0079ca7c75b332c86527d8ea2ac45da44f3b898` |
| *Итого от штатного скрипта* | ***45*** | Совпадает с итогом лога скрипта `Package files total (incl. manifest): 45` |
| Комплект AddIn в папке `addin\` (добавлен нами в пакет) | **2** | `addin\SolidPilot.Pil.SolidWorksAddIn.dll` (`99 840` B, SHA-256 `4422e300…`) и `addin\SolidPilot.Contracts.dll` (`116 224` B, SHA-256 `308bc6a2…`) — ровно 2 файла одной сборки AddIn, без `.pdb` и без лишних DLL |
| Метаданные и инструкция размещения (добавлены нами) | **2** | `package-build-info.json` (`6 421` B, SHA-256 `1894b39a47afb51a3520e29e5e05f0d412ad912f3008e82b27fe6e1544375d7e`) — commit SHA `72e59cb…`, идентификатор ветки, конфигурация Release, версии SDK/MSBuild, TFM, COM CLSID/ProgID, версии и SHA-256 ключевых артефактов и список библиотек зависимостей; `DEPLOYMENT-INSTRUCTIONS.md` (`5 126` B, SHA-256 `738d53a827c3fa44d10a0cdb3ad7b7a7e013b1789a02d96495ee428ae2e76607`) — подробная инструкция по структуре, проверке целостности, будущему размещению Host/Bridge/AddIn (только при отдельном разрешении) и защите БД/CM |
| Полный манифест состава и SHA-256 (добавлен нами) | **1** | `package-full-manifest.sha256` (`5 222` B, SHA-256 самого файла `1440c18ab35a609e4033dfff106f97da39c7ed3aa704f0c77e093947ae806830`). Содержит **49 строк** вида `<lowercase sha256>  <relative/path>` — SHA-256 **каждого** файла пакета, кроме самого файла манифеста |
| **ИТОГО в пакете** | **50** | Проверка манифеста в конце этапа: `filesOnDiskExclSelf = 49`, `entries = 49`, **`mismatches = 0`**, **`unlisted = []`** — манифест точно покрывает каждый файл пакета с актуальными хэшами |

- **Идентификатор исходного состояния (`Verified`):** `commitSha = 72e59cbeee5ca6baa35a49bfddf8a5df851475db` записан в `package-build-info.json` и вшит в `ProductVersion` всех ключевых DLL/EXE пакета (`1.0.0+72e59cb…`). Идентификатор `artifacts/` игнорируется `.gitignore`, поэтому наличие папки пакета не меняет `git status`.
- **Отсутствие запрещённых вложений (§6 постановки) — `Verified`:**
  - Скан всех 50 файлов пакета по именам/расширениям не нашёл ни одного файла `*.db`, `*.db-wal`, `*.db-shm`, `*.db-journal`, `*.sqlite`, `*.sqlite3`, `*.log` (реальные или любые диагностические журналы), `*.env`, `secrets.json` или `*.secrets.json` (`FORBIDDEN_FILES_IN_PKG = []`).
  - В пакете **нет** скриптов и проектов (`0` файлов `.ps1`/`.csproj`) и путей Debug (`DEBUG_OR_SCRIPT_FILES_IN_PKG = []`).
  - В манифесты и инструкцию записаны только пути файлов пакета, публичные идентификаторы COM (`CLSID`/`ProgID`), GUID коммита и версии/хэши файлов сборки — никаких значений `AdapterSecret`, секретов CM, `PairingGrant` или токенов. Пользовательские конфигурации с секретами (`appsettings` с ключами и т. п.) в пакет не копировались (`Verified` по списку всех 50 файлов — кастомных `.json` конфигураций, кроме автогенерированных `deps.json`/`runtimeconfig.json` и нашего `package-build-info.json` с метаданными сборки, в пакете нет).

### 9.3. Сводная таблица ключевых файлов пакета с версиями и SHA-256 (`Verified`)
Полные хэши всех 49 файлов зафиксированы внутри самого пакета в `package-full-manifest.sha256`; ниже — все ключевые исполняемые файлы и ключевые зависимости с версиями.

| Относительный путь в пакете | Размер (байт) | AssemblyVersion | FileVersion | ProductVersion | SHA-256 |
|---|---:|---|---|---|---|
| `SolidPilot.ApplicationHost.dll` | 356 352 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cbeee5ca6baa35a49bfddf8a5df851475db` | `9053ae8c8c78853ac9e06b6e7b8cc8aa20a0445c903260720dd0eb6585fb5fdb` |
| `SolidPilot.ApplicationHost.exe` | 162 816 | — (apphost) | `1.0.0.0` | `1.0.0+72e59cb...` | `eaa9c4dd70355b2c7ba5a91d360d1362bd3c3d0a3b22a88482165a7710451a87` |
| `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll` | 40 960 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `ce01b615759c4afc3d87545a654934ad9dc800bb2b3f69e24ccf7ab9dc2d7c23` |
| `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.exe` | 162 816 | — (apphost) | `1.0.0.0` | `1.0.0+72e59cb...` | `30589fafe1039e672d2fc98fb0dfeffff6b431ddb3fafd51f3234c86abb182cb` |
| `addin/SolidPilot.Pil.SolidWorksAddIn.dll` | 99 840 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `4422e3008ce251bfd21d54133ba0345367c30b5717bb25936bf63e668131ca1b` |
| `SolidPilot.Contracts.dll` (во всех трёх папках одинаковый хэш) | 116 224 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7` |
| `SolidPilot.Core.dll` | 49 664 | `1.0.0.0` | `1.0.0.0` | `1.0.0+72e59cb...` | `2c71e73adf3ff97759c4b80d1a9e6627fb3decdd4a5d8cf787aa73de436cb676` |
| `SolidPilot.UI.exe` | 106 496 | (без атрибута) | `0.0.0.0` | `0.0.0.0` | `7615cd72b1d72e5b003448ac8f43ce3fc538ad470aa5e56fed9852bf75070f29` |
| `Microsoft.Data.Sqlite.dll` | 177 504 | `10.0.16.0` | `10.0.1626.57010` | `10.0.16` | `c15fa4fed97d04389bc05b113666f3750034e5c56a2e7cf2baac6a89d0b9fc24` |
| `SQLitePCLRaw.core.dll` | 51 200 | `2.1.14.3207` | `2.1.14.3207` | `2.1.14` | `e60e22452ba79c306a59ecc01a97c29bafe69d9fa612f40253852ed450ad27e8` |
| `SQLitePCLRaw.provider.e_sqlite3.dll` | 36 864 | `2.1.14.3207` | `2.1.14.3207` | `2.1.14` | `82238d46bca0ca8b2d57c3ec6fd6f0bcbd7a2dc2f7343a5377e0469112dba474` |

---

## 10. Installed vs Prepared Artifact Comparison

### 10.1. Обязательная таблица сопоставления по §7 постановки
Установленные файлы проверены повторным чтением SHA-256 и `LastWriteTimeUtc` в конце этапа — они **не изменялись** (в папке `C:\Program Files\SolidPilot\Integration\` ровно 2 элемента — `Integration child count = 2`, `Verified`). Новые хэши — из подготовленного пакета `artifacts\p901-release-package`.

| Компонент | Установленный SHA-256 | Новый SHA-256 | Результат |
|---|---|---|---|
| **AddIn DLL** (`SolidPilot.Pil.SolidWorksAddIn.dll`) | `ae7e2f6e87364e057ab5cc80efef680986b3bfaa98310a1590a1c0344a88c710` (в `C:\Program Files\SolidPilot\Integration\`, 89 088 байт, хэш совпадает с зафиксированным в P-9.0) | `4422e3008ce251bfd21d54133ba0345367c30b5717bb25936bf63e668131ca1b` (пакет `addin\SolidPilot.Pil.SolidWorksAddIn.dll` и `addin\bin\Release\net48\`, 99 840 байт) | **Ожидает deployment** — хэши различаются; установленный файл старой сборки (без `AddInDiagnostics`), новый подготовлен в пакете, но не установлен |
| **Bridge DLL** (`SolidPilot.Pil.Bridge.dll`) | В `C:\Program Files\SolidPilot\Integration\` файл **отсутствует** (`Verified` — Bridge в этой папке не размещается; хэша в папке нет). Для сопоставления с данными P-9.0 по Bridge: SHA-256 Bridge DLL **прежнего пакета** `artifacts\package\SolidPilot` из P-9.0 = `999fbe641797a4ed5f948af3d41f83bb3e5c7d31070b56ea9e8ec13869bea9b6` (28 160 байт) | `ce01b615759c4afc3d87545a654934ad9dc800bb2b3f69e24ccf7ab9dc2d7c23` (новый пакет `integrations/solidworks/bridge/SolidPilot.Pil.Bridge.dll`, 40 960 байт) | **Ожидает deployment** — в `Program Files` Bridge отсутствует (не менялся), а в развёртываемом пакете старый Bridge (`999fbe64…`) отличается от нового (`ce01b615…`); старый пакет не перезаписывался |
| **Contracts DLL** (`SolidPilot.Contracts.dll`) | `b9e67c45faa17d553bd3542724f980be9b40e3ff5be75dc311345b66a77560f6` (в `C:\Program Files\SolidPilot\Integration\` рядом с AddIn, 116 224 байта, совпадает с P-9.0). В корне прежнего пакета и папке Bridge прежнего пакета стоит другая сборка с хэшем `2e52a98bd0c98f91f32035a80938a7f888b0874469243f89d33a7ebf6876f981` | `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7` (одинаковый во всех трёх папках нового пакета: корень, Bridge, `addin\`) | **Ожидает проверки** — хэш нового файла отличается от установленного и прежнего пакетного (изменился коммит метаданных сборки `InformationalVersion`, при неизменном исходном `.cs` коде `Contracts`). Внутри нового пакета все 3 копии `Contracts.dll` уже 100% побайтово согласованы; синхронизация хэша с установленной папкой ожидает решения пользователя о будущем deployment |

### 10.2. Дополнительное сопоставление с прежним deployment package из P-9.0 (чтобы не оставлять ни одного несопоставленного файла)
Старый пакет `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot` в ходе P-9.0.1 не менялся (`Verified` — хэши 45 файлов до и после одинаковы), поэтому ниже приведено точное сравнение его файлов (исходные хэши `Verified` из P-9.0 и перепроверены в P-9.0.1 в снимке `old-package-hashes-before.json`) с файлами нового пакета:

| Компонент / файл | SHA-256 прежнего пакета (`artifacts\package\SolidPilot`, из P-9.0 — неизменен) | SHA-256 нового пакета (`artifacts\p901-release-package`) | Совпадает ли? Итог |
|---|---|---|---|
| `SolidPilot.ApplicationHost.dll` | `ef19f01cb6b35dae12f967ce238287324493d00d6133b5e33d20ab043d48b8ab` (348 160 B, код `e6cce46`) | `9053ae8c8c78853ac9e06b6e7b8cc8aa20a0445c903260720dd0eb6585fb5fdb` (356 352 B, код `72e59cb` с P-8.6 и P-8.6.4.2) | Нет — новый содержит код P-8.6.x; прежний оставлен как старый эталон |
| `SolidPilot.ApplicationHost.exe` | `5c06cc9e31ffadb7661eed8fa1cc48e842b1856d87c43d919652dd29b723cffb` | `eaa9c4dd70355b2c7ba5a91d360d1362bd3c3d0a3b22a88482165a7710451a87` | Нет (новый `ProductVersion` с `72e59cb`) |
| `SolidPilot.Pil.Bridge.dll` (в `integrations\...`) | `999fbe641797a4ed5f948af3d41f83bb3e5c7d31070b56ea9e8ec13869bea9b6` (28 160 B, без `BridgeDiagnostics`) | `ce01b615759c4afc3d87545a654934ad9dc800bb2b3f69e24ccf7ab9dc2d7c23` (40 960 B, с `BridgeDiagnostics`) | Нет — новый содержит логгер Bridge P-8.6 и P-8.6.4.2 |
| `SolidPilot.Pil.Bridge.exe` | `9ed5735aa58deccc6985971d4795a8a875b041cce0c53c857dc48f50c17bcf0f` | `30589fafe1039e672d2fc98fb0dfeffff6b431ddb3fafd51f3234c86abb182cb` | Нет |
| `SolidPilot.Contracts.dll` (корень и папка Bridge прежнего пакета имели один хэш) | `2e52a98bd0c98f91f32035a80938a7f888b0874469243f89d33a7ebf6876f981` | `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7` | Нет по хэшу из-за `InformationalVersion` коммита; исходный `.cs` код `Contracts` тот же (`Reported`/`Verified` из P-9.0 — с `e6cce46` не менялся) |
| `SolidPilot.UI.exe` | `7615cd72b1d72e5b003448ac8f43ce3fc538ad470aa5e56fed9852bf75070f29` | `7615cd72b1d72e5b003448ac8f43ce3fc538ad470aa5e56fed9852bf75070f29` | **Да — побайтово идентичен** (исходники UI не менялись, детерминированная сборка) |
| AddIn в пакете | В прежнем пакете AddIn отсутствовала | В новом пакете присутствует папка `addin\` с 2 готовыми DLL | Сравнение с пакетом AddIn неприменимо; сравнение AddIn с установленной папкой дано в строке `AddIn DLL` таблицы 10.1 |

**Итог сопоставления (`Verified`):** ни один файл в `C:\Program Files\SolidPilot\Integration\` не скопирован, не удалён, не переименован и не заменён; ни один файл старого пакета `artifacts\package\SolidPilot` не изменён. Все различия задокументированы выше — несопоставленных файлов не осталось (Bridge в `Program Files` отсутствует и это явно указано, вместо пропуска даны хэши пакетного Bridge из P-9.0 и нового пакета).

---

## 11. Test Results

### 11.1. Что выполнялось фактически — только проверки и тесты в строгой изоляции
В этом этапе выполнялись только сборки Release и проверки/тесты, непосредственно необходимые для подтверждения корректности подготовленных Release-артефактов. Ни один процесс ApplicationHost, Bridge, UI или SOLIDWORKS не запускался; COM, Pairing, Authentication, CM, реестр и БД (ни production, ни P-8, ни временные SQLite-файлы) не использовались. Все результаты ниже — `Verified` (кроме ссылок на логи — сами логи сборок тоже проверены чтением).

| № | Выполненная проверка / тест | Путь / команда / объект | Фактический результат | Статус |
|---|---|---|---|---|
| **T-01** | Штатная Release-сборка и публикация Host, Bridge и Release-сборка AddIn | `dotnet publish` Host (`-c Release --disable-build-servers`), `dotnet publish` Bridge, `dotnet build` AddIn | Все 3 завершились `ExitCode = 0`; `grep -iE "warning|предупрежд|error|ошибк"` по всем трём логам дал **0 совпадений** (`NO_WARNING_OR_ERROR_LINES`); полный build output сохранён | **PASS** |
| **T-02** | Проверка детерминизма пересборки на неизменном исходном дереве и явного счётчика предупреждений/ошибок | Повторные принудительные сборки: `dotnet publish ... -p:NoIncremental=true -clp:Summary` (Host, Bridge) и `dotnet build ... --no-incremental -clp:Summary` (AddIn) | Все 3 `ExitCode = 0`; в каждом логе явные строки **`Предупреждений: 0`, `Ошибок: 0`**; времена записи всех 6 проверенных DLL обновились на `16:03:13–51Z` UTC, а **SHA-256 всех 6 DLL до и после совпали на 100%** (`HASH_EQUAL = True` для каждого из 6 файлов, `REAL_REBUILD_DETERMINISM_ALL_MATCH = True`) | **PASS** |
| **T-03** | Сверка неизменности всех исходников и конфигураций сборки по SHA-256 до и после сборок и скрипта пакета | Снимок из 116 файлов `.cs`/`.csproj`/`.sln`/`.ps1` (`prebuild-source-sha256.json` в `%TEMP%`) против пересчёта после всех операций | **`FINAL_SOURCE_FILES_CHANGED = 0`**, `MISSING = 0`; `git status --short` пустой и на старте, и в конце (до записи отчёта), `HEAD` неизменен `72e59cb…` | **PASS** |
| **T-04** | Штатный скрипт пакета в отдельный изолированный каталог и проверка целостности пакета | `powershell.exe -NoProfile -File scripts\New-SolidPilotDeploymentPackage.ps1 -Configuration Release -PackageRoot ...\artifacts\p901-release-package` + независимый пересчёт манифестов | Скрипт `ExitCode = 0` (`COMPLETED SUCCESSFULLY (exit code 0)`); все 5 `RequiredPublishFiles` найдены, 7 файлов Bridge сверены скриптом (0 расхождений, 0 missing, 0 extra), относительный путь Bridge от HostDir подтверждён скриптом; наш независимый пересчёт: Bridge manifest `7/7`, полный манифест **`49/49` записей без расхождений (`mismatches=0`, `unlisted=[]`)**; старый пакет `OLD_PACKAGE_UNCHANGED = True` (45/45), `_staging` пуст | **PASS** |
| **T-05** | Статическая проверка метаданных PE и зависимостей (TFM, runtimeconfig, CorFlags битности, Interop, состав файлов) | Чтение байтов PE-заголовков, `FileVersionInfo`, `AssemblyName.GetAssemblyName`, `deps.json` и `runtimeconfig.json` | У Host и Bridge `tfm = net10.0` / `Microsoft.NETCore.App 10.0.0` (framework-dependent, без `coreclr`); все 4 проверенные управляемые DLL — `ILONLY`, без `32BITREQUIRED` и `32BITPREFERRED` (AnyCPU, пригодны для x64 SOLIDWORKS); в выходе AddIn 0 внешних Interop DLL, embedded типы присутствуют; Interop файлы `27.5.1.4`, `SLDWORKS.exe` метаданные `27.5.1.0004` (процесс не запускался); 3 копии `Contracts.dll` в пакете имеют 1 хэш | **PASS** |
| **T-06** | **Исполнительный smoke-тест логгера Host из DLL нового пакета** в изолированном процессе и каталоге `%TEMP%` | Внешний `SmokeHB.exe` (`net10.0`, собран в `%TEMP%` без ProjectReference на репозиторий), `Assembly.LoadFrom` пакетной `SolidPilot.ApplicationHost.dll`, вызов `DiagnosticLogger.Write` + `FlushDiagnostics(5000)` дважды; `SOLIDPILOT_DIAGNOSTICS_DIR` в `%TEMP%\...\smoke-logs\Host`, `SOLIDPILOT_TEST_ISOLATION=1` | **`ExitCode = 0`**, `SMOKE_OK Host Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True`; оба `FlushDiagnostics` вернули `Success`; в каталоге только тестовый `host-diagnostics.log` (2 строки, 5 полей, `cat=PIL`, `component=ApplicationHost; pid=<PID>`, метка UTC `Z`); `guard-unused.db` **не создан**; исходники harness проверены на запрещённые токены (`forbiddenTokens = []`) | **PASS** |
| **T-07** | **Исполнительный smoke-тест логгера Bridge из DLL нового пакета** в отдельном изолированном процессе и каталоге `%TEMP%` | Отдельный процесс `SmokeHB.exe` в режиме `Bridge`, `Assembly.LoadFrom` пакетной `SolidPilot.Pil.Bridge.dll`, вызов `BridgeDiagnostics.Write` + `FlushPending(5000)` дважды; свой `SOLIDPILOT_DIAGNOSTICS_DIR` в `%TEMP%\...\smoke-logs\Bridge` | **`ExitCode = 0`**, `SMOKE_OK Bridge Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True`; оба `FlushPending` вернули `True`; только тестовый `bridge-diagnostics.log` (2 строки, 5 полей, `cat=Bridge`, `component=Bridge; pid=<PID>`); `guard-unused.db` **не создан** | **PASS** |
| **T-08** | **Исполнительный smoke-тест логгера AddIn из DLL нового пакета под .NET Framework 4.8** в отдельном изолированном процессе `net48` | Внешний `SmokeAI.exe` (`net48`, собран в `%TEMP%`), `Assembly.LoadFrom` пакетной `addin\SolidPilot.Pil.SolidWorksAddIn.dll`, вызов `AddInDiagnostics.WriteConnectionEvent` и `FlushPending(5000)` дважды; свой `SOLIDPILOT_DIAGNOSTICS_DIR` в `%TEMP%\...\smoke-logs\AddIn` | **Итог: `ExitCode = 0` (PASS)** — `SMOKE_OK AddIn Written=2 Dropped=0 WriteFailed=0 Lines=2 fieldsPerLine=5 WriterAlive=True WriterPid=46908`; только тестовый `addin-diagnostics.log` с событиями `addin_smoke_test` и `addin_smoke_test_two`, `cat=PIL`, `status=-`, `component=AddIn; pid=46908`; `guard-unused.db` **не создан** | **PASS** (с историей 2 итераций самого harness ниже) |

#### История итераций тестовых harness и команд (прозрачное раскрытие — код пакета и логгеров при этом не менялся)
1. Первая попытка повторного `dotnet publish` Host/Bridge с ключом `--no-incremental` дала `MSB1001 неизвестный ключ` (у `dotnet publish` такого CLI-флага нет — он есть у `dotnet build`), компиляция не выполнялась. Команда исправлена на штатное свойство MSBuild `-p:NoIncremental=true` — пересборка выполнилась фактически (с новым mtime DLL) и подтвердила детерминизм.
2. При первом сборе списка версий файлов пакета в PowerShell метод `AssemblyName.GetAssemblyName` выбросил `BadImageFormatException` на native библиотеке `runtimes\...\e_sqlite3.dll` (неуправляемая DLL не имеет манифеста сборки). Добавлен `try/catch` только в скрипт чтения метаданных — `AssemblyVersion` для native-файлов помечается `null`; на артефакты это никак не влияло. Копирование 2 DLL AddIn в `addin\` пакета до этой ошибки уже успело выполниться и было повторно проверено.
3. При первом вызове скрипта пакета в параметрах присутствовал `-ExecutionPolicy Bypass` — вызов заблокирован классификатором прав доступа **до старта любых процессов**. Скрипт запущен повторно штатно без этого флага и успешно отработал. Исходный `artifacts\package\SolidPilot` не менялся (хэши сняты заново перед успешным запуском).
4. Первый запуск `SmokeAI.exe` вернул `ExitCode = 2` (`SMOKE_FAIL unsafe logDir`) **до вызова логгера AddIn и до создания любого файла** (проверено пустым содержимым тестовой папки перед повторным запуском): причина — в защитной проверке пути самого smoke-harness, которая сравнивала строковое начало пути логов с `Path.GetTempPath()`; Python передал переменную `TEMP` в коротком формате 8.3 (`C:\Users\V59CA~1.BEL\...`), тогда как `Path.GetTempPath()` в .NET Framework 4.8 вернул длинный путь (`C:\Users\v.belov\...`). Проверка в исходнике `SmokeAI` в `%TEMP%` заменена на проверку вхождения сегмента `\AppData\Local\Temp\` и имени `SolidPilot-P901-Isolated` (что сохраняет гарантию изоляции строго внутри `%TEMP%`), harness пересобран в `%TEMP%` (`ExitCode = 0`), и повторный запуск прошёл `PASS` (`ExitCode = 0`). Production-код и DLL пакета между попытками не менялись — хэш AddIn DLL остался `4422e300…`.

### 11.2. Что НЕ запускалось и почему это соответствует ограничениям §9 и §12
- **`Pil.G1` (`Pil.G1.Contracts.Tests`) не запускался — ни полностью, ни по `--group-prefix`:**
  - По прочитанному исходнику `integrations\solidworks\tests\Pil.G1.Contracts.Tests\Program.cs` (строки `117–149`) набор из 33 групп включает группы с реальными дочерними процессами ApplicationHost (`21. G-4 Real child ApplicationHost process...`), сквозные `Authentication`/`handshake` на тестовых pipe (`18.`, `22.`, `28.`) и группы реального `Pairing` provisioning (`30. P-4 Pairing provisioning...`, `32. P-4.1 Pairing discovery...`, `33. P-4.1 Pairing UI IPC...`).
  - Это прямо пересекается с запретами §9 постановки («выполнять live PIL Authentication», «выполнять Pairing») и стоп-условием §12 («Не запускать SOLIDWORKS и ApplicationHost»). Доказать безопасную изоляцию именно процессных и Pairing-групп в рамках «не выполнять Pairing / не запускать ApplicationHost» невозможно — по правилу постановки «Если изоляцию нельзя доказать по исходному коду и конфигурации теста, тест не запускать» такие группы не запускались.
  - Запуск выборочных групп по `--group-prefix` не потребовался: изоляция и корректность именно подготовленных Release-артефактов доказаны T-01…T-08, включая реальное исполнение логгеров в собственных минимальных тестовых процессах, исходный код которых написан и проверен целиком в этом этапе (без каких-либо ссылок на pipe, SQLite, CM, реестр, пути пользовательских журналов или процессы приложений). Отсутствие созданных файлов БД проверено фактически в папках всех трёх запусков (`guard-unused.db` отсутствует).
- **`Pil.G6` не запускался** — он требует реестр и метаданные production БД (`Reported` из P-8.5, согласуется с запретами §9), а живые тесты SOLIDWORKS/AddIn/COM прямо запрещены §9 и §12.
- **Живой PIL Authentication, Pairing и пассивное наблюдение 120 с не выполнялись** — вне scope этого подготовительного этапа.
- Критерий §11 постановки «тесты выполнены только в безопасной изоляции» выполнен: все фактически запущенные исполняемые тесты (три smoke-процесса логгеров) работали в отдельных изолированных каталогах `%TEMP%`, без сети/пайпов/БД/CM/реестра и без запуска компонентов платформы.

---

## 12. Risks and Limitations

1. **Риск случайного запуска прежнего старого пакета (`Verified` наличие двух пакетных папок с разным кодом):**
   - На диске сейчас сосуществуют **два** разных пакета: старый `artifacts\package\SolidPilot` (оставлен намеренно нетронутым, содержит старый код `e6cce46` без новой диагностики) и новый подготовленный `artifacts\p901-release-package` (код `72e59cb`).
   - Если в будущем живом этапе переменная `SOLIDPILOT_HOST_EXE` будет направлена на старую папку `artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe` (как это делалось в P-8), запустится **старый** Host со **старым** Bridge — без событий P-8.6 и без `bridge-diagnostics.log`.
   - Нейтрализация: в будущем задании на deployment/живой запуск явно выбрать **один** путь пакета и прописать его в `SOLIDPILOT_HOST_EXE` — либо использовать напрямую новый подготовленный пакет `artifacts\p901-release-package` (все хэши и инструкция уже внутри), либо по отдельному разрешению пользователя штатно пересобрать стандартный `artifacts\package\SolidPilot` тем же скриптом с параметром по умолчанию (тогда перезапишется старый пакет и наши дополнительные файлы `addin\` и полный манифест в нём скриптом не появятся автоматически — см. п. 3).
2. **Посторонний 8-й файл в локальной папке `publish` проекта Bridge (`Verified`):**
   - В `integrations\solidworks\bridge\bin\Release\net10.0\publish\` присутствует старый `SolidPilot.Contracts.deps.json` (494 байта), оставшийся с этапа P-8.6.4.2. В **новый пакет он не попал** (пакетная папка Bridge содержит ровно 7 штатных файлов, проверено манифестами). Мы не удаляли этот файл из `bin` вручную, чтобы не выполнять непрошеных очисток. Для deployment использовать комплект Bridge **из пакета**, а не копировать папку `bin\...\publish` проекта целиком с посторонними файлами.
3. **Манифест скрипта охватывает только Bridge; наши дополнительные файлы — дополнение P-9.0.1 (`Verified`):**
   - Штатный скрипт пакета формирует только `bridge-publish-manifest.sha256` (7 файлов Bridge). Требования §6 постановки (полный манифест состава и SHA-256 каждого файла, версии, commit SHA, инструкция, наличие AddIn) обеспечены добавлением в наш отдельный пакет файлов `package-full-manifest.sha256`, `package-build-info.json`, `DEPLOYMENT-INSTRUCTIONS.md` и папки `addin\`. В `package-full-manifest.sha256` хэши записаны для всех 49 остальных файлов (кроме самого файла манифеста — его SHA-256 указан в §9.2 и здесь: `1440c18ab35a609e4033dfff106f97da39c7ed3aa704f0c77e093947ae806830`).
   - Если в будущем кто-то заново запустит скрипт пакета с тем же `-PackageRoot`, скрипт очистит содержимое этой owned-папки и создаст стандартные 45 файлов без наших 5 дополнительных — тогда дополнительные файлы и полный манифест потребуется сгенерировать повторно. Пока пакет не пересобирается заново, его целостность подтверждена пересчётом.
4. **Версии ресурсов сборок (`1.0.0.0` / `0.0.0.0`) не различают этапы сами по себе (`Verified`):** дискриминация версий ведётся по `ProductVersion` (`1.0.0+72e59cb…` у всех новых сборок, кроме UI с `0.0.0.0`, у которого исходники и детерминированные байты равны прежним — SHA-256 `7615cd72…`), по `package-build-info.json` и по SHA-256 манифесту.
5. **Границы проверенного исполнения (`Verified` и `Unknown`):**
   - Smoke-тесты проверяли исполнение **только логгеров** из новых DLL — они не проверяют криптографический handshake, вход в `Ready`, Pairing или работу AddIn внутри процесса SOLIDWORKS.
   - Работа новой AddIn DLL внутри реального `SLDWORKS.exe` по-прежнему не исполнялась (`Unknown` runtime-поведение вживую; smoke-тест под `net48` вызывал `WriteConnectionEvent` с `session = null` и доказал работоспособность пути записи логгера, но не полной сессии AddIn).
   - Установленные в `Program Files` файлы и прежний пакет остались прежними — `Loaded runtime version` компонентов в работающих процессах на сейчас `Unknown` (процессы не опрашивались).
6. **Условия будущего копирования в `C:\Program Files\` (предупреждение для будущего этапа):** запись в `C:\Program Files\SolidPilot\Integration\` может потребовать прав администратора, если они не предоставлены процессу пользователя, а файл DLL будет заблокирован, если SOLIDWORKS не был полностью закрыт. Ассистент не должен обходить UAC или убивать процессы пользователя: в будущем задании на deployment это выполняется строго после ручного закрытия SOLIDWORKS пользователем и при штатно доступных правах на запись (либо шаг копирования выполняет сам пользователь вручную).

---

## 13. Deployment Readiness Assessment

### 13.1. Проверка критериев завершения P-9.0.1 (§11 постановки)
| Критерий §11 постановки | Фактическое состояние | Категория |
|---|---|---|
| Подготовлены актуальные Release-артефакты | Подготовлены Release-сборки Host (`net10.0` publish), Bridge (`net10.0` publish) и AddIn (`net48` build), а также отдельный полный пакет `artifacts\p901-release-package` (50 файлов) | Verified |
| Все три компонента содержат диагностическую реализацию P-8.6.x | Во всех трёх DLL пакета найдены свои классы логгеров (`DiagnosticLogger`, `BridgeDiagnostics`, `AddInDiagnostics`), имена трёх отдельных файлов журналов и все события P-8.6; реализация P-8.6.4.2 присутствует (5/5 маркеров); реальное исполнение всех трёх логгеров из пакетных DLL подтверждено smoke-тестами (`ExitCode = 0` в каждом) | Verified |
| Подтверждена согласованность зависимостей | Все три копии `SolidPilot.Contracts.dll` в пакете побайтово одинаковы (`SHA-256 = 308bc6a2…`), что подтверждено также равенством с независимыми сборками; Bridge `deps.json` содержит только `Bridge` и `Contracts`; Host зависимости строго `Microsoft.Data.Sqlite 10.0.16` + `SQLitePCLRaw 2.1.14` с native `e_sqlite3.dll` `win-x64` на месте; оба `runtimeconfig.json` — `net10.0` framework-dependent (при установленном runtime `10.0.16`); Interop встроен (`Private=false`) и Interop DLL от `27.5.1.4` соответствуют SW2019 SP5; PE CorFlags AnyCPU без 32-битного ограничения | Verified |
| Подготовлен deployment package | Создан в отдельном изолированном пути `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package` штатным скриптом (успешно) и дополнен комплектом `addin\` из 2 DLL, `package-build-info.json` (версии и commit SHA `72e59cb…`), `DEPLOYMENT-INSTRUCTIONS.md` и полным `package-full-manifest.sha256` (49 хэшей — 100% сходимость пересчёта); манифест скрипта Bridge также сходится `7/7` | Verified |
| Зафиксированы SHA-256 и версии всех артефактов | SHA-256, размеры, `AssemblyVersion`, `FileVersion`, `ProductVersion` ключевых файлов всех трёх компонентов, зависимостей и метаданных пакета приведены в разделах 4–10 отчёта, сохранены в `package-build-info.json` и полном `package-full-manifest.sha256` (49 записей) | Verified |
| Тесты выполнены только в безопасной изоляции | Все запущенные исполняемые тесты (3 smoke-теста логгеров) прошли в отдельных папках `%TEMP%` с собственным `SOLIDPILOT_DIAGNOSTICS_DIR` и без файлов БД (`guard-unused.db` отсутствует везде). `Pil.G1`/`Pil.G6` и процессы ApplicationHost/SOLIDWORKS/Pairing/Authentication не запускались — обоснование в §11.2 | Verified |
| Пользовательская среда не изменена; установленные компоненты остались нетронутыми | `C:\Program Files\SolidPilot\Integration\` содержит прежние 2 файла с прежними хэшами и прежним `mtimeUtc` (`Verified` в конце этапа); старый пакет `artifacts\package\SolidPilot` побайтово неизменен (`OLD_PACKAGE_UNCHANGED = True`); Pairing, CM, БД (production и P-8), реестр, живые журналы и процессы SOLIDWORKS не трогались | Verified |
| Сформирован отчёт | Настоящий локальный Markdown-файл `Report P-9.0.1 — Controlled Deployment Preparation.md` со строгими 14 разделами по §10 постановки создан в корне рабочей копии (не закоммичен) | Verified (после проверки записи файла) |

### 13.2. Оценка готовности к будущему deployment (без выполнения его сейчас)
- **Подготовленный пакет `artifacts\p901-release-package` готов к будущему разрешённому размещению (`Verified` по артефактам и манифестам):**
  - В нём одновременно присутствуют: согласованные по коммиту `72e59cb` и `Contracts.dll` Host, Bridge и AddIn Release, все зависимости Host и native `win-x64` SQLite, полный штатный комплект Bridge в стандартной относительной папке, комплект AddIn из 2 файлов для будущего размещения, манифесты, версии, commit SHA и инструкция.
- **В самой среде пользователя готовность к живому P-9.1 ещё НЕ достигнута (`Verified`):** установленная AddIn в `C:\Program Files\SolidPilot\Integration\` остаётся старой без `AddInDiagnostics`, а старый пакет `artifacts\package\SolidPilot` остаётся со старым кодом. Это сознательный результат соблюдения запретов P-9.0.1 — **переход от «пакет подготовлен» к «компоненты развёрнуты» должен быть выполнен только в отдельном этапе с явным подтверждением пользователя** (§12 Stop condition).

---

## 14. Recommended Next Step

**Остановка согласно §12 Stop condition выполнена:** после подготовки артефактов, пакета и этого отчёта работа этапа P-9.0.1 прекращается. Ничего не устанавливаю, никакие файлы в `C:\Program Files\SolidPilot\Integration\` не заменяю, SOLIDWORKS и ApplicationHost не запускаю, P-9.1 не начинаю. Git commit/push не выполнял.

### Рекомендуемый следующий шаг — только после отдельного явного решения пользователя
Пользователю достаточно рассмотреть настоящий отчёт и подготовленный пакет и принять решения по следующим вопросам (например, одним отдельным заданием на «Controlled Deployment» перед P-9.1):

1. **Подтверждение самого deployment и выбор цели размещения для Host и Bridge** (выбрать один вариант явно, чтобы не перепутать два соседствующих пакета):
   - **Вариант A (рекомендуемый — не перезаписывает старый пакет):** использовать уже проверенный новый пакет `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package` напрямую как рабочий пакетный каталог и в будущем живом этапе передавать в окружение запуска UI `SOLIDPILOT_HOST_EXE = C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package\SolidPilot.ApplicationHost.exe` (тогда Bridge поднимается стандартно из соседней `integrations\solidworks\bridge\` этого же нового пакета). Дополнительного копирования Host/Bridge для этого варианта вообще не требуется — только явное указание `SOLIDPILOT_HOST_EXE` при запуске живого этапа;
   - **Вариант B:** отдельным разрешением пересобрать стандартный пакет `artifacts\package\SolidPilot` тем же скриптом с параметром по умолчанию (обновит прежний пакет до нового кода; прежний хэш-эталон `e6cce46` при этом заменится). Тогда в живом этапе указывать `SOLIDPILOT_HOST_EXE` на стандартный пакетный путь.
2. **Отдельное явное подтверждение на обновление установленной AddIn** (нужно для полного Варианта B с `addin-diagnostics.log`):
   - Пользователь **вручную полностью закрывает SOLIDWORKS** (до старта копирования).
   - В будущем задании пользователь явно разрешает копирование ровно **2 файлов** из `C:\Users\v.belov\source_work\SwPilot\work\artifacts\p901-release-package\addin\` (`SolidPilot.Pil.SolidWorksAddIn.dll` и `SolidPilot.Contracts.dll`) в `C:\Program Files\SolidPilot\Integration\` с проверкой SHA-256 после копирования (ожидаемые новые хэши: AddIn `4422e3008ce251bfd21d54133ba0345367c30b5717bb25936bf63e668131ca1b`, Contracts `308bc6a2b4071f0cf0a675e96fa33fd5dda4b4e90f6cde67ae1e178ba57b58b7`), без `RegAsm` и без изменений в реестре (CLSID и ProgID неизменны). Если у процесса копирования не хватит прав записи в `Program Files` — пользователь выполняет копирование сам в проводнике с правами администратора, а ассистент только сверяет хэши чтением.
   - После копирования пользователь **вручную запускает SOLIDWORKS** заново и проверяет включённый `Active` AddIn. Только тогда новые DLL попадут в `Loaded runtime`.
   - Если пользователь хочет сначала провести живой P-9.1 **без** обновления AddIn — он должен явно подтвердить отказ от собственного `addin-diagnostics.log` и прямых событий AddIn (тогда `addin-diagnostics.log` не появится, и критерии проверки `Ready` на AddIn должны быть письменно согласованы заранее).
3. **Защита изолированной БД и журналов в постановке живого P-9.1:**
   - Обязательная передача `SOLIDPILOT_DB_PATH` строго на путь изолированной БД P-8 в окружение процесса UI, запускающего Host (иначе по коду `DatabasePaths.cs` Host пойдёт в production-путь БД — production DB должна остаться абсолютно нетронутой); без повторного Pairing и без изменений CM-секретов.
   - Разрешение в P-9.1 на чтение конкретных файлов журналов (`offsetBefore` + дельты) и на пассивные снимки процессов ОС для идентификации PID Host/Bridge/SOLIDWORKS; для единого каталога логов не задавать переменные диагностической изоляции ни в окружении UI, ни при запуске SOLIDWORKS (либо задать `SOLIDPILOT_DIAGNOSTICS_DIR` в **обоих** окружениях запуска).

Я останавливаюсь и жду вашего решения по deployment установленных компонентов и дальнейшему этапу.
