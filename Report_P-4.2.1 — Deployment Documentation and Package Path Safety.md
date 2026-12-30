# Report P-4.2.1 — Deployment Documentation and Package Path Safety

**Статус:** ЗАДАЧА ВЫПОЛНЕНА (узкое корректирующее изменение: документация запуска и reparse-point защита `PackageRoot`; состав пакета, публикация Host/Bridge и кодовая база не пересматривались). Коммиты не выполнялись. Ожидается независимый анализ — принятие P-4.2 автоматически не предполагается.

---

## 1. Исходный HEAD и состояние Git (до изменений)

- **Исходный `HEAD`:** `2d467f7c8f5c5678bfa7e1875e5fb04f9249071c` (`2d467f7 Report_P-4.2` — коммит пользователя, в котором лежат и `Report_P-4.2 — Bridge Deployment Packaging.md`, и `scripts/New-SolidPilotDeploymentPackage.ps1` — проверено `git show --stat HEAD` и `git ls-files scripts/`).
- **Ветка:** `main`.
- **Исходный `git status --short --untracked-files=all`:** **пустой вывод** (рабочее дерево полностью чистое, ни staged, ни unstaged, ни untracked файлов).
- Существующий пакет на диске: `artifacts\package\SolidPilot` (45 файлов, SHA-256 manifest `4bc74382838fbd93092fb799eb513ec0c159ba47d674b699ce584d85228c126f`).

Прочитано/сверено до правок: `Report_P-4.2 — Bridge Deployment Packaging.md`, `scripts/New-SolidPilotDeploymentPackage.ps1`, `src/SolidPilot.UI/Ipc/HostProcessManager.cs` (`StartHostAsync` и `ResolveHostExecutablePath`), `MainWindow.xaml.cs` (`EnsureHostAndConnectionAsync`, `StartHostButton_Click`), `BridgeProcessController.cs` (путь к Bridge от exe Host). Существующей самостоятельной deployment-инструкции (README/DEPLOYMENT) в корне репозитория нет — поэтому по §3.2 создан отдельный небольшой документ. Исторический `Report_P-4.2` не переписывался и не менялся.

---

## 2. Список изменённых и созданных файлов

**Изменён ровно 1 tracked файл** (`git diff --stat`: `1 file changed, 66 insertions(+), 0 deletions(-)`):
1. `scripts/New-SolidPilotDeploymentPackage.ps1` — только добавление двух функций проверки reparse points (`Test-ReparsePointAttribute`, `Assert-PackageRootReparseSafe`) и двух точечных вызовов защиты в существующие `Assert-SafePackagePath` и `Reset-OwnedPackageDirectory` (+66 строк, 0 удалённых строк — вся прежняя логика путей, публикации, копирования, манифеста и маркеров сохранена дословно).

**Созданы 2 новых файла документации в корне репозитория:**
1. `Deployment Package.md` — небольшой операционный документ: структура пакета, фактические правила поиска Host в коде UI, зачем задавать `SOLIDPILOT_HOST_EXE`, примеры запуска из PowerShell и их объяснение.
2. `Report_P-4.2.1 — Deployment Documentation and Package Path Safety.md` — этот отчёт.

**Вне репозитория (для тестов и логов, не в Git):**
- Тестовый стенд: `%LOCALAPPDATA%\Temp\sp-p421-test-harness\run-reparse-tests.ps1` (ASCII).
- Логи результатов: `%LOCALAPPDATA%\Temp\sp-p421-logs\` (`reparse-tests.log`, `e2e-junction.log(.err)`, `e2e-symdir.log`, `e2e-parent-junction.log`, `e2e-marker-symlink.log` и др.).
- Существующий пакет в `artifacts\package\SolidPilot` **не изменялся** (проверено: 45 файлов, SHA-256 manifest прежний `4bc74382838fbd93092fb799eb513ec0c159ba47d674b699ce584d85228c126f`).

---

## 3. Описание уточнённой инструкции запуска UI / Host (по фактическому коду)

### Фактический механизм запуска Host, подтверждённый чтением `HostProcessManager.cs`
- **`SOLIDPILOT_HOST_EXE` (приоритет 1, строки 752–761):** если переменная задана (не пустая), проверяется `File.Exists(overridePath)`. Существует → возвращается `Path.GetFullPath(overridePath)`. Не существует → **немедленно бросается `FileNotFoundException("Host не найден по SOLIDPILOT_HOST_EXE.", overridePath)`** — fallback на `src/...` при заданной переменной не выполняется.
- **Fallback без переменной (строки 763–786):** базовый путь — `AppDomain.CurrentDomain.BaseDirectory` (каталог самого exe UI). Конфигурация `Release` выбирается только если путь `BaseDirectory` содержит подстроку `\Release\` (иначе `Debug`, и проверяется и вторая конфигурация). Затем в цикле вверх по всем родительским папкам ищется `src\SolidPilot.ApplicationHost\bin\<config>\net10.0\SolidPilot.ApplicationHost.exe`. Первый найденный возвращается.
- **Поведение при отсутствии Host (строки 788–789, 249, 262–295):** если ни переменная, ни fallback не нашли exe — выбрасывается `FileNotFoundException("Не найден исполняемый файл SolidPilot.ApplicationHost.exe...")`. Бросок происходит в `StartHostAsync` на строке 249 **до** создания Job Object и `CreateProcess` — процесс Host физически не создаётся. В UI `MainWindow` обработчики (`StartHostButton_Click` и др.) перехватывают исключение в `catch`, выводят в журнал окна `ОШИБКА запуска Host/IPC: ...` и оставляют Host/IPC в статусе незапущен/отключено, не закрывая окно UI.

### Что документировано в `Deployment Package.md`
- **Структура плоского пакета:** `SolidPilot.UI.exe` и `SolidPilot.ApplicationHost.exe` лежат прямо в `<PackageRoot>/` рядом; Bridge лежит в `<PackageRoot>/integrations/solidworks/bridge/`. Структура в документе проверена по реальному каталогу `artifacts/package/SolidPilot` (все перечисленные файлы присутствуют, всего 45 файлов).
- **Необходимость задать `SOLIDPILOT_HOST_EXE` при запуске из плоского пакета:** явно записано, что существующий fallback ориентирован на дерево исходников `src\SolidPilot.ApplicationHost\bin\...` и **не обеспечивает автоматическое обнаружение Host в плоском deployment package**. Отдельно указано, что при размещении плоского пакета внутри подпапки исходного checkout fallback вверх по дереву может найти чужую dev-сборку Host из `bin` (у которой нет штатного Bridge рядом) — явная установка `SOLIDPILOT_HOST_EXE` гарантирует запуск именно Host из пакета, а значит правильный относительный путь к Bridge (`Environment.ProcessPath` самого exe Host → `<PackageRoot>\integrations\solidworks\bridge\`).
- **Пример PowerShell (проверен на пакете и парсером):**
  ```powershell
  Set-Location "C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot"
  $env:SOLIDPILOT_HOST_EXE = (Resolve-Path ".\SolidPilot.ApplicationHost.exe").Path
  Start-Process ".\SolidPilot.UI.exe"
  ```
  Добавлен также эквивалентный вариант с переменной `$pkg` через `Join-Path` и `Start-Process -FilePath ... -WorkingDirectory $pkg` без смены текущего каталога.
- **Фактические пояснения к примеру, сверенные с кодом:**
  - Переменная `$env:SOLIDPILOT_HOST_EXE` задаётся **только в окружении текущего процесса PowerShell** (`Process` scope) — постоянные пользовательские или системные переменные не меняются (`setx`/`SetEnvironmentVariable(...,'User'|'Machine')`/реестр не используются), при закрытии этого окна PowerShell настройка исчезает.
  - `Start-Process` (без `-UseNewEnvironment`) передаёт дочернему процессу окружение вызывающего PowerShell — поэтому `SolidPilot.UI.exe` получает значение и `Environment.GetEnvironmentVariable("SOLIDPILOT_HOST_EXE")` внутри процесса UI находит именно этот exe.
  - Результат выполнения `(Resolve-Path ".\SolidPilot.ApplicationHost.exe").Path` реально проверен в каталоге `artifacts/package/SolidPilot` без запуска каких-либо exe: вернул `C:\Users\v.belov\source_work\SwPilot\work\artifacts\package\SolidPilot\SolidPilot.ApplicationHost.exe`, `File.Exists == True`, совпадение с `Path.GetFullPath` == `True` — точный формат для `ResolveHostExecutablePath`.
  - Указано, что дальше UI по кнопке `Start Host` сам запускает Host через `CreateProcess` с `--pipe "<IpcDefaults.PipeName>"` (`SolidPilot.ApplicationHost.ipc.v1`, совпадает с дефолтным pipe Host) и рабочим каталогом = папка exe Host; Bridge находится от каталога exe Host и пяти файлов комплектации, автоперезапуск Bridge не вводится.
- **Чего в документации/скриптах нет:** никакого installer, никакой автоматической установки переменной окружения системы/пользователя, никакого изменения `HostProcessManager.cs`.

---

## 4. Описание проверки reparse points в packaging script

### Реализация
Добавлены две небольшие функции (строго на BCL, без собственной сложной системы разрешения путей и без перехода по ссылкам):

1. **`Test-ReparsePointAttribute([string]$path)`** — проверяет признак `FileAttributes.ReparsePoint` через `[IO.File]::GetAttributes($path)`.
   - Проверено на реальных объектах до интеграции: для обычной папки возвращает `Directory` (бит `ReparsePoint` = 0), для junction — `Directory, ReparsePoint` (бит `ReparsePoint` = 1).
   - Вызов `File.GetAttributes` опрашивает атрибуты самого элемента пути (не входит в целевой каталог ссылки и не перечисляет его содержимое). Отсутствие самого элемента (`FileNotFoundException`/`DirectoryNotFoundException`) возвращает `false` (элемент ещё не существует — не reparse point). Любая другая ошибка чтения атрибутов (например отказ в доступе/ошибка IO) **не игнорируется**, а выбрасывает ошибку вверх (Fail-Closed) — при неопределённости проверки очистка не разрешается.
2. **`Assert-PackageRootReparseSafe([string]$targetFull, [string]$allowedRoot)`** — отказывает (`throw`) до любого удаления/перезаписи, если reparse point обнаружен хотя бы в одном из четырёх требуемых мест (§4):
   - **Компоненты пути `PackageRoot` внутри разрешённого корня (включая сам разрешённый корень, все существующие промежуточные сегменты и сам существующий `PackageRoot`):** путь разбивается на сегменты от `$allowedRoot` до `$targetFull` включительно, формируется цепочка путей `$current` от корня вниз; для каждого пути в цепочке вызывается `Test-ReparsePointAttribute` — при наличии junction/symlink выбрасывается ошибка с указанием конкретного пути-компонента (`REFUSING PackageRoot reparse point (junction/symlink) at path component '...'. No cleanup or file writes performed.`). Для несуществующих нижних сегментов `Test-ReparsePointAttribute` возвращает `false` и проход просто продолжается по строковому дереву без перехода в ссылку.
   - **Родительский каталог, содержащий ownership marker:** `$markerParent` вычисляется через `Get-OwnershipMarkerPath` → `Split-Path -Parent` и проверяется явно отдельным условием (`ownership-marker parent directory is a reparse point`).
   - **Сам ownership marker, если он уже существует:** вызывается `Test-ReparsePointAttribute $markerPath` — файл-символическая ссылка обнаруживается до чтения маркера и до `[IO.File]::WriteAllText($markerPath, ...)`, поэтому скрипт ни не очистит целевой каталог по подсунутому маркеру-ссылке, ни не перезапишет файл, на который указывает symlink маркера.

### Точки вызова (два барьера)
- **Ранний барьер в `Assert-SafePackagePath`:** сразу после прежних проверок допустимости пути (те же ограничения `<RepoRoot>\artifacts` / `%TEMP%`, reserved leaf, forbidden folders — не менялись) вычисляется `$allowedRoot` (`<RepoRoot>\artifacts` или `$tempFull`) и вызывается `Assert-PackageRootReparseSafe $full $allowedRoot` **до `return $full`**. В основном потоке скрипта `Assert-SafePackagePath` выполняется до вычисления версий SDK, создания staging и любого `dotnet publish`/копирования/очистки — поэтому при reparse point работа обрывается сразу в начале (exit `1`, до публикации и до любых записей в пакет или маркер).
- **Непосредственный барьер в `Reset-OwnedPackageDirectory`:** первым действием нормализуется `$targetFull = [IO.Path]::GetFullPath($targetFull).TrimEnd('\')` и вызывается `Assert-PackageRootReparseSafe $targetFull (Split-Path -Parent $targetFull)` (проверяет сам `PackageRoot`, родительский каталог маркера и сам маркер) **до** `Test-Path`/`Get-ChildItem`/`Remove-Item`/`New-Item`/`WriteAllText`. Это повторная проверка непосредственно перед деструктивными действиями — защита даже если функция вызывается напрямую или ссылка появилась между ранним барьером и очисткой.

Прежние механизм ownership marker и все ограничения допустимых `PackageRoot` сохранены без ослаблений.

---

## 5. Проверенные сценарии и результаты

### Методика выполнения тестов
- Все сценарии выполнены **только в изолированных временных каталогах**:
  - функциональные тесты — в `%TEMP%` с длинным (не 8.3) префиксом `C:\Users\v.belov\AppData\Local\Temp\sp-p421-reparse-tests-<guid>` (эта форма передана в параметр `$tempRoot` функций, чтобы `$env:TEMP` в форме 8.3 `V59CA~1.BEL` с символом `~`, ломающим `Remove-Item` в PS 5.1, не влиял на пути функциональных тестов); никакие пользовательские данные не использовались;
  - end-to-end тесты самого скрипта — в изолированных каталогах `<RepoRoot>\artifacts\package\p421-e2e-<guid>` (пути без `~`, внутри разрешённого `artifacts`, поэтому отказ происходит именно на проверке reparse points, а не на проверке префикса).
- Функции загружались в тестовый процесс **непосредственно из AST реального файла скрипта** (`FunctionDefinitionAst.Extent.Text` через `Parser::ParseFile` + `Invoke-Expression`), основной поток скрипта при этом не выполнялся; скриптовые переменные `$script:MarkerFileName` и `$script:MarkerContent` взяты regex-парсингом из того же файла скрипта.
- При удалении ссылок в стенде в конце тестов ссылки удалялись **не-рекурсивно как сами reparse points** (`[IO.Directory]::Delete($link, $false)` / `[IO.File]::Delete($link)`), а перед удалением тестовых корневых папок стенд проверял, что внутри не осталось ни одного элемента с `FileAttributes.ReparsePoint` (иначе рекурсивное удаление не запускалось бы). Все тестовые каталоги удалены полностью (`Removed root ...: True` для обоих корней).

### Фактический результат прогона стенда
- Команда: `powershell.exe -NoProfile -File "%LOCALAPPDATA%\Temp\sp-p421-test-harness\run-reparse-tests.ps1"` (без `-ExecutionPolicy Bypass`).
- Итоговый вывод: **`SUMMARY: passed cases=10 failed cases=0`**, **exit code = `0`** (лог `sp-p421-logs\reparse-tests.log`).
- Повторные прогоны стенда детерминированы — стенд запускался после отладки самого стенда и дал одинаковый зелёный результат; старый пакет `artifacts/package/SolidPilot` остался нетронутым (`Existing real package still intact: True`, 45 файлов, тот же SHA-256 manifest `4bc743...`).

| Сценарий | Тест | Фактический результат |
|---|---|---|
| **Обычный каталог `PackageRoot` без reparse points** (первое создание + повторная подготовка/очистка без полной публикации) | `R1` | **PASS.** Создание новой папки прошло, маркер создан и не является reparse point; после помещения файлов (`payload.txt`, `sub/inner.txt`) повторный `Assert-SafePackagePath` и повторный `Reset-OwnedPackageDirectory` отработали штатно: папка пересоздана пустой, маркер валиден. Полная публикация Host/Bridge не выполнялась. |
| **`PackageRoot` — junction** (на функциональном уровне) | `R2a` | **PASS.** И `Assert-SafePackagePath`, и прямой вызов `Reset-OwnedPackageDirectory` выбросили ошибку `reparse point` в компоненте `pkg-junc-root`. Целевой каталог за junction не изменён: файл `keep.txt` с исходным текстом `KEEP-R2` на месте, лишних файлов/маркеров в нём нет (`Count == 1`). |
| **`PackageRoot` — junction** (end-to-end реальный процесс скрипта с `-PackageRoot`) | `R2b` | **PASS.** `powershell.exe -NoProfile -File <script> -PackageRoot <junction>` вернул **exit code `1`**. В логе есть сообщение `reparse point`, а строки `Stage 1/6` **нет** (`beforePublish=True`) — то есть скрипт упал **до** `dotnet publish` и **до** очистки/копирования. Целевой каталог за junction остался с одним неизменным `keep.txt`. |
| **`PackageRoot` — directory symbolic link** (на функциональном уровне) | `R3a` | **PASS.** Оба вызова функций отвергли символьную ссылку как `reparse point` (создание dir symlink в среде работает — сценарий выполнен реально); папка-цель за ссылкой не изменилась (`keep.txt` = `KEEP-R3`, файлов в цели 1). |
| **`PackageRoot` — directory symbolic link** (end-to-end скрипт) | `R3b` | **PASS.** Процесс скрипта вернул **exit code `1`**, в логе `reparse point` и нет `Stage 1/6` (отказ до публикации и до очистки), `keep.txt` в цели неизменён. |
| **Родительский каталог `PackageRoot` — junction** (функциональный и end-to-end) | `R4a`, `R4b` | **PASS (оба).** Цель внутри каталога через junction-родителя (`...\parent-link-junc\pkg-child`) отклонена: функции выбросили `reparse point`; end-to-end скрипт вернул **exit code `1`** с `reparse point` в логе и **без `Stage 1/6`**. В настоящей целевой папке `real-parent/pkg-child` контрольный файл `keep-child.txt` не удалён и его содержимое неизменно, а файл маркера `.pkg-child.solidpilot-package.marker` в реальном родителе **не создан**. |
| **Родительский каталог `PackageRoot` — directory symlink** | `R4c` | **PASS.** Дополнительный случай именно символьной ссылки каталога в родителе пути: `Assert-SafePackagePath` выбросил `reparse point`. |
| **Существующий ownership marker — reparse point (file symlink)** (функциональный уровень) | `R5a` | **PASS.** Маркер создан как символическая ссылка на обычный файл, причём **содержимое того файла заранее равно валидному тексту маркера** (то есть без проверки reparse ссылка бы прошла проверку текста маркера и вызвала бы удаление payload в пакете и перезапись файла-цели!). Скрипт функции выбросили ошибку `ownership marker is a reparse point`. Файл `payload.txt` в непустом `PackageRoot` сохранён, `LastWriteTimeUtc` файла-цели ссылки **не изменился** (`mtimeBefore == mtimeAfter` — файл-цель не перезаписывался через ссылку). |
| **Существующий ownership marker — file symlink** (end-to-end скрипт) | `R5b` | **PASS.** Реальный процесс скрипта вернул **exit code `1`** с точным сообщением `ownership marker is a reparse point` и **без `Stage 1/6`**; `payload.txt` на месте, `LastWriteTimeUtc` файла-цели маркера-ссылки не изменился. |

Проверки документации и синтаксиса, выполненные фактически:
- Все PowerShell-блоки в `Deployment Package.md` (2 блока) прошли `Parser::ParseFile` с 0 ошибок (блоки извлекались и проверялись скриптом, `rc=0`).
- Ключевое выражение `(Resolve-Path ".\SolidPilot.ApplicationHost.exe").Path` реально выполнено (без `Start-Process`, без запуска процессов) в каталоге `artifacts/package/SolidPilot` — вернул существующий полный путь, проходящий проверки `File.Exists` и `Path.GetFullPath`.

### Честное раскрытие промежуточных ошибок только в тестовом стенде (не в скрипте)
Первые два запуска стенда падали/завершались преждевременно из-за ошибок в коде самого стенда (не production-скрипта):
1. В стенде стоял `exit` внутри блока `finally`, который в PowerShell перекрывает непойманное исключение из `try` и возвращает указанный код — исправлено переносом `exit` за пределы `finally` и добавлением `catch` с печатью стека.
2. При загрузке функций из AST скрипта в отдельный процесс стенда не была задана `$script:Utf8NoBom` (в оригинале это script-scope переменная, инициализируемая в шапке скрипта) — отсюда временный `ArgumentNullException/MethodInvocationException` на `WriteAllText` с кодировкой. После инициализации `$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)` в стенде весь production-путь отработал без единого сбоя (10/10 зелёных).
В production-скрипт `New-SolidPilotDeploymentPackage.ps1` из-за этих причин никаких правок, кроме описанных reparse-функций, не вносилось.

---

## 6. Непроверенные сценарии и причины

Следующее фактически **не проверялось** (и не заявляется как проверенное):

1. **Dangling reparse points (junction/symlink, указывающие на несуществующий целевой путь):** при попытке создать junction с несуществующим `-Target` штатный cmdlet Windows PowerShell 5.1 `New-Item -ItemType Junction` вернул ошибку `Cannot find path ... because it does not exist` (проверено на отдельном пробнике в `%TEMP%`, который удалён). Сценарий с «битой» ссылкой в этом окружении стандартным способом создан не был, поэтому **отдельно как созданная ссылка с отсутствующей целью не проверялся**. Замечание по коду: `Test-ReparsePointAttribute` использует `File.GetAttributes` с перехватом только `FileNotFoundException`/`DirectoryNotFoundException` — `File.GetAttributes` опрашивает атрибуты самого reparse point элемента, а не его цели, но фактический прогон на созданной битой ссылке в рамках этой задачи не выполнялся (не заявляю его успешным).
2. **Reparse points ВЫШЕ разрешённого корня (выше `<RepoRoot>\artifacts` или выше `$tempRoot`)**, например если сам каталог `work` или родительский каталог `Temp` является junction: по формулировке задания проверялись «существующие компоненты пути PackageRoot **внутри разрешённого корня**» (плюс сам разрешённый корень), родитель маркера и сам маркер — именно этот охват реализован и проверен. Компоненты выше `$allowedRoot` дополнительно не перебираются (ограничение scope задачи).
3. **Репетиция обычного повторного полного пакета с повторной `dotnet publish` Host и Bridge:** намеренно **не выполнялась**, так как §6 п. 4 разрешает повторную проверку обычного сценария именно *«если это возможно без повторной полной публикации Host и Bridge»*, а §6 последним абзацем запрещает выполнять повторную полную публикацию без технической необходимости. Вместо неё проверен сам этап очистки/пересоздания (`Reset-OwnedPackageDirectory`) дважды подряд на обычной изолированной папке (`R1`), а целостность ранее собранного пакета проверена отдельно (45 файлов, неизменный SHA-256 manifest `4bc743...`).
4. **Живой запуск UI/Host/Bridge из пакета по написанной инструкции:** сами `SolidPilot.UI.exe`, `SolidPilot.ApplicationHost.exe` и `SolidPilot.Pil.Bridge.exe` не запускались — задача только документирует запуск, а запуск Host создаёт процесс, pipe-сервер, SQLite/CM обращения (по ограничениям §5 боевую БД, CM, реестр не трогать). Документация сверена построчно с фактическим кодом `HostProcessManager.cs`/`MainWindow.xaml.cs`/`BridgeProcessController.cs`, а пример пути проверен вызовом `Resolve-Path` без запуска процессов.
5. **Жёсткие ссылки (hardlinks) на файлы:** не проверялись, потому что hardlink не является reparse point (у них `FileAttributes.ReparsePoint` отсутствует по определению Windows). Задача ограничена именно reparse points (junction/symlink) — scope не расширялся.

---

## 7. Результаты PowerShell syntax validation

- Команда проверки: `[System.Management.Automation.Language.Parser]::ParseFile('...\scripts\New-SolidPilotDeploymentPackage.ps1', [ref]$null, [ref]$errs)` в Windows PowerShell 5.1 (`powershell.exe -NoProfile -Command ...`).
- Результат: **`Parser::ParseFile: 0 syntax errors`**, процесс завершился с **exit code `0`** (повторно выполнено после всех правок скрипта — финальная версия).
- Скрипт остаётся на 100% ASCII (0 символов с кодом > 127) без UTF-8 BOM — не зависит от ANSI-кодовой страницы Windows PowerShell 5.1.
- Дополнительно PowerShell-блоки в новой документации `Deployment Package.md` (2 блока) проверены тем же парсером — 0 ошибок (`rc = 0`).

---

## 8. Результаты `git diff --check`

- Выполнена команда `git diff --check` после всех изменений скрипта (и после записи отчёта — повторялась перед финальным статусом).
- Фактический **exit code = `0`**, вывод пустой (нет trailing whitespace, пробельных конфликтов или ошибок форматирования diff).

---

## 9. Конечный Git status

Ветка `main`, локальный `HEAD` не менялся: **`2d467f7c8f5c5678bfa7e1875e5fb04f9249071c`** (`2d467f7 Report_P-4.2`).

Итоговый `git status --short` (после записи всех трёх файлов этой задачи — проверено фактической командой):
```
 M scripts/New-SolidPilotDeploymentPackage.ps1
?? "Deployment Package.md"
?? "Report_P-4.2.1 — Deployment Documentation and Package Path Safety.md"
```
- Ни один другой tracked файл не изменён (`git diff --stat` показывает только `scripts/New-SolidPilotDeploymentPackage.ps1 | 66 +++...`).
- Существующий пакет в `artifacts/package/SolidPilot` не менялся (45 файлов, SHA-256 manifest = `4bc74382838fbd93092fb799eb513ec0c159ba47d674b699ce584d85228c126f`).
- Тестовых корневых папок в `%TEMP%` или в `artifacts/package/` от наших тестов не осталось (проверено `Removed root ...: True`).

---

## 10. Подтверждение, что запрещённые компоненты не изменялись (§5)

Выполнена проверка `git diff --exit-code` (вернула `0`, пустой diff) по путям:
- `src/` целиком — включая `HostProcessManager.cs`, `BridgeProcessController.cs`, `Program.cs` Host, WPF UI, IPC, Pairing, security contracts, криптографию — **0 изменений**;
- `integrations/` целиком — включая Bridge relay/lifecycle (`.cs`), AddIn, `.csproj` и тестовые проекты — **0 изменений**;
- `SolidPilot.sln` и все `.csproj` — **0 изменений**, новых проектов и NuGet-зависимостей нет;
- `_V1.md` (D.1.6, T1/T2, P-1, P-3.1), `CLAUDE.md`, `PROGRESS.md`, исторический `Report_P-4.2 — Bridge Deployment Packaging.md` — **0 изменений**;
- CLSID AddIn не трогался (файлы AddIn вообще не в diff).

Также подтверждено:
- **Состав и структура deployment package не изменялись** (скрипт копирует точно те же наборы файлов, manifest тот же; существующий пакет в `artifacts` вообще не пересобирался и остался прежним побайтово по manifest). Runtime checksum verification в Host не добавлялся.
- **Способ публикации Host и Bridge в скрипте не менялся** (`dotnet publish` с теми же аргументами и `-o` staging — строки публикации в diff отсутствуют).
- Installer и автоматическое изменение переменных окружения системы/пользователя не добавлялись.
- Реальные SOLIDWORKS/COM/Registry/Credential Manager операции не выполнялись. Боевая SQLite БД не открывалась: проверены только внешние метаданные `FileInfo` — `Length = 36864`, `LastWriteTimeUtc = 2026-12-26T11:08:07.2462756Z` (неизменны). Процессы UI/Host/Bridge нами не запускались (проверено `Get-Process` — таких процессов нет).
- Существующие пользовательские файлы или произвольные каталоги не удалялись (негативные тесты специально доказали, что при reparse/чужих маркерах скрипт не удаляет и не перезаписывает ничего).

---

## 11. Подтверждение отсутствия commit/push

- `commit`, `push`, `merge`, `fetch`, `pull` и любые remote Git операции **не выполнялись**.
- Локальный `HEAD` до и после работы одинаков: `2d467f7c8f5c5678bfa7e1875e5fb04f9249071c`, ветка `main`.
- Все изменения оставлены в рабочем дереве без staged/коммитов для независимого анализа пользователем.

По правилу остановки §8 после этого отчёта работа останавливается: **P-5 не начинается, другие задачи не выполняются, автоматическое принятие P-4.2 или P-4.2.1 не предполагается** — ожидается независимый анализ отчёта и изменений пользователем.
