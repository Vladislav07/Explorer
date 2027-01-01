# SolidPilot — Project Instructions

## 1. Project identity and immediate objective

SolidPilot is an intelligent engineering platform for CAD models, assemblies, engineering relationships, mechanisms, and engineering documentation. Its long-term architecture is based on structured engineering objects and CAD-independent representations.

SolidPilot AI Chat v0.1 (WPF UI + ApplicationHost + Named Pipes + SQLite + KIMI.AI) реализован как первый продуктовый этап. Проект продолжает развитие (PIL-интеграция ApplicationHost ↔ Bridge ↔ SOLIDWORKS AddIn ↔ SOLIDWORKS 2019 и управление разработкой / развёртыванием). Текущие значения кодов серий задаются пользователем и `DECISIONS.md`: в частности, `P-9` — Controlled Deployment, `P-10` — Development Process Optimization (`D-01`). Непосредственный scope и разрешения любой конкретной задачи определяются явной постановкой пользователя и подтверждённым им локальным execution baseline, а не описанием одного лишь AI Chat v0.1 или дорожной картой из старого отчёта.

Working directory:
`C:\Users\v.belov\source_work\SwPilot\work`

Do not assume this is the repository root. Determine the actual local repository root from the local filesystem.

## 2. Git and GitHub policy (D-02, D-04)

GitHub `main` — **опубликованный source of truth** (published). Локальный `HEAD`, явно подтверждённый пользователем для конкретной задачи (либо фактический локальный `HEAD` на старте задачи, если отдельный SHA в задании прямо не указан), — **execution baseline** этой задачи (`D-04`).

Prohibited on GitHub (безусловно, решение `D-02`):
- любые GitHub write operations: создание, изменение или закрытие Issues и Pull Requests, comments, reviews, labels, milestones;
- запуск, dispatch, отмена или изменение GitHub Actions workflows и их настроек, изменение branch protection, настроек репозитория или любых файлов через API;
- `git push`, `merge` или `rebase` в сочетании с удалённым репозиторием (а также любые иные операции изменения удалённого репозитория).

GitHub read (решение `D-02`):
- Разрешённый класс чтения: repository contents, commit history, Issues, Pull Requests, GitHub Actions и их результаты — **только read-only**.
- Чтение GitHub допускается **только через явно одобренный пользователем и отдельно настроенный read-only канал** (read-only GitHub MCP с одобренным списком инструментов чтения). Пока такой канал не настроен или не разрешён для текущей задачи, Claude Code **не обращается к GitHub ни одним способом** и указывает в отчёте `GitHub main: Unverified`.
- До включения одобренного канала запрещены: GitHub web interface, прямой API, MCP, CLI (`gh`), браузерная автоматизация, `WebFetch` на домены GitHub, `git ls-remote`, проверка remotes, самостоятельная установка или настройка GitHub MCP. Не запрашивать у пользователя PAT/токены или пароли для передачи агенту в чат; хранение токена настраивает пользователь вне репозитория по отдельному заданию.

Local Git Prohibited (изменения Git-состояния):
- `git fetch`, `git pull`, `git push`, `git add` (без отдельного явного разрешения на индекс), `git merge`, `git rebase`, `git reset`, `git checkout` (включая переключение веток и восстановление файлов через checkout);
- создание, переключение, переименование или удаление веток и тегов, изменение remote configuration и refs, переписывание истории;
- `git commit` — не выполнять без отдельного явного разрешения пользователя в текущей задаче; **по умолчанию все коммиты, синхронизация с GitHub и публикация выполняются только пользователем**.

Local Git Allowed (только read-only без записи):
- `git status`, `git rev-parse`, `git branch --show-current` (только чтение имени текущей ветки), `git log`, `git show`, `git diff`, `git ls-files`, `git rev-list` и аналогичные команды, не создающие и не меняющие файлы, refs, индекс или объекты Git.

Execution baseline не обновляется автоматически: агент никогда не выполняет `fetch`/`pull`/`merge`/`reset`/`checkout` для «подтягивания» состояния. Если пользователь указал для задачи конкретный локальный SHA, которого ещё нет в локальном Git — остановиться и сообщить пользователю (`Blocked`), не скачивая его. Позднейшая публикация отчёта пользователем и различие между `Verified Code HEAD` отчёта и более поздним опубликованным GitHub `main` **не являются дефектом** (`D-04`).

## 3. Approved technology and architecture decisions

Treat these as approved constraints unless the user explicitly changes them:

- Target CAD: SOLIDWORKS 2019 API.
- Existing SOLIDWORKS AddIn: C# / .NET Framework 4.8.
- Existing SWAPI MCP Server: separate C# / .NET 10 component.
- SolidPilot desktop UI: WPF / .NET Framework 4.8.
- Application Host: separate local process, .NET 10.
- UI-to-Host IPC: Named Pipes.
- IPC payload: versioned JSON contracts.
- Conversation and message history: SQLite.
- AI platform: KIMI.AI Cloud.
- Provider abstraction: `ILLMProvider`.
- Initial provider: `KimiProvider`.
- Secret storage: Windows Credential Manager.
- Ollama and local LLMs are not part of the approved baseline.
- AI Chat v0.1 must work without SOLIDWORKS running.
- CAD integration, CAD execution, geometry reconstruction, EOM, IR, and agent tool execution are outside v0.1.

These are decisions, not proof of implementation. Report actual repository state separately.

Do not confuse the KIMI.AI application API with Kimi Code / Claude Code gateway configuration. They are separate integrations.

## 4. Mandatory local repository reconnaissance

At the beginning of a task:
1. Inspect the local working directory and find the actual repository root.
2. Read applicable `CLAUDE.md` instructions, including parent-directory instructions.
3. Inspect local `git status`, current local branch, and local changes.
4. Identify untracked files and pre-existing modifications.
5. Inspect solution/project structure and naming conventions.
6. Check installed .NET SDKs and targeting packs when needed.
7. Identify reusable code before proposing new projects.

Local Git reconnaissance must not modify Git state (no fetch/pull/checkout/reset/remote config changes). GitHub read-only access is allowed only strictly per §2 through an approved read-only channel; otherwise report remote state as Unverified.

During reconnaissance, do not edit, move, rename, delete, or generate project files. Do not run formatters or generators that modify files. Do not change package versions or create a solution/project.

If reconnaissance is the requested task, report findings and stop. Preserve all pre-existing user changes.

## 5. Scope discipline and stage boundaries

Списки ниже задают базовый функциональный объём первого продукта SolidPilot AI Chat v0.1. Этапы PIL-интеграции, Pairing, наблюдаемости, Controlled Deployment, живой проверки SOLIDWORKS и управления разработкой (governance) выполняются только по отдельному явному заданию пользователя на конкретный этап с его собственными разрешениями и ограничениями. Отдельное явное задание пользователя на такой этап является специальной авторизацией выхода за базовый функциональный список v0.1 в указанном в нём scope, но не отменяет барьер `AC-01` для мутирующих CAD-операций и требование этапа «P-10.5 (Q-8) — Mutating Operations Safety Foundation» (`DECISIONS.md`).

Required functional scope:
- WPF conversation interface;
- conversation list and new conversation;
- message history;
- input and send;
- incremental streaming output;
- cancellation;
- Host/provider status;
- model indication;
- clear error display;
- provider configuration without exposing the secret;
- copy message text;
- SQLite persistence and recovery after restart.

Out of scope unless separately authorized:
- SOLIDWORKS API integration;
- CAD command execution;
- geometry analysis or reconstruction;
- Engineering Object Model;
- Feature Graph IR / Assembly Graph IR / Mechanism IR;
- component and mechanism library;
- drawing reconstruction;
- autonomous agent loops and tool execution;
- local LLM/Ollama;
- additional providers;
- automatic upload of CAD files or drawings.

Do not expand scope because a future architecture document describes a capability.

## 6. KIMI.AI provider integration

Before implementation or modification, verify current official KIMI.AI API documentation and account capabilities:
- API base URL and region;
- authentication;
- available model identifiers and account access;
- request/response format;
- streaming/SSE behavior;
- cancellation;
- structured-output capabilities if required;
- rate limits and error format.

Do not assume endpoint, model identifiers, or parameters from an older document remain valid.

Keep provider-specific HTTP payloads, headers, response parsing, and SSE parsing inside `KimiProvider`. Application and UI layers use SolidPilot-owned abstractions and contracts.

Use `HttpClient` with deliberate lifetime management and cancellation. Parse SSE incrementally; a network read is not necessarily one complete event or JSON object. Handle provider errors, stream termination, timeouts, and cancellation explicitly.

Model identifiers and generation parameters must be configurable and verified. Do not hard-code an unverified model as guaranteed.

API keys:
- stored in Windows Credential Manager;
- never placed in source, ordinary config, SQLite, logs, or Git;
- never exposed in UI or diagnostic output.

## 7. IPC requirements

Named Pipes is the approved UI-to-Host transport.

The protocol must include:
- protocol version;
- message identifier and type;
- request/correlation identifier;
- conversation identifier where relevant;
- payload;
- explicit completion, failure, and cancellation messages.

Named Pipes is a byte stream and does not preserve application message boundaries. Implement explicit framing (for example, a validated length prefix) and enforce maximum message sizes.

Design and test:
- user message submission and request acceptance;
- streaming response chunks;
- completion and error events;
- cancellation;
- conversation create/list/open/delete;
- non-secret settings access;
- Host/provider status;
- malformed messages and oversized frames;
- concurrent requests;
- reconnect and shutdown;
- cancellation/control messages while streaming.

A long-running stream must not prevent cancellation or other control messages from being processed.

UI and Host target different runtimes. Do not pass framework-specific runtime objects across IPC. Use compatible DTOs and serialization contracts.

## 8. Persistence requirements

Use SQLite for conversation and message history unless the local repository already contains an approved implementation.

Support create, list, reopen, persist user/assistant messages, request/message status, delete, restore after restart, and schema migrations.

Define a bounded context-window policy. Do not send unlimited conversation history to the provider. Summarization and advanced memory management are later features unless authorized.

## 9. WPF requirements

Implement a functional UI, not a static prototype:
- keep UI responsive;
- use asynchronous I/O for IPC and network operations;
- marshal updates through WPF Dispatcher;
- display streaming output incrementally;
- make cancellation visible and reliable;
- show understandable errors;
- never expose the API key;
- preserve existing conventions where practical.

Do not add attachments, image input, voice, CAD controls, or unapproved dependencies.

## 10. Reliability and security

Handle missing/invalid credentials, unavailable models, HTTP failures, rate limits, timeouts, network loss, malformed responses, interrupted streams, Host shutdown, IPC disconnects, invalid frames, and cancellation races.

Retry only transient failures. Avoid duplicate messages or requests.

Treat model output as untrusted input. JSON parsing and schema validation do not make it safe to execute.

No model response may directly execute shell commands, arbitrary code, SOLIDWORKS operations, file-system modifications, or external actions.

Do not upload CAD files, drawings, or local project files to KIMI.AI automatically. Do not log full prompts or conversation content by default.

## 11. Project structure and implementation discipline

В Solution `SolidPilot.sln` входят ровно 4 проекта в каталоге `src/`: `SolidPilot.Contracts` (`netstandard2.0`), `SolidPilot.Core` (`net10.0`), `SolidPilot.ApplicationHost` (`net10.0`), `SolidPilot.UI` (WPF `.NET Framework 4.8`, классический non-SDK `.csproj`). Вне `SolidPilot.sln` существуют отдельные проекты `integrations/solidworks/bridge` (`SolidPilot.Pil.Bridge`, `net10.0`), `integrations/solidworks/addin` (`SolidPilot.Pil.SolidWorksAddIn`, `net48`) и тестовые консольные проекты `integrations/solidworks/tests/`. Решение `BASE-4PROJ` (`DECISIONS.md`) неизменно: состав проектов Solution, TFM, NuGet-зависимости и публичные контракты не менять и новые проекты в Solution не добавлять без отдельного явного согласования пользователя.

Inspect the existing solution first. Reuse projects and conventions when appropriate. Do not mechanically create new projects or duplicate existing functionality.

Historical implementation sequence for the initial AI Chat v0.1 stage (applied in its time; not a mandatory pipeline for later integration or governance stages):
1. Local reconnaissance.
2. Solution/project adaptation, only after approval.
3. Contracts and IPC framing.
4. KIMI.AI provider and connectivity check.
5. Streaming and cancellation.
6. SQLite persistence.
7. WPF chat integration.
8. Integration and failure-path tests.
9. Documentation.

Do not silently change architecture, target frameworks, package versions, or public contracts. Explain material deviations and request approval when approved decisions are affected.

## 12. Build and compatibility

- Verify installed .NET SDKs and targeting packs.
- Preserve WPF target .NET Framework 4.8 unless explicitly changed.
- Use .NET 10 for Host after confirming local SDK and deployment assumptions.
- Keep shared contracts compatible with both runtimes.
- Consider .NET Standard only after verifying package and language compatibility.
- Do not upgrade existing SOLIDWORKS AddIn or SWAPI as part of AI Chat.
- Do not modify unrelated SOLIDWORKS or SWAPI code.
- Use SOLIDWORKS 2019 API only in a later, explicitly authorized CAD task.

## 13. Testing and acceptance criteria

Приведённые 13 пунктов — критерии завершения первоначального этапа AI Chat v0.1 (не условия приёмки документационных/governance-этапов, для которых критерии задаются их постановкой и результатами независимых Reviewer/Test Analyst по §17).

AI Chat v0.1 is complete only when evidence confirms:
1. Solution builds for intended target frameworks.
2. UI and Host communicate over Named Pipes.
3. IPC framing and versioned contracts are tested.
4. Host validates KIMI.AI using a securely stored key.
5. A real authorized KIMI.AI request returns a response.
6. Streaming appears incrementally in WPF.
7. Cancellation propagates through IPC, application services, HTTP, and stream processing.
8. Conversations/messages persist in SQLite and restore after restart.
9. Relevant failure cases are handled and displayed.
10. Chat works without SOLIDWORKS.
11. Tests cover IPC and relevant application behavior.
12. Documentation explains setup and limitations.
13. No secret is present in source, logs, or tracked files.

Never claim a build, test, or API integration passed unless it was actually run. Distinguish unit, mocked, local integration, and real-provider tests.

## 14. Completion report

At the end of each task, report (обязательные поля — `D-04`, P10.4):
- actual local repository root;
- `branch` (фактическая локальная ветка из `git branch --show-current`);
- `Verified Code HEAD` — точный 40-символьный SHA из `git rev-parse HEAD` на том состоянии коммита, на котором выполнялись проверки кода/документов, с явным указанием `working tree state` (`clean` либо полный список разрешённых изменённых и новых untracked файлов из `git status --short`);
- `Execution baseline (user-confirmed)` — SHA локального `HEAD`, подтверждённого пользователем для задачи, и явное указание, совпадает ли он с `Verified Code HEAD` (если отдельный SHA в задании не указан — прямо писать «отдельный SHA в задании не указан; зафиксирован локальный HEAD на старте», не приписывая пользователю несказанного);
- `Report Commit` — поле присутствует всегда. Для ещё не закоммиченного отчёта указывать **`pending user commit`**: физический SHA коммита существует только после коммита пользователя и не может быть вписан в сам файл без изменения хэша этого коммита. Известный фактический SHA уже существующего коммита (например, коммита отчёта предыдущей фазы или SHA из `git show` после коммита пользователя — в итоговом сообщении сессии или следующих документах) указывать только реально проверенный через локальный Git; выдумывать или предсказывать SHA запрещено;
- files/projects changed (полный перечень изменённых и созданных файлов);
- what was implemented (или какие governance-изменения внесены);
- build/test commands and actual results — только реально выполненные в этой задаче команды с фактическим `ExitCode` (если сборки/тесты запрещены или не разрешались — явно писать «не выполнялись, запрещены постановкой»);
- tests not run and why; отдельно перечислить, какие проверки действительно выполнены, а какие не выполнялись;
- known limitations (`limitations` и непроверенные вопросы);
- local `git status` (`git status --short`);
- whether a local commit was created (по умолчанию — нет, коммит выполняет только пользователь);
- `GitHub main` — указывать фактический SHA и способ/время чтения **только** если remote действительно читался через одобренный read-only канал §2 в этом этапе; иначе явно писать `Unverified` (канал не использовался или не настроен), не подставляя значение из памяти или старого отчёта.

Правила различия `Verified Code HEAD` и более позднего GitHub `main` и позднейшей публикации отчёта пользователем регулируются решением `D-04` — они **не являются дефектом**. Локальный отчёт формируется раньше коммита/публикации пользователя.

Публикация и отчёты (`D-06`): отчёты формируются локально; пользователь сам коммитит и публикует. Старые отчёты не перемещаются и не переименовываются (`D-06`); новые отчёты сохраняются в `docs/reports/` только после согласования этой нормы и разрешения на создание файла (при первом использовании — вместе с созданием самого каталога, не пустым заранее). Если постановка конкретного этапа прямо задаёт точное имя файла отчёта или запрещает создавать каталоги, применяется правило этой постановки.

Clearly label implemented and verified, implemented but not verified, planned, proposed, and blocked. Маркировку достоверности в отчёте выбирать по постановке этапа; результаты из прошлых отчётов маркировать `Reported` и никогда не повышать до `Verified` без новой независимой проверки в разрешённом этапе.

## 15. Governing project documents

Приоритет документов рассматривается в двух разных измерениях: **приоритет полномочий** (кто выдаёт правило или разрешение) и **приоритет источников фактов** (что реально находится в коде и среде). Параллельный реестр решений не создаётся (`D-05`); `DECISIONS.md` — единый реестр решений.

A. Порядок источников полномочий (нормативная сила и полномочия):
1. **Явное актуальное задание пользователя** в постановке конкретной задачи — высший источник полномочий, но **строго в границах своего задания и фаз** (разрешение одного этапа, одного пути или одной фазы не переносится на другой автоматически).
2. **`CLAUDE.md`** — действующие проектные правила безопасности и процесса для сессии Claude Code (Git/GitHub, полномочия, scope, БД/CM, роли, CI, формат отчёта).
3. **`DECISIONS.md`** — единый реестр архитектурных и проектных решений. Нормативную силу имеют только строки со `Status = ACCEPTED` с учётом их взаимных замен (строка `SUPERSEDED` действует через ссылку на заменяющий `ACCEPTED` ID). Статусы `PROPOSED`, `DEFERRED`, `SUPERSEDED` сами нормой не являются. Более новое явное `ACCEPTED` решение пользователя имеет приоритет над старым, которое оно заменяет. Ограничения безопасности не отменяются молча: при сомнении действует более строгий вариант до решения пользователя (`default deny`).
4. **`WORKSTREAMS.md`** (`WS-A`–`WS-F`, решение `Q-1`) — границы организационных направлений, владения каталогами и правил кросс-компонентного согласования в части, не противоречащей пунктам 1–3.

B. Порядок источников фактов и описания текущего состояния:
1. **Первичные источники, проверенные на текущем `Verified Code HEAD`:** фактический исходный код и `.csproj`/`.sln` и вывод локальных read-only Git команд (`git status`, `git diff`, `git rev-parse`, `git log`) — для факта о коде и Git они выше текстового описания в Baseline, но любое расхождение фиксируется в отчёте (не замалчивается). Результаты живого runtime/среды считаются `Verified` только при реально выполненной в этом этапе разрешённой проверке.
2. **Current technical baseline:** `PROJECT_BASELINE.md` (основной входной технический контекст — читается первым после `CLAUDE.md` и проверки `DECISIONS.md`), `ARCHITECTURE.md` (архитектура кода), `INTEGRATION_STATUS.md` (раздельные стадии готовности без общего «Integration Ready»). Они описывают состояние на указанном в них `Baseline Commit` с собственными маркерами (`SOURCE VERIFIED` только для проверенного кода, `REPORTED` для отчётов прошлых прогонов, `NOT VERIFIED`/`Unverified` для непроверенного). При отставании их коммита от текущего `HEAD` учитывать `git diff` и `Last Updated`.
3. **`TECHNICAL_DEBT.md`** — реестр открытого техдолга, принятых ограничений и условий отдельных шагов в части, не противоречащей `DECISIONS.md` и актуальному Baseline; ни одна строка техдолга не даёт разрешения на изменения или доступ к БД/CM.
4. **Исторические отчёты и архивные срезы:** все `Report_*.md`, `Report *.md` и иные отчёты прошлых этапов (включая `Report_P-8 — Controlled Pairing.md`), файлы `_reports/`, `F_1.txt`, старые планы — датированные исторические свидетельства (`Reported` об их содержании), **а не автоматически актуальные нормативные правила и не независимое доказательство текущего состояния CM, БД, установленного AddIn или runtime**. `PROGRESS.md` после Phase B P-10.0.1 — явный архивный снимок на этап P-4, не источник текущего статуса.

Справочные документы первоначального этапа AI Chat v0.1 (требования базового продукта, уступающие более новым `ACCEPTED` решениям `DECISIONS.md` и актуальному Baseline при расхождении scope или решений):
- `SolidPilot — Project Context.md` — базовые решения и контекст AI Chat v0.1 на дату документа (24.12.2026), не актуальная дорожная карта P-9/P-10;
- `SolidPilot AI Integration Specification.md` — требования первоначального AI Chat v0.1;
- `SolidPilot Technical Architecture Specification v1.md` — базовая архитектурная спецификация платформы на дату документа.

`SolidPilot Technical Architecture Specification v0.md` is historical. Later approved decisions take precedence.

`F_1.txt` is a historical technical report about a previous CAD/MCP implementation, not proof of the current codebase. Verify any claimed implementation against locally available source code.

If project documents conflict or an instruction is ambiguous, stop and report the conflict rather than silently choosing a new architecture. Уточнение для явно разрешённой задачи: если постановка пользователя прямо разрешает действие, расходящееся с устаревшим текстом постоянного документа, исполнитель выполняет только явно разрешённое в границах постановки и **обязательно фиксирует расхождение и необходимость синхронизации документа в отчёте**, не изменяя постоянный документ без отдельного разрешения. При любой неоднозначности полномочий на БД, CM, реестр, GitHub write или живой запуск процессов применяется `default deny` (не выполнять до явного письменного разрешения пользователя).

---

## 16. Execution Baseline, Document Authority and Database Authorization

Execution baseline и GitHub (`D-02`, `D-04`):
- GitHub `main` — опубликованное состояние (published source of truth); локальный подтверждённый пользователем `HEAD` — execution baseline конкретной задачи. Это разные понятия.
- Локальный execution baseline нельзя автоматически обновлять через `fetch`/`pull` или иные Git-операции, меняющие состояние. Синхронизацию и публикацию выполняет только пользователь.
- Отчёт указывает `Verified Code HEAD` и `Report Commit` по правилам §14 (`pending user commit` для ещё не закоммиченного отчёта). Позднейшая публикация отчёта пользователем и различие между `Verified Code HEAD` и более поздним GitHub `main` не являются дефектом.
- Любое утверждение о текущем состоянии GitHub без фактического чтения через одобренный read-only канал §2 помечается `Unverified`.
- Иерархия и приоритет документов при конфликте определены в §15; эта норма не отменяет требование останавливаться при архитектурной неоднозначности без явного решения пользователя.

Полномочия на базы данных (`DB-AUTH-1` — 7 обязательных правил):
1. **P-8 DB остаётся запрещённой для любых обращений без отдельного явного разрешения пользователя.** Запрет включает открытие файла, проверку существования (`Test-Path`/`Exists`), проверку размера и других метаданных или дат, чтение содержимого, копирование, хэширование, SQL и обращение к файлам `-wal` и `-shm`.
2. **P-9 DB и P-8 DB — разные области разрешения.** «P-9 DB» не является синонимом «P-8 DB» и не назначается автоматически; конкретный путь БД для ветки `P-9` Controlled Deployment задаётся только отдельным решением пользователя в соответствующем задании.
3. **Разрешение на использование одной DB не означает разрешение на другую.** Полномочие выдаётся на один точный согласованный путь файла БД, а не на категорию «изолированные базы» вообще; разрешение на временную тестовую БД не даёт права на P-8 DB или на любую другую БД, и наоборот.
4. **Наличие технической возможности открыть DB не означает наличие полномочий.** Наличие драйвера SQLite, прав файловой системы на запись/чтение, переменной `SOLIDPILOT_DB_PATH` или функции вычисления пути в коде не создаёт полномочия.
5. **Разрешение на read-only анализ не означает разрешение на write.** Разрешение на чтение документов, отчётов или журналов не даёт права открывать БД; режим read-only не даёт права на запись, миграцию или изменение содержимого БД.
6. **Любое runtime-использование DB требует отдельного scope authorization** с фиксацией **четырёх границ**: (a) точного пути файла БД, (b) конкретного этапа/задачи и коммита или пакета, (c) конкретного процесса, которому разрешён доступ (кто именно открывает БД — например процесс Host из указанного пакета, а не прямое подключение ассистента, если оно не разрешено), и (d) назначения и допустимого режима операций с явно перечисленными и согласованными известными побочными записями.
7. **P-10 governance changes не должны обращаться к DB.** Этапы серии управления разработкой и governance не получают полномочий на обращение к любым БД; их скрипты, проверки и будущие хуки не должны инициировать открытие БД.

Сохранённые безусловные запреты безопасности (перенесены из `Q-4` и постоянных ограничений проекта):
- **Production DB запрещена абсолютно** — не копировать, не читать и не изменять (включая любые метаданные, существование, размер и даты). Наличие production fallback в коде Host не является разрешением: запуск Host с неопределённым или неразрешённым путём БД запрещён.
- **Изолированная DB не удаляется автоматически**, и **автоматическая очистка Credential Manager запрещена** (в том числе до или после тестов/этапов).
- Изолирование БД **не** означает изоляцию Windows Credential Manager: секреты адаптера хранятся в реальных CM-записях профиля пользователя. **Любые операции с реальными секретами выполняются только в рамках отдельного явно согласованного задания пользователя.** Постоянный `AdapterIdentity` (`AdapterId`) и ключ KIMI вручную ассистентом не изменяются и не удаляются.
- **Правило консистентности пути внутри одного разрешённого сценария (не выдача доступа):** только если пользователь выбрал и отдельно авторизовал живой сценарий проверки уже записанного доверия с использованием той БД, где находится строка `PilAdapters` `Active`, значение `SOLIDPILOT_DB_PATH` в окружении дочернего Host должно совпадать с согласованным для этого сценария путём (не меняться случайно между запусками — иначе Fail-Closed отказ `PairingRequired`). Это правило внутренней консистентности конфигурации одного разрешённого сценария, а не сквозное обязательство для разных этапов и не разрешение на доступ к P-8 DB.

Default deny и достоверность по БД:
- При любой неоднозначности документов, старых отчётов или постановки относительно полномочий на БД полномочие считается **не предоставленным** — статус доступа `Blocked` до письменного разрешения пользователя с четырьмя границами из правила 6. Наличие пути БД в старом отчёте (включая формулировки про «P-9 и P-10» в отчёте P-8) или настройки `SOLIDPILOT_DB_PATH` не создаёт разрешения.
- Отчёт прошлых этапов (в частности `Report_P-8 — Controlled Pairing.md`) — историческое свидетельство того, что было заявлено и выполнено в том этапе (`Reported`). Он не является независимым доказательством текущего состояния Credential Manager, P-8 SQLite DB, установленного AddIn, текущего runtime или текущего состояния Pairing/Ready. Не повышать `Reported` до `Verified` без новой независимой проверки в отдельно разрешённом задании.

## 17. Controlled AI-Assisted Roles

Ниже закреплены **процессные роли** на задачу/этап (`D-09`). Они не заменяют организационные направления `WS-A`–`WS-F` (`WORKSTREAMS.md`, `Q-1`) и не создают новые проекты `.csproj`. Это документальная модель ролей: техническое внедрение project-level `permissions` (deny/ask), `PreToolUse` hooks и изолированных `.claude/agents` — отдельное будущее направление (`D-07`, этап P-10.4), которое на момент P-10.0.1 **ещё не реализовано**. Не считать наличие этих норм доказательством существования технических барьеров.

1. **Planner:**
   - анализирует требования, существующие решения и ограничения; составляет план работ и scope;
   - выявляет риски, зависимости и барьеры безопасности;
   - готовит **decision gates** — точные вопросы, варианты решений и перечень необходимых разрешений для пользователя;
   - не меняет файлы репозитория, решения или код и не одобряет собственный план за пользователя (согласование — Human Approval пользователя).
2. **Implementer:**
   - выполняет **только утверждённый scope** текущей задачи и разрешённые в ней фазы;
   - **не расширяет полномочия** и не выводит разрешения из смежных или прошлых этапов (особенно на БД, CM, реестр, GitHub, Git и запуск процессов);
   - при блокировке, отклонении или противоречии останавливается в затронутой части и явно сообщает о ней вместо самовольного обхода;
   - не является единственным проверяющим собственного результата (`D-09`).
3. **Reviewer (read-only):**
   - выполняет **независимую read-only проверку** результата и процесса;
   - **не изменяет проверяемый результат** — ни код, ни документы, ни тесты, ни отчёт исполнителя, ни Git-состояние и доказательства;
   - оценивает соответствие исходных требований и критериев фактическим доказательствам (diff, хэши, код, логи и артефакты реальных прогонов);
   - фиксирует findings с доказательствами и даёт независимое заключение; найденные им дефекты передаёт на доработку, а не исправляет сам в проверяемом объекте (иначе его последующая проверка уже не будет независимой от правки).
4. **Test Analyst:**
   - определяет **тестовую стратегию** (какие уровни проверок нужны, допустимая изоляция БД/CM/pipe/процессов, что не пригодно для hosted CI);
   - проверяет **покрытие и результаты** тестов (покрывают ли сценарии критерии приёмки, какие ветки не покрыты, подтверждает ли проверка изоляцию и реальное действие, а не no-op);
   - **отличает выполненные тесты от предполагаемых**: тест считается выполненным только при реальном запуске с известной командой, окружением и `ExitCode`/сводкой результата; наличие тестового кода или чтение исходника теста — только анализ кода теста, а не прохождение теста;
   - по умолчанию в governance-этапах работает **read-only по уже полученным результатам и логам**. Запуск сборок или тестов Test Analyst допускается **только по отдельному явному разрешению пользователя** в указанном изолированном окружении и только в рамках границ CI/безопасности; роль сама по себе права запуска процессов или доступа к БД/CM не даёт.

Независимость проверки (норма `D-09`):
- Исполнитель не должен быть единственным проверяющим результат своей работы: до финальной приёмки этапа необходим независимый контур `Reviewer` (и `Test Analyst` для тестовой части) и окончательное решение пользователя.
- **Использование отдельных subagents само по себе не гарантирует независимость.** Независимость обеспечивается одновременно следующими условиями:
  1. **Раздельные полномочия:** у проверяющего отсутствуют инструменты или технические разрешения на изменение проверяемого результата и его доказательств (не только инструкция в промпте, когда применимы технические ограничения).
  2. **Отдельный контекст проверки:** проверяющий исходит из первичных требований (постановки, критериев приёмки, `ACCEPTED` решений) и проверяемого diff/коммита, а не принимает самоописание и выводы исполнителя как аксиому; история диалога исполнителя не должна быть единственным источником требований.
  3. **Невозможность менять проверяемый результат:** проверяющий не перезаписывает проверяемые файлы и не подгоняет критерии под уже полученный результат; в заключении фиксируется точный проверенный коммит/diff (`Verified Code HEAD`).
  4. **Проверка первичных доказательств, а не пересказа:** Reviewer и Test Analyst самостоятельно проверяют хэши, diff, код и фактические логи/`ExitCode` прогонов. Там, где первичное доказательство недоступно в разрешённых рамках, ставится `Unverified` (или `NOT VERIFIED` по словарю документа), а не согласие.

## 18. Hosted CI Boundaries

Границы будущего hosted CI (`D-08`, P10.6). Это нормы для будущих задач проектирования CI: на этапе P-10.0.1 **никакие GitHub Actions workflows не создаются и техническая CI-инфраструктура не внедряется**.

Разрешённая область hosted CI (только явно согласованный состав):
1. **Безопасная сборка** согласованных проектов и конфигураций в каталогах checkout изолированного раннера — без установки в системные каталоги пользователя, без записи в `Program Files` и без изменения реестра или хранилищ секретов.
2. **Автоматизированные тесты, пригодные для hosted runner** — только конкретные тесты, для которых заранее по коду и конфигурации доказано, что они не обращаются к Credential Manager, реестру, предсуществующим пользовательским/проектным БД, production DB, P-8 DB, внешним сервисам с реальными секретами, COM/SOLIDWORKS или живым пользовательским процессам, и работают только с fake/in-memory хранилищами секретов и `SolidPilot.Test.*` pipe (либо иным отдельно доказанным способом изоляции, утверждённым пользователем).
3. **Проверка статических артефактов:** контроль состава пакета, манифестов и SHA-256 внутри каталогов самого раннера, проверка обязательных файлов и структуры, статическая проверка метаданных сборок и проверка отсутствия секретов (без вывода потенциальных секретов в лог).
4. **Публикация результатов и build artifacts в рамках утверждённой CI-политики:**
   - `GITHUB_TOKEN` workflow используется только с правами чтения (`permissions: contents: read`), без записи в репозиторий;
   - сборочные артефакты, отчёты тестов и логи публикуются как стандартные workflow artifacts или сводка запуска (step summary); срок хранения, лимиты объёма и состав сохраняемых файлов задаются утверждённой CI-политикой;
   - в артефакты и логи не попадают секреты, токены, данные CM, дампы памяти, пользовательские модели CAD, файлы реальных БД или полные снимки переменных окружения; логи проходят фильтрацию на секреты перед публикацией.

Запрещённая область hosted CI (безусловно, по `D-08` и P10.6):
- **live SOLIDWORKS** — запуск `SLDWORKS.exe`, живой среды SOLIDWORKS и её служб;
- **COM** — любые COM-вызовы, активации, `RegAsm` или обращения к COM-серверу SOLIDWORKS;
- **Credential Manager** — любое чтение, запись, перечисление или удаление записей CM (включая запись тестовых секретов в реальное хранилище раннера);
- **реальные DB** — любые предсуществующие производственные, пользовательские или ранее использованные проектные/изолированные БД (включая production DB и P-8 isolated DB), их копии и любые файлы БД вне одобренного уникального временного каталога конкретного одобренного теста; запрещены и их пути/метаданные;
- **production secrets** — реальные ключи API (включая ключ KIMI), токены, PAT с правами записи, реальные `AdapterSecret`; CI не выполняет реальных сетевых запросов к KIMI.AI без отдельного явного решения пользователя вне стандартного hosted CI;
- **deployment установленного AddIn** — копирование/замена/удаление файлов в папках установки AddIn (`C:\Program Files\SolidPilot\...`), `RegAsm`, изменение ключей реестра COM/SOLIDWORKS AddIns или операции с уже установленными компонентами;
- **любые L3/L4 операции без отдельного механизма и разрешения** (формулировка P10.6 сохранена дословно).

Граница по временным SQLite DB в hosted CI (уточнение Phase B §3.B):
- Временные SQLite DB в hosted CI разрешены **только** для конкретных тестов, которые одновременно:
  - **индивидуально рассмотрены** (проверены их код, пути БД, pipe, обработчики очистки и отсутствие обращений к реестру, CM, сети и внешним процессам);
  - **явно одобрены пользователем** для включения в hosted CI;
  - **используют временный изолированный каталог CI-runner** (уникальный каталог в пределах одного job, созданный внутри runner и удаляемый в конце теста, с явным заданием пути через механизм изоляции до инициализации Host);
  - **не обращаются к production DB, P-8 DB или другим пользовательским БД** — включая проверку отсутствия fallback на путь по умолчанию и отсутствие чтения метаданных пользовательских путей.
- **Не разрешать автоматический запуск всех SQLite-тестов** и не считать любой тест с SQLite автоматически безопасным.

Allowlist и default deny:
- В hosted CI разрешены только явно перечисленные в утверждённой задаче CI классы операций и тесты (allowlist). Любая операция, не классифицированная и не включённая явно в разрешённую область (включая операции, которые относятся или могут относиться к уровням L3/L4, а также любые L3/L4 операции без отдельного механизма и разрешения), запрещена до создания отдельного механизма и получения отдельного разрешения пользователя.
- Для безопасной работы с секретами и триггерами: workflow с исполнением кода из недоверенных источников не получает секреты и права записи; не использовать опасные триггеры с повышенным токеном без отдельного согласования пользователя (конкретная политика триггеров утверждается в задаче реализации CI).
