# SolidPilot — Project Instructions

## 1. Project identity and objective

SolidPilot is an intelligent engineering platform built around SOLIDWORKS integration. It is not merely a natural-language wrapper around CAD commands. Its long-term direction is to represent engineering objects, geometry, parametric intent, assembly relationships, mechanisms, and reconstruction workflows in structured, verifiable forms.

The immediate task is the first bounded implementation stage: **SolidPilot AI Chat / AI Integration v0.1**.

The project is developed locally with Claude Code using KIMI.AI as the cloud model provider. GitHub is the source-control and review point for the project.

Working directory:
`C:\Users\v.belov\source_work\SwPilot\work`

Do not assume that this directory is the Git repository root until verified. Inspect the actual repository and its remotes.

## 2. Current approved decisions

Treat these as project constraints unless the user explicitly changes them:

- CAD target: SOLIDWORKS 2019 API.
- Existing SOLIDWORKS AddIn target: C# / .NET Framework 4.8.
- SWAPI MCP Server is a separate C# / .NET 10 component.
- SolidPilot desktop UI: WPF.
- UI-to-local-host IPC: Named Pipes.
- The AI platform for this project is cloud-based KIMI.AI.
- Ollama and local LLMs are not part of the approved baseline.
- Implement `ILLMProvider` as a provider abstraction, but implement only `KimiProvider` in this stage.
- The first deliverable is a working chat with streaming responses, conversation history, cancellation, and error handling.
- The first AI Chat stage must work without SOLIDWORKS running.
- No CAD execution, geometry reconstruction, or engineering-tool invocation is included in this stage.
- Keep the UI and local host as separate processes. The intended UI target is .NET Framework 4.8; the intended host target is .NET 10. Verify actual project files and compatibility before implementation.
- Use JSON contracts across the Named Pipes boundary. Keep contracts compatible with both target frameworks; do not expose framework-specific types across IPC.
- Use SQLite for conversation metadata and message history unless the existing repository contains an approved alternative.
- Store API credentials in Windows Credential Manager or another explicitly approved secure local secret store. Never store secrets in source code, ordinary configuration, SQLite, logs, or Git.

These decisions describe the intended architecture. They do not prove that any component has already been implemented. Inspect the repository and report actual implementation status.

## 3. AI provider integration

Use the official KIMI.AI API documentation and verify current API details before coding:
- base URL and API region;
- authentication method;
- available model identifiers and account access;
- Chat Completions request/response format;
- streaming/SSE behavior;
- cancellation behavior;
- JSON or structured-output support;
- rate limits and error response format.

Do not confuse KIMI.AI's application API with Kimi Code / Claude Code gateway configuration. Credentials, endpoints, models, and product entitlements must not be assumed interchangeable.

Keep provider-specific HTTP payloads and response parsing inside `KimiProvider`. Application and UI layers must use SolidPilot-owned contracts.

Use `HttpClient` with deliberate lifetime management and cancellation. Parse SSE incrementally; do not assume each network read corresponds to one complete event or JSON object. Handle stream termination and provider errors explicitly.

Model identifiers must be configurable and verified against the user's account. Do not hard-code an unverified model name as a guaranteed default.

## 4. Intended logical components

Use these responsibilities as architectural guidance, adapting names and boundaries to the actual repository where appropriate:

- **SolidPilot.UI** — WPF chat interface and user interaction.
- **SolidPilot.ApplicationHost** — local process hosting application services.
- **SolidPilot.Contracts** — versioned IPC DTOs and message contracts.
- **SolidPilot.Abstractions** — provider and application-facing interfaces where useful.
- **SolidPilot.AI** — `ILLMProvider`, `KimiProvider`, request orchestration, prompt/context handling, response validation.
- **SolidPilot.Infrastructure** — Named Pipes, SQLite, secret storage, HTTP and logging infrastructure.

Do not create every suggested project or abstraction mechanically. First inspect the solution. Reuse existing projects and naming conventions where this preserves a coherent architecture. Explain any material deviation.

## 5. IPC requirements

Named Pipes is the approved UI-to-host transport.

Messages should have an explicit protocol version, message identifier, message type, and payload. Requests and streaming events must be correlated using stable request/conversation identifiers.

At minimum, design for:
- sending a user message;
- accepting and identifying a request;
- streaming response chunks;
- completion, failure, and cancellation events;
- cancelling an active request;
- creating, listing, opening, and deleting conversations;
- reading and updating non-secret settings;
- checking provider connectivity.

Handle reconnects, host shutdown, malformed messages, concurrent requests, and bounded message sizes. Do not allow a long-running stream to prevent cancellation or other control messages from being processed.

The exact wire format and concurrency model must be documented and tested. Do not assume an arbitrary JSON framing strategy is safe for a byte stream; implement explicit message framing.

## 6. Conversation and persistence requirements

Persist conversations and messages in SQLite. Keep the data model simple for v0.1 and version schema changes.

Support:
- creating a conversation;
- listing and reopening conversations;
- persisting user and assistant messages;
- tracking message/request status;
- deleting a conversation;
- restoring history after application restart.

Do not resend an unlimited conversation history to the model. Provide a configurable or well-defined context-window policy. Summarization and advanced memory management are later features unless explicitly requested.

## 7. UI scope for v0.1

Implement a functional WPF chat, not a visual prototype.

Required:
- conversation list and new-conversation action;
- message history;
- input area and send action;
- streaming assistant output;
- cancellation of the active request;
- provider/host connection status;
- model indication;
- clear error display;
- settings workflow for provider configuration without exposing the secret;
- copy message text.

Keep the UI responsive. Use asynchronous operations and correctly marshal UI updates to the WPF dispatcher.

Do not add attachments, image input, voice, elaborate Markdown editing, agent tool calls, or CAD controls in this stage unless separately approved.

## 8. Reliability and security

- Handle missing/invalid credentials, unavailable models, HTTP failures, rate limits, timeouts, network loss, malformed responses, and interrupted streams.
- Retry only transient failures and avoid accidental duplicate user requests.
- Propagate cancellation from UI through IPC, application services, HTTP request, and stream processing.
- Never log authorization headers, API keys, or secrets.
- Avoid logging full prompts or conversation content by default.
- Do not upload CAD files, drawings, or other local project files to KIMI.AI automatically.
- Treat model output as untrusted input. JSON parsing and schema validation do not make a response safe to execute.
- No model response may directly execute shell commands, arbitrary code, or SOLIDWORKS operations.

## 9. GitHub workflow

GitHub is the project's remote source-control and review point.

At the start of a task:
1. Inspect repository root, `git status`, branch, remotes, and recent commits.
2. Identify pre-existing modifications and preserve them.
3. Check whether the current branch is appropriate for the task.

During implementation:
- make focused changes;
- keep generated binaries, local settings, databases, logs, credentials, and machine-specific paths out of Git;
- update `.gitignore` when required, after checking existing rules;
- do not rewrite history or force-push;
- do not silently commit or push.

Before proposing a commit:
- inspect `git diff` and staged changes;
- verify no secrets or unrelated files are included;
- run relevant build/tests;
- use a concise commit message describing the actual change.

Commit and push only when explicitly requested by the user. Report branch, commit, and remote state accurately.

Do not assume a GitHub repository name or remote URL. Read it from `git remote -v` and repository configuration.

## 10. Implementation workflow

Work in small, verifiable increments:

1. **Repository reconnaissance** — inspect existing files, Git state, solution layout, SDKs, and applicable instructions. Do not edit during reconnaissance.
2. **Solution skeleton** — create or adapt projects and build configuration.
3. **Contracts and IPC** — define versioned DTOs, framing, client/server, and tests.
4. **KIMI.AI provider** — verify API details, implement connection test, non-streaming request, streaming SSE, cancellation, and error mapping.
5. **Conversation persistence** — SQLite schema, repository, and restart recovery.
6. **WPF chat** — conversation list, input, streaming output, cancellation, and status.
7. **Integration verification** — full UI-to-provider round trip and failure-path tests.
8. **Documentation** — setup, configuration, architecture, protocol, and troubleshooting.

Do not skip validation to make progress appear faster. Do not claim an integration test passed if it was not run against a real, authorized API connection.

If the user requests step-by-step execution, stop after the current logical step and report results. Otherwise, complete the bounded task autonomously when requirements are clear.

## 11. Build and compatibility discipline

- Verify installed .NET SDKs and targeting packs before choosing project settings.
- Preserve the .NET Framework 4.8 boundary for the intended WPF UI unless explicitly changed.
- Use .NET 10 for the intended local host only after confirming the installed SDK and deployment assumptions.
- Keep shared contracts compatible with both processes. A compatible .NET Standard target may be considered, but verify package and language compatibility rather than assuming it.
- Do not upgrade the existing SOLIDWORKS AddIn or SWAPI projects as part of AI Chat work.
- Do not modify unrelated SOLIDWORKS or SWAPI code.
- Use the actual SOLIDWORKS 2019 API only when a later, explicitly approved task requires CAD integration.

## 12. Acceptance criteria for AI Chat v0.1

The stage is complete only when:
1. The solution builds using the intended target frameworks.
2. UI and host communicate over Named Pipes.
3. The host can validate KIMI.AI connectivity using a securely stored key.
4. A user can send a message and receive a real KIMI.AI response.
5. Streaming output appears incrementally in WPF.
6. Cancellation reaches the provider request and stops stream processing.
7. Conversations and messages persist in SQLite and restore after restart.
8. Relevant failure cases are handled and shown clearly.
9. No secret is present in source, logs, local files tracked by Git, or commits.
10. The chat works when SOLIDWORKS is not running.
11. Tests cover IPC framing/contracts and relevant application behavior.
12. Documentation explains setup and known limitations.

## 13. Explicitly out of scope

Unless the user separately authorizes them, do not implement in this stage:
- SOLIDWORKS API integration;
- CAD command execution;
- geometry analysis or reconstruction;
- Feature Graph IR or Assembly Graph IR;
- Engineering Object Model;
- mechanism/component library;
- drawing reconstruction;
- autonomous agent loops or tool execution;
- local LLM/Ollama integration;
- additional AI providers;
- automatic upload of local CAD documents.

## 14. Required completion report

At the end of each implementation task, report:
- actual repository root and branch;
- what was implemented;
- files/projects changed;
- build and test commands run, with actual results;
- any tests not run and why;
- known limitations;
- Git status;
- whether any commit or push occurred.

Clearly label proposed architecture separately from implemented functionality.
