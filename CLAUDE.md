# SolidPilot — Project Instructions

## 1. Project identity and immediate objective

SolidPilot is an intelligent engineering platform for CAD models, assemblies, engineering relationships, mechanisms, and engineering documentation. Its long-term architecture is based on structured engineering objects and CAD-independent representations.

The approved first product stage is **SolidPilot AI Chat v0.1**: a functional WPF chat connected to KIMI.AI Cloud, with a separate local Application Host, Named Pipes IPC, streaming responses, local conversation history, cancellation, and error handling.

Working directory:
`C:\Users\v.belov\source_work\SwPilot\work`

Do not assume this is the repository root. Determine the actual local repository root from the local filesystem.

## 2. Absolute GitHub isolation rule

**Claude Code must work exclusively with the local working copy. It must not access GitHub or any remote repository.**

Prohibited:
- GitHub web interface, API, MCP, CLI, browser automation, or other remote access;
- `git fetch`, `git pull`, `git push`;
- remote branch inspection;
- remote repository searches, PRs, issues, commits, or file reads;
- adding, changing, or using remote configuration;
- any command or tool communicating with a remote Git server.

Do not verify GitHub state, remote URLs, or synchronization. Do not request GitHub credentials or access.

The user alone synchronizes the local repository with GitHub. If remote synchronization appears necessary, stop and tell the user; do not perform it.

Allowed local Git operations when relevant: `git status`, inspect current local branch, local commits, local diffs, and tracked files. Create a local commit only when explicitly authorized. Never rewrite history, force-update refs, or silently commit.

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

Do not inspect remotes or communicate with GitHub.

During reconnaissance, do not edit, move, rename, delete, or generate project files. Do not run formatters or generators that modify files. Do not change package versions or create a solution/project.

If reconnaissance is the requested task, report findings and stop. Preserve all pre-existing user changes.

## 5. Scope discipline for AI Chat v0.1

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

These names describe logical responsibilities, not a mandatory project count:
- `SolidPilot.UI`;
- `SolidPilot.ApplicationHost`;
- `SolidPilot.Contracts`;
- `SolidPilot.Abstractions`;
- `SolidPilot.AI`;
- `SolidPilot.Infrastructure`.

Inspect the existing solution first. Reuse projects and conventions when appropriate. Do not mechanically create every suggested project or duplicate existing functionality.

Implementation sequence:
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

At the end of each implementation task, report:
- actual local repository root;
- current local branch;
- files/projects changed;
- what was implemented;
- build/test commands and actual results;
- tests not run and why;
- known limitations;
- local `git status`;
- whether a local commit was created.

Do not report remote state, GitHub state, or synchronization status: Claude Code is prohibited from accessing those systems.

Clearly label implemented and verified, implemented but not verified, planned, proposed, and blocked.

## 15. Governing project documents

1. `SolidPilot — Project Context.md` — current decisions, status, and roadmap.
2. `SolidPilot AI Integration Specification.md` — detailed AI Chat v0.1 requirements.
3. `SolidPilot Technical Architecture Specification v1.md` — platform architecture.
4. `CLAUDE.md` — mandatory local development constraints.

`SolidPilot Technical Architecture Specification v0.md` is historical. Later approved decisions take precedence.

`F_1.txt` is a historical technical report about a previous CAD/MCP implementation, not proof of the current codebase. Verify any claimed implementation against locally available source code.

If project documents conflict or an instruction is ambiguous, stop and report the conflict rather than silently choosing a new architecture.
