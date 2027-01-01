PHASE 0 — Read-Only Preflight Report (P-10.1B)

Phase 0 выполнен строго в режиме инспекции (L0) и остановлен. Ничего не скачивалось, не устанавливалось, не конфигурировалось и не запускалось (MCP-серверы и тестовые сессии не запускались; claude mcp list/get не вызывались, так как они делают health-check серверов). Файлы на диске не создавались — отчёт Phase 0 выдан здесь. К Phase 1 и далее без вашего явного разрешения на конкретную фазу не перейду.

1. Результаты инспекции Phase 0 (пункты 1–10 постановки)

№: 1
Проверка: Working directory и идентичность репозитория
Фактический результат (VERIFIED): CWD и git rev-parse --show-toplevel = C:/Users/v.belov/source_work/SwPilot/work, в корне есть
  SolidPilot.sln. Локальная ветка main, локальный HEAD = f0c2c649d77926aad5b69fbc3cf4327a0c4b5549 (последний коммит f0c2c64 P-10.1A — вы
  уже закоммитили отчёт P-10.1A). git status --short пуст на старте и после инспекции (clean).
────────────────────────────────────────
№: 2
Проверка: Текущие CLAUDE.md и DECISIONS.md
Фактический результат (VERIFIED): CLAUDE.md (56 720 B, SHA-256 3755f946…1fbaf, §§1–18 включая §15 иерархию, §16 DB-AUTH-1, §17 роли, §18
  CI); DECISIONS.md (129 775 B, SHA-256 9ff9cef3…d818) — ACCEPTED: D-01, D-02, D-04…D-10, DB-AUTH-1, Q-8 (по P-10.5 (Q-8) — Mutating
  Operations Safety Foundation); Q-3, Q-4 = SUPERSEDED.
────────────────────────────────────────
№: 3
Проверка: Версия Claude Code
Фактический результат (VERIFIED): 2.1.358 (claude.exe --version → 2.1.358 (Claude Code), rc=0). Бинарник
  C:\Users\v.belov\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe (нативный exe через npm-обёртку claude.CMD).
────────────────────────────────────────
№: 4
Проверка: MCP capabilities и CLI-опции
Фактический результат (VERIFIED): Локальная справка (rc=0) подтвердила: claude mcp add (транспорты stdio, sse, http; --scope default
  local), claude mcp add-json (JSON string или - через stdin; default scope local), флаги запуска --mcp-config («JSON files or strings»),
  --strict-mcp-config (игнорирует все другие MCP-конфиги кроме --mcp-config), --settings (JSON string или файл), --permission-mode
  (acceptEdits, auto, bypassPermissions, manual, dontAsk, plan), --permission-prompts (host/none — в none всё, требующее промпта,
  авто-отклоняется), --disallowedTools, --tools, -p/--print, --output-format (text/json/stream-json), --no-session-persistence (работает
  только с --print — отключает сохранение сессии на диск!), --debug-file <path>.
────────────────────────────────────────
№: 5
Проверка: Существующие регистрации MCP (без изменений)
Фактический результат (VERIFIED): Проектный .mcp.json (tracked, SHA-256 760a6a18…cb20) содержит только swapi (stdio через dotnet
  ...Swapi.Mcp.dll). .claude/settings.local.json (SHA-256 9deb3d49…b93f0) содержит только enabledMcpjsonServers: ["swapi"] и allow на
  mcp__swapi__search_symbols. .claude/settings.json отсутствует. В ~/.claude.json верхнего ключа mcpServers нет; в двух записях projects
  для пути проекта (C:/Users/... и c:/Users/...) mcpServers пусты, enabledMcpjsonServers = []. Пользовательский ~/.claude/settings.json
  не тронут (defaultMode auto, ANTHROPIC_BASE_URL = https://api.kimi.ai/coding/).
────────────────────────────────────────
№: 6
Проверка: Не раскрытие credentials
Фактический результат (VERIFIED): Значения ANTHROPIC_API_KEY и любых токенов не читались/не выводились. Windows Credential Manager не
  вызывался.
────────────────────────────────────────
№: 7
Проверка: Архитектура и prerequisites Windows
Фактический результат (VERIFIED): Windows 10 build 19045, архитектура AMD64 (PROCESSOR_ARCHITECTURE = AMD64). Docker — нет (which None,
  пути Docker Desktop не существуют); Go — нет; gh — нет; dotnet — есть (C:\Program Files\dotnet\dotnet.EXE, ранее проверенный список
  runtimes включает .NET 10.0.16); node v24.20.0 — есть; curl.exe — есть. Для нативного Go-бинарника (CGO_ENABLED=0) ни Docker, ни Go, ни
  Node не нужны.
────────────────────────────────────────
№: 8
Проверка: Установлен ли уже официальный GitHub MCP Server
Фактический результат (VERIFIED): Нет. which(github-mcp-server) и github-mcp-server.exe = None; верхнеуровневая проверка C:\Program
  Files, C:\Users\v.belov\Downloads, %LOCALAPPDATA%, %TEMP% по маске *github*mcp* — пусто (C:\Tools и C:\Users\v.belov\Tools не
  существуют).
────────────────────────────────────────
№: 9
Проверка: Возможность временной изолированной MCP-конфигурации без изменения постоянных настроек
Фактический результат (VERIFIED): Да, технически поддерживается и проверено по локальному --help: передача JSON сервера прямо в
  --mcp-config (строкой) + --strict-mcp-config не требует записи в .mcp.json или ~/.claude.json, а --settings '<JSON permissions>' задаёт
  правила только на время процесса. Постоянные файлы настроек менять не нужно вообще.
────────────────────────────────────────
№: 10
Проверка: Поддержка текущей версией требуемого stdio и временных опций
Фактический результат (VERIFIED): Подтверждено (VERIFIED): Claude Code 2.1.358 поддерживает stdio MCP (в этой сессии уже работает
  локальный stdio сервер swapi через gateway KIMI.AI). Важное поведение -p/--print из локальной справки: workspace trust dialog
  пропускается при -p или не-TTY stdout; но так как мы используем --strict-mcp-config (без .mcp.json), независимых серверов из репо не
  поднимается, а --permission-mode dontAsk / --permission-prompts none блокирует всё неразрешённое без промптов.

Дополнительно для Phase 2 и Phase 6 (read-only факты, проверенные сейчас)

- Каталог docs/reports/ по-прежнему отсутствует (docs/ вообще не существует, проверено os.path.exists/isdir). По D-06 пустые каталоги заранее не создаются. Для будущего отчёта Phase 6 с точным именем Report P-10.1B — Controlled GitHub MCP Setup & Verification.md предлагаю по умолчанию сохранить его в корне рабочей копии (как отчёты P-10.1 и P-10.1A) либо вы сами заранее создадите docs/reports/ и укажете этот путь при разрешении Phase 6 (при разрешении Phase 6 создавать каталог агентом только если прямо указано в вашем разрешении). Путь прошу подтвердить в вопросе ниже.
- Проверка прав fine-grained PAT под выбранные toolsets (подготовка к Phase 2):
  - В постановке Phase 2 задан набор для оценки: Metadata: Read-only, Contents: Read-only, Issues: Read-only, Pull requests: Read-only, Actions: Read-only (без любых Write/Admin).
  - Официальная страница GitHub Docs https://docs.github.com/en/rest/authentication/permissions-required-for-fine-grained-personal-access-tokens (GET HTTP 200, дата обращения 2027-01-01) в таблице endpoints подтверждает уровень read (fine-grained PAT) для используемых REST-операций: GET /repos/{owner}/{repo}/contents/{path}, GET .../commits, GET .../commits/{ref}, GET .../branches, GET .../issues, GET .../pulls, GET .../actions/workflows. Заголовок X-Accepted-GitHub-Permissions на 6 анонимных GET (16:06:46–16:06:48Z, все HTTP 200) не возвращается (None — он отдаётся на аутентифицированных вызовах).
  - Соответствие конкретных прав этим 5 категориям для консолидированных методов issues/actions_get проверяется практически на Phase 4 фактическими чтениями; если какой-то отдельный read-метод вернёт 403 по правам — фиксируем FAIL/NOT AVAILABLE для этого метода с записью его названия, не запрашивая автоматически более широких прав (прямое правило Phase 4).

Параметры состояния на конец Phase 0

- branch: main · Verified Code HEAD: f0c2c649d77926aad5b69fbc3cf4327a0c4b5549 (working tree state: clean).
- Execution baseline: отдельный SHA в задании не указан; зафиксирован локальный HEAD на старте f0c2c649d77926aad5b69fbc3cf4327a0c4b5549 (совпадает с Verified Code HEAD).
- GitHub main (привязка к SHA): в Phase 0 живой branch-tip SHA отдельно не запрашивался (6 анонимных GET в 16:06:46–16:06:48Z делались только для проверки заголовков прав); на предыдущем этапе P-10.1A (14:55:19Z) GitHub main был 1a51706b00f5b49103549b9444c05ba0aedbd1e1 (REPORTED об измерении того времени, не текущий факт Phase 0). Точный SHA main будет измеряться через GitHub MCP на Phase 4.
- Контрольные хэши неизменности до/после Phase 3–5 (будут перепроверены): CLAUDE.md 3755f946…, DECISIONS.md 9ff9cef3…, .mcp.json 760a6a18…, .claude/settings.local.json 9deb3d49…, ~/.claude/settings.json 8fa36013…, плюс MCP-секции ~/.claude.json (mcpServers отсутствует/пуст во всех записях). Временные файлы и логи планируются только вне репозитория.

---

2. Точный предлагаемый план установки и конфигурации (по фазам с барьерами согласования)

PHASE 1 — Official Binary Acquisition (выполняется только после вашего явного разрешения на Phase 1)

- Целевой релиз (закреплённый): v2.4.2 официального репозитория github/github-mcp-server (не latest наугад; анонсирован в P-10.1A по GitHub API releases/latest → tag_name: v2.4.2, published_at: 2026-12-22T14:34:40Z, commit 8cdb812846e0f60b09424dcf9f2ce4cc9c12d99f). Перед скачиванием на шаге 1 повторно сверим метаданные именно релиза releases/tags/v2.4.2 через API (digest поля не меняются у уже опубликованного релиза — при несовпадении с сохранёнными ожиданиями стоп).
- Актив для архитектуры AMD64: github-mcp-server_Windows_x86_64.zip (ожидаемый размер 10 060 420 байт, ожидаемый SHA-256 по API digest = 56b1fdcaa3a1cb6b596a8ca22a37e5d597846553ad9b7f551eada6651ad63aa0); файл контрольных сумм github-mcp-server_2.4.2_checksums.txt (ожидаемый размер 824 B, API digest sha256:0d33a1f5b510120c672f3df29c679465afefd1ec66c18b5734609b981d54d4e5).
- Доступность независимо проверяемой контрольной суммы (Phase 1 п.4–5): checksum доступен в двух официальных независимых формах — (а) поле digest в объекте asset GitHub REST API по HTTPS и (б) файл checksums.txt в релизе (его собственный SHA-256 также сверяется с API digest); сверяем все три значения между собой. Поэтому остановка по причине отсутствия checksum не требуется. Дополнительно (информационно, не блокер при совпавших SHA-256) проверим Get-AuthenticodeSignature бинарника и запишем статус подписи (подписан или unsigned — факт).
- Предлагаемый выделенный локальный каталог (вне Git-репозитория и вне Program Files, без UAC):
  C:\Users\v.belov\Tools\github-mcp-server-2.4.2\ (сейчас C:\Users\v.belov\Tools не существует — создаётся чистый путь). Если хотите другой путь (например в %LOCALAPPDATA%\...), укажите его при разрешении Phase 1.
- PATH, Claude Code config и токены: не изменяются и не создаются. После проверки бинарника — STOP и отчёт по 7 обязательным полям Phase 1 п.9 (версия, имя актива, URL, локальный путь к exe, SHA-256, метод проверки, результат) — ожидание разрешения на Phase 2.

PHASE 2 — GitHub Credential Preparation (только после явного разрешения на Phase 2; секрет вводите только вы)

- Что делает агент: на шаге перед созданием токена ещё раз сверяет актуальную модель прав по GitHub Docs и точные inputSchema целевых read-инструментов релиза (из кода v2.4.2), объясняет права простым языком и выдаёт инструкцию создания PAT — никогда не просит вставить токен в чат.
- Настройки токена (создаёт пользователь вручную в GitHub → Settings → Developer settings → Personal access tokens → Fine-grained tokens):
  - Resource owner — ваш аккаунт (Vladislav07);
  - Repository access — Only select repositories → только Vladislav07/Explorer (не All repositories и не пресет всех публичных репозиториев);
  - Repository permissions (объяснение простым языком):
    - Metadata = Read-only (базовое обязательное право — видеть основные сведения о выбранном репозитории; GitHub включает его автоматически);
    - Contents = Read-only (читать файлы, дерево и коммиты/ветки репозитория);
    - Issues = Read-only (читать задачи/Issues и их метаданные);
    - Pull requests = Read-only (читать пул-реквесты и их сведения);
    - Actions = Read-only (читать сведения о workflows и запусках, не запускать их);
  - Никогда не запрашивать: Administration, любые Write/Read and write (Contents write, Issues write, PR write, Workflows write, Actions write и т.п.), Repository creation/deletion, другие репозитории;
  - Expiration: рекомендуется 30 дней (максимум 90), не бессрочный.
- Передача токена (Credential handling proposal):
  - Временная process-level инъекция через окружение вашего PowerShell — без сохранения в постоянные Windows env (setx не используется), без Credential Manager, без .mcp.json/.claude/JSON-файлов и без командной строки с литералом токена (значение токена не лежит в конфигурационных файлах и не передаётся агенту).
  - Вы вводите токен скрыто в своём окне PowerShell (тот же Windows-профиль пользователя); дочерний процесс github-mcp-server.exe, запущенный Claude Code из этого же окна PowerShell, наследует переменную GITHUB_PERSONAL_ACCESS_TOKEN в своём env (сервер нативно читает это имя через Viper — VERIFIED по коду релиза v2.4.2).
  - Почему токен в безопасности: даже если какой-то дочерний процесс унаследует env, этот токен физически не может писать на GitHub (Read-only API права + 1 репозиторий) и умерёт с закрытием вашего окна PowerShell после очистки переменной. Не касаемся существующих CM-записей и не создаём новых хранилищ секретов.
  - После подтверждения вами готовности credentials — STOP и ожидание отдельного разрешения на Phase 3.

PHASE 3 — Isolated MCP Configuration (только после явного разрешения на Phase 3)

- Транспорт и запуск: stdio к проверенному локальному github-mcp-server.exe с флагами --read-only, --toolsets и --lockdown-mode, без api.githubcopilot.com (в конфиге вообще нет URL — только локальный .exe).
- Toolsets — строго по Phase 3 п.4: repos,issues,pull_requests,actions (4 имени — все подтверждены в релизе v2.4.2). Внимание к детали: в server-configuration.md дефолтные toolsets включают context и users — мы их явно заменяем этими 4, и не добавляем toolset git (в котором лежит get_repository_tree), если вы явно не попросите его добавить (см. открытый вопрос Q3 — при вашем желании могу включить git как пятое).
- Ожидаемый read-only список tools/list для этих 4 toolsets в --read-only режиме (VERIFIED по ReadOnlyHint исходников релиза v2.4.2, 26 уникальных имён):
  actions_get, actions_list, get_commit, get_file_blame, get_file_contents, get_job_logs, get_label, get_latest_release, get_release_by_tag, get_tag, issue_read, list_branches, list_commits, list_issue_fields, list_issue_types, list_issues, list_pull_requests, list_releases, list_repository_collaborators, list_tags, pull_request_read, search_code, search_commits, search_issues, search_pull_requests, search_repositories.
  - Жёсткий критерий безопасности: фактический список инструментов, доступных модели клиента, должен быть подмножеством этих 26 имён (допускаю меньше из-за клиентской фильтрации схем/capabilities — но ни одного лишнего или мутирующего имени). 20 write-имён (ниже в deny) должны отсутствовать полностью; также проверяем их отсутствие независимо от серверного --read-only через клиентский deny (чтобы защита не держалась только на серверном флаге и не на названии сервера). Примечание: если в выбранном списке отсутствуют обязательные smoke-инструменты (get_file_contents, list_commits, get_commit, list_branches, list_issues, list_pull_requests, actions_list) — STOP с FAIL/ограничением.
- Изоляция конфигурации и логов (постоянные настройки не меняются):
  - Всё передаётся только командной строке нового изолированного процесса claude (--mcp-config '<JSON>' --strict-mcp-config --settings '<JSON>' --permission-mode dontAsk), плюс временные логи вне репозитория в согласованном каталоге %TEMP%\solidpilot-p101b-mcp\ (сейчас не существует — создаётся при разрешении; в нём лог сервера server.log через серверный флаг --log-file, пишущий только диагностический slog без полезных нагрузок запросов/ответов — --enable-command-logging не включаем, токен в slog старта не пишется по проверенному коду; либо --debug-file Claude Code в тот же каталог — выберу одно основное и второе по необходимости с вашего согласия на путь).
  - --permission-mode dontAsk авто-отклоняет всё, что потребовало бы промпта (нет ни auto-классификатора, ни зависания в ожидании). --strict-mcp-config не поднимает проектный swapi и не трогает ~/.claude.json. Дополнительно deny в --settings содержит все 20 write-инструментов (пересечение с allow пустое — проверено программно).
  - Проверка tools/list выполняется по фактическим вызванным/доступным инструментам клиента (в интерактивной сессии — просмотр инструментов сервера через /mcp + проверка через ToolSearch; в автоматизированном режиме — захват списка mcp__github__* инструментов из сессии/потока событий, без доверия одному UI-ярлыку).
- STOP-гейт Phase 3: после подтверждения старта сервера и списка инструментов — остановка с докладом; переход к Phase 4 только после вашего отдельного подтверждения (и обязательный STOP при обнаружении любого неожиданного инструмента/права).

PHASE 4 — Functional Read-Only Verification (только в изолированном соединении и после явного разрешения)

Для каждого пункта A–E фиксируются: PASS / FAIL / NOT AVAILABLE, точный ресурс, branch/commit SHA, доказательство (реальный факт вызова, ответ/isError, хэши/сравнение с Git, время UTC) и ограничения:

- A. Repository: идентичность Vladislav07/Explorer (корневой листинг через get_file_contents с path корня и явным sha), чтение настроек default_branch — через метаданные репозитория (внимание: в repos toolset нет отдельного инструмента «get repo metadata» с таким именем — список 21 инструмента repos мы проверяли; поле default_branch проверяем доступным инструментом repos, а если он его не возвращает — честно помечаем NOT AVAILABLE через MCP и не компенсируем автоматически широкими правами! Пин ветки main проверяется независимо чтением именно ветки main и её коммитов). Автоматический fallback на master не допускается.
- B. Branch and commit: чтение HEAD ветки main (list_commits с sha: "main", perPage: 1 или get_commit с sha: "main" — верхний коммит даёт точный 40-hex SHA; перекрёстная проверка через list_branches, где есть name == "main"). Фиксация pinned_main_sha и последующие чтения по этому sha.
- C. Repository content: чтение по явному sha = pinned_main_sha файлов CLAUDE.md, DECISIONS.md, PROJECT_BASELINE.md, INTEGRATION_STATUS.md, TECHNICAL_DEBT.md, PROGRESS.md через get_file_contents (path + sha). Большие файлы (>50 000 символов — все перечисленные, кроме, возможно, небольших — ранее замеренные длины: все 6 файлов длиннее 36 000 символов, причём 5 из них >50 000 символов: DECISIONS.md 87 099, PROJECT_BASELINE.md 62 310, INTEGRATION_STATUS.md 68 263, PROGRESS.md 90 229, CLAUDE.md 38 858 — CLAUDE.md меньше 50 000 символов, остальные больше порога!) клиент штатно переложит в локальный файл ~/.claude/projects/.../tool-results/ и даст путь — проверка их содержимого выполняется по этому сохранённому файлу (чтение только внешним контрольным скриптом оператора по указанному клиентом пути, без отключения защит) — в отчёте явно записываем механизм чтения и хэши/размеры. docs/reports/ на GitHub отсутствует (мы проверяли 0 файлов docs/): этот подпункт C («Read relevant docs/reports documents») честно помечается NOT AVAILABLE (path docs/reports/ не существует в main по закреплённому SHA — проверено вызовом get_file_contents с path: "docs/reports" и sha, вернувшим not found, либо по листингу корня) с записью факта, без выдумывания и без подмены корневыми отчётами под видом docs/reports (актуальные отчёты в корне можно прочитать дополнительно, пометив их реальный путь — если это разрешено в постановке).
- D. History: get_commit и list_commits по pinned_main_sha — сверка того, что SHA коммитов и ссылки на файлы соответствуют закреплённому коммиту (сравнение с локальным git show <pinned_sha>:<path>, только если объект этого коммита уже есть в локальном .git — read-only git cat-file/git show без fetch; иначе сверка по внутренним ссылкам ответа и хэшам ответа).
- E. Project management: Issues — list_issues (основной тест без обязательного issue_number при 0 issues; дополнительно issue_read только если существует реальный номер issue или по явному согласованию ожидаемой ошибки not found); Pull Requests — list_pull_requests (без обязательного номера PR); Actions — actions_list (method: "list_workflows" без resource_id и method: "list_workflow_runs" с опущенным resource_id). Отсутствие ошибки прав + валидный список (даже пустой) = PASS чтения списка; ограничение «0 реальных объектов для проверки внутренних полей» фиксируется в Limitations.
- Никаких: create/edit/close Issues, create/modify PR, trigger workflows, modify files, create branches/tags, commit/push, change repository settings — ни самим MCP, ни агентом. Никаких пробных вызовов write для проверки блокировки — блокировка доказывается отсутствием write в фактическом tools/list, клиентскими deny и Read-only правами токена.

PHASE 5 — Project Intelligence Snapshot (после явного разрешения)

- Формируется структурированный Snapshot JSON (схема с обязательными полями метаданных из задания: snapshot_id, repository = Vladislav07/Explorer, branch = main, commit_sha = pinned_main_sha, observation_timestamp_utc, mcp_server_version — из ответа initialize/serverInfo MCP сервера, claude_code_version = 2.1.358, authentication_method = "github_fine_grained_pat_readonly_env" — без самого токена, enabled_toolsets = ["repos","issues","pull_requests","actions"], read_only_verification_result = сводка аудита фактических tools/list, лога readOnly=true и модели прав PAT).
- Контент — все 11 обязательных подразделов (1–11 постановки), с разделением меток VERIFIED/DOCUMENTED/REPORTED/INFERRED/UNKNOWN и правилами: старые отчёты ≠ текущий runtime; локальный uncommitted ≠ GitHub; каждая ссылка источника содержит путь и pinned_main_sha; при изменении main во время сбора снимок остаётся на исходном pinned_main_sha (факт сдвига записывается отдельно, тихого переключения SHA нет); при невозможности согласованного чтения по pinned_main_sha Snapshot помечается incomplete/failure/unknown с причиной. Snapshot — информационный артефакт, не разрешение на задачи.

PHASE 6 — Report and Acceptance Package (только после явного разрешения на Phase 6)

- Файл: Report P-10.1B — Controlled GitHub MCP Setup & Verification.md — в согласованный путь (рекомендуемый по умолчанию корень рабочей копии, так как docs/reports/ не существует; либо docs/reports/, если вы его создадите/прямо разрешите создать).
- Ровно 13 разделов по вашему списку (1. Executive Summary … 13. Suggested Next Step), без единого секрета/токена/значения чувствительного env, явные разделения implemented / verified / not verified / not authorized / deferred и реальный аудит фактически выставленных инструментов (не просто факт --read-only). Возможные статусы PASS, PASS WITH LIMITATIONS, FAIL, BLOCKED. Поля Verified Code HEAD (тогдашний локальный HEAD на момент проверок), Execution baseline, Report Commit = pending user commit включены по CLAUDE.md §14. Коммит и публикация — только вами.

---

3. Точные команды, которые будут выполнены (для ревью сейчас — НЕ запускать до разрешений)

Ниже приведены реальные команды по фазам, которые будут исполняться после явного разрешения на соответствующую фазу (с подстановкой подтверждённого вами пути каталога, если вы выберете не C:\Users\v.belov\Tools\github-mcp-server-2.4.2).

Phase 1 — скачивание, проверка SHA-256 и установка (PowerShell, без PATH и без настроек)

# Выполняется только после явного разрешения на Phase 1
$ErrorActionPreference = 'Stop'
$dir = 'C:\Users\v.belov\Tools\github-mcp-server-2.4.2'
$zipName = 'github-mcp-server_Windows_x86_64.zip'
$sumName = 'github-mcp-server_2.4.2_checksums.txt'
$baseUrl = 'https://github.com/github/github-mcp-server/releases/download/v2.4.2'
$expectedZipSha = '56b1fdcaa3a1cb6b596a8ca22a37e5d597846553ad9b7f551eada6651ad63aa0'
$expectedSumSha = '0d33a1f5b510120c672f3df29c679465afefd1ec66c18b5734609b981d54d4e5'
$curl = 'C:\Program Files\Git\mingw64\bin\curl.EXE'

# Проверка, что каталог не перезаписывает чужие файлы
if (Test-Path -LiteralPath $dir) { throw "Target directory already exists: $dir - refusing to overwrite" }
New-Item -ItemType Directory -Path $dir | Out-Null

# Повторная проверка метаданных релиза из GitHub API (провенанс и актуальные digest)
$relMeta = Invoke-RestMethod -Uri 'https://api.github.com/repos/github/github-mcp-server/releases/tags/v2.4.2' -Headers @{ 'User-Agent' = 'SolidPilot-ReadOnly-Setup' }
$zipAsset = $relMeta.assets | Where-Object { $_.name -eq $zipName }
$sumAsset = $relMeta.assets | Where-Object { $_.name -eq $sumName }
if ($zipAsset.digest -ne "sha256:$expectedZipSha") { throw "API digest mismatch for zip before download" }
if ($sumAsset.digest -ne "sha256:$expectedSumSha") { throw "API digest mismatch for checksums before download" }

# Анонимное скачивание только двух файлов релиза
& $curl -q -fL --connect-timeout 15 --max-time 180 -o (Join-Path $dir $zipName) "$baseUrl/$zipName"
if ($LASTEXITCODE -ne 0) { throw "Download zip failed exit=$LASTEXITCODE" }
& $curl -q -fL --connect-timeout 15 --max-time 30 -o (Join-Path $dir $sumName) "$baseUrl/$sumName"
if ($LASTEXITCODE -ne 0) { throw "Download checksums failed exit=$LASTEXITCODE" }

# Тройная проверка контрольных сумм: SHA256(zip) == ожидаемому API digest == строке в checksums.txt; и SHA256(checksums.txt)
$zipSha = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir $zipName)).Hash.ToLowerInvariant()
$sumSha = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir $sumName)).Hash.ToLowerInvariant()
if ($zipSha -ne $expectedZipSha) { throw "ZIP SHA-256 mismatch: $zipSha" }
if ($sumSha -ne $expectedSumSha) { throw "Checksums file SHA-256 mismatch: $sumSha" }
$expectedLine = ($sumName.Length, $zipName.Length) | Out-Null
$matchLine = Get-Content -LiteralPath (Join-Path $dir $sumName) | Where-Object { $_ -match [regex]::Escape($zipName) }
if (-not ($matchLine -match "^$expectedZipSha\s+\*?$([regex]::Escape($zipName))$")) { throw "Checksums file line does not match expected zip SHA-256: $matchLine" }

# Просмотр листинга zip и проверка путей до распаковки (без '..' и абсолютных путей)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipObj = [System.IO.Compression.ZipFile]::OpenRead((Join-Path $dir $zipName))
try {
  $names = @($zipObj.Entries | ForEach-Object { $_.FullName })
  foreach ($n in $names) { if ($n -match '(^/|^[A-Za-z]:|\.\.)') { throw "Unsafe zip entry: $n" } }
} finally { $zipObj.Dispose() }

# Распаковка и дополнительная информация о подписи
Expand-Archive -LiteralPath (Join-Path $dir $zipName) -DestinationPath $dir -ErrorAction Stop
$exe = Join-Path $dir 'github-mcp-server.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Expected exe not found in archive entries: $names" }
$exeSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
$sig = Get-AuthenticodeSignature -FilePath $exe
& $exe --version
$verExit = $LASTEXITCODE
& $exe --help
$helpExit = $LASTEXITCODE

# Сводка Phase 1 (всё несекретное): release=v2.4.2, asset=$zipName, SHA-256 zip и exe, digest/checksums MATCH=True, Authenticode=$sig.Status, exit codes

Примечание к команде Phase 1: при проверке regex-строки checksums.txt использую точное сопоставление начала строки с SHA-256 (для стандартного формата sha256  filename); если в файле окажется формат без *, regex допускает необязательную *; перед исполнением я дополнительно проверю фактический формат строк checksums.txt на распечатанной безопасной строке и не продолжу при несовпадении. Проверка Test-Path здесь применяется только к каталогу нашего будущего бинарника (не к каким-либо БД).

Phase 2 — credential injection (команды выполняются ЛИЧНО ВАМИ в вашем окне PowerShell; агент их с вашим секретом НЕ запускает)

# Выполняется ТОЛЬКО пользователем в его собственном окне PowerShell после создания Fine-grained PAT в браузере
$sec = Read-Host -AsSecureString 'Enter GitHub fine-grained PAT (input hidden)'
$env:GITHUB_PERSONAL_ACCESS_TOKEN = [System.Net.NetworkCredential]::new('', $sec).Password
Remove-Variable -Name sec
if ([string]::IsNullOrWhiteSpace($env:GITHUB_PERSONAL_ACCESS_TOKEN)) { throw 'PAT env is empty' }
# Выводятся только безопасные булевы признаки — сам секрет не печатается:
[PSCustomObject]@{
  EnvSet = $true
  IsFineGrainedPrefix = $env:GITHUB_PERSONAL_ACCESS_TOKEN.StartsWith('github_pat_')
  Length = $env:GITHUB_PERSONAL_ACCESS_TOKEN.Length
}

Очистка после всех проверок (тоже выполняется вами в том же окне PowerShell):

Remove-Item -LiteralPath Env:\GITHUB_PERSONAL_ACCESS_TOKEN

Phase 3 / Phase 4 / Phase 5 — запуск изолированной сессии Claude Code без изменения постоянных настроек

Переменная $env:GITHUB_PERSONAL_ACCESS_TOKEN уже должна быть задана в вашем окне PowerShell (наследуется дочерним claude и его дочерним github-mcp-server.exe; в JSON ниже токена нет). Все временные пути — вне репозитория в %TEMP%\solidpilot-p101b-mcp\ (при вашем разрешении на Phase 3 этот путь фиксируется в тексте разрешения).

# Выполняется только после явного разрешения на Phase 3 (в том же окне PowerShell, где задан PAT env)
$ErrorActionPreference = 'Stop'
$exe = 'C:\Users\v.belov\Tools\github-mcp-server.exe'   # при Phase 1 фактический путь: Join-Path $dir 'github-mcp-server.exe'
$exe = 'C:\Users\v.belov\Tools\github-mcp-server-2.4.2\github-mcp-server.exe'
$tmp = Join-Path $env:TEMP 'solidpilot-p101b-mcp'
if (-not (Test-Path -LiteralPath $tmp)) { New-Item -ItemType Directory -Path $tmp | Out-Null }
$srvLog = Join-Path $tmp 'github-mcp-server.log'

# JSON сервера для --mcp-config (без единого секрета внутри)
$serverObj = @{
  mcpServers = @{
    github = @{
      type = 'stdio'
      command = ($exe -replace '\\', '/')
      args = @(
        'stdio',
        '--read-only',
        '--toolsets', 'repos,issues,pull_requests,actions',
        '--lockdown-mode',
        '--log-file', ($srvLog -replace '\\', '/')
      )
    }
  }
}
$mcpJson = ($serverObj | ConvertTo-Json -Depth 6 -Compress)

# JSON permissions для --settings (только эта сессия; пересечений allow и deny нет)
$allow = @(
  'mcp__github__actions_get','mcp__github__actions_list','mcp__github__get_commit',
  'mcp__github__get_file_blame','mcp__github__get_file_contents','mcp__github__get_job_logs',
  'mcp__github__get_label','mcp__github__get_latest_release','mcp__github__get_release_by_tag',
  'mcp__github__get_tag','mcp__github__issue_read','mcp__github__list_branches',
  'mcp__github__list_commits','mcp__github__list_issue_fields','mcp__github__list_issue_types',
  'mcp__github__list_issues','mcp__github__list_pull_requests','mcp__github__list_releases',
  'mcp__github__list_repository_collaborators','mcp__github__list_tags',
  'mcp__github__pull_request_read','mcp__github__search_code','mcp__github__search_commits',
  'mcp__github__search_issues','mcp__github__search_pull_requests','mcp__github__search_repositories'
)
$deny = @(
  'mcp__github__create_branch','mcp__github__create_or_update_file','mcp__github__create_repository',
  'mcp__github__delete_file','mcp__github__delete_repository','mcp__github__fork_repository',
  'mcp__github__push_files','mcp__github__add_issue_comment','mcp__github__issue_write',
  'mcp__github__sub_issue_write','mcp__github__update_issue_comment','mcp__github__update_issue_status',
  'mcp__github__add_comment_to_pending_review','mcp__github__add_reply_to_pull_request_comment',
  'mcp__github__create_pull_request','mcp__github__merge_pull_request',
  'mcp__github__pull_request_review_write','mcp__github__update_pull_request',
  'mcp__github__update_pull_request_branch','mcp__github__actions_run_trigger'
)
$settingsObj = @{ permissions = @{ allow = $allow; deny = $deny } }
$settingsJson = ($settingsObj | ConvertTo-Json -Depth 6 -Compress)

# Запуск ИНТЕРАКТИВНОЙ изолированной сессии (под наблюдением человека, из этого PowerShell)
# --strict-mcp-config отключает все серверы из .mcp.json и ~/.claude.json
# --permission-mode dontAsk запрещает всё, что потребовало бы промпта, и не использует auto-классификатор
# --disallowedTools закрывает Bash/PowerShell/Edit/Write (и WebFetch), чтобы нельзя было обойти MCP через shell или менять файлы
claude `
  --mcp-config $mcpJson `
  --strict-mcp-config `
  --settings $settingsJson `
  --permission-mode dontAsk `
  --disallowedTools "Bash,PowerShell,Edit,Write,NotebookEdit,WebFetch" `
  --debug-file (Join-Path $tmp 'claude-debug.log')

Почему выбрана именно интерактивная сессия (а не claude -p в первой проверке Phase 3): в -p Claude Code пропускает workspace trust dialog и глотает промпты иначе (хотя dontAsk отклоняет запрашивающие инструменты); в интерактивной сессии вы лично видите реальный список инструментов сервера в панели /mcp, а я/вы проверяем фактический набор вызываемых инструментов. На этапе Phase 4–5 (после отдельного разрешения) в этой же изолированной сессии можно выполнять проверки интерактивно (вы видите вызовы и результаты), либо я подготовлю отдельную точную headless-команду -p --output-format stream-json --verbose --permission-mode dontAsk для автоматического сохранения структурированного журнала событий tool_use/tool_result в %TEMP% (каждый такой запуск тоже только по разрешению соответствующей фазы).

---

4. Идентифицированные риски и открытые вопросы (что нужно от вас)

Ключевые риски (учтены в командах и критериях)

1. Наследование окружения и запуск не из того окна PowerShell: если пользователь задаст $env:GITHUB_PERSONAL_ACCESS_TOKEN в своём окне, а тестовый claude запустит ассистент из своего Bash-окружения — переменной там не будет, и официальный бинарник перейдёт в OAuth login fallback (ветка token == "" в коде main.go). Поэтому в предложении запуск claude делаете вы лично из того же PowerShell (риск OAuth fallback устранён конструкцией процесса, а не словами).
2. Риск записи временных/персистентных данных самим клиентом Claude Code: штатно Claude Code пишет транскрипт сессии и большие ответы MCP (>50 000 символов) в ~/.claude/projects/... (вне репозитория). Если ваша политика не допускает даже такой штатной персистентности клиента при проверке больших файлов — это ограничение надо учесть заранее (флаг --no-session-persistence подавляет сохранение сессии на диск, но работает только с -p и не отключает сохранение tool-results больших ответов MCP — отмечаю честно). При разрешении Phase 3 прошу явно подтвердить допустимость штатной записи клиентом своих логов/транскриптов в его профиле.
3. Защита tools/list может отличаться от теоретических 26 при клиентской фильтрации схем: мой критерий допускает подмножество 26 RO-имён (меньше — допустимо, при условии наличия ключевых smoke-инструментов), но строго запрещает любое имя вне 26 RO-имён — и если Kimi gateway отклонит схему и Claude Code вырежет инструмент, это зафиксируется как ограничение совместимости схемы, а не замалчивается.
4. Поле default_branch может не возвращаться выбранными MCP-инструментами repos: тогда пункт Phase 4 A «Default branch is main» через инструмент получит NOT AVAILABLE (через MCP-инструменты этих 4 toolsets — по факту проверки; дополнительно чтением main по list_branches подтверждается существование ветки), и мы не будем автоматически просить новые права или тайно подменять источник данных, а в отчёте укажем оба факта с их источниками (ранее проверенное метаданными default_branch: main и то, что вернул MCP).
5. Ограничение docs/reports/ и пустых областей: на GitHub docs/reports/ нет — пункт Phase 4 C про docs/reports будет честно NOT AVAILABLE с прямым доказательством отсутствия пути на пине SHA (при желании прочитаем реальные отчёты в корне как отдельные пути). Issues/PR/Actions в репозитории сейчас равны 0 — проверяется доступность чтения и валидность ответа, но не содержимое несуществующих карточек объектов.
6. Записи ~/.claude.json с двумя регистрами пути не используются вообще благодаря --mcp-config + --strict-mcp-config — это исключает ловушку дублирования конфигурации.

Открытые вопросы — прошу ответить при выдаче разрешения на следующую фазу

1. Разрешение на PHASE 1 сейчас: подтверждаете ли вы выполнение только Phase 1 (скачивание релиза v2.4.2 zip + checksums.txt и установка бинарника с проверкой SHA-256, без настройки Claude Code и без создания токена) в каталог C:\Users\v.belov\Tools\github-mcp-server-2.4.2\ — или укажите другой целевой каталог / другой релиз?
2. Toolsets для Phase 3: оставляем строго repos,issues,pull_requests,actions по тексту Phase 3 (ожидаемый RO-набор — 26 имён выше), или хотите добавить пятым toolset git (даст ещё get_repository_tree — 27 RO-имён, поможет при ссылке на дерево в проверках)? По умолчанию без добавления git — строго те 4, что в постановке.
3. Способ запуска изолированного claude на Phase 3: подтверждаете модель «вы запускаете подготовленную мной команду claude в своём PowerShell окне (где введён скрытый PAT) и либо выполняете шаги под мою диктовку, либо даёте мне разрешение на чтение временных логов/stream-json файлов из согласованного временного каталога %TEMP%\solidpilot-p101b-mcp\», или хотите, чтобы запуск процесса claude выполнял агент (тогда PAT потребуется передавать через временный механизм, который мы отдельно согласуем, не светя секрет в чате/логах)? Рекомендую первый вариант.
4. Путь будущего отчёта Phase 6: сохранять в корень рабочей копии (Report P-10.1B — Controlled GitHub MCP Setup & Verification.md) по аналогии с P-10.1/P-10.1A (поскольку docs/reports/ отсутствует и D-06 запрещает пустые каталоги заранее), или вы создадите docs/reports/ сами и укажете путь туда?

Останавливаюсь после Phase 0 по правилам задания. Никаких действий Phase 1–6, скачиваний, установок, конфигураций и запусков MCP не выполняю до вашего явного отдельного разрешения на конкретную следующую фазу.