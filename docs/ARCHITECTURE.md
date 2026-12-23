# Architecture

## Three programs, one engine

```text
src/Trex.Core      platform-independent engine (class library)
src/Trex.Desktop   desktop app (Avalonia)            -> T-Rex.exe
src/Trex.Cli       terminal command
tests/             engine tests, headless UI tests, and the fake agent
```

`Trex.Core` holds everything that is not a window: platform services, the process runner, agent adapters, orchestration, sessions, skills, memory, settings and updates. `TrexCore` is the composition root both programs build. Code that differs between operating systems goes behind `IPlatformService`, so Core has one place that knows about folders, PATH, secure storage and notifications.

Agents and helper programs are started only through `ProcessRunner`: exact argument lists, no shell, UTF-8 standard input without a byte-order mark, concurrent output capture, timeouts, cancellation and whole-process-tree cleanup.

## The run loop

`RequestEngine` is the part worth reading first. It classifies the request, builds the prompt for the leader, parses the returned JSON plan into tasks, then schedules them: dependencies first, an agent that is healthy and able, the per-agent concurrency limit, and no two tasks owning the same file. Before the first write it asks for approval and takes the snapshot. Each executor returns its result and any messages; T-Rex verifies the claimed changes against the folder, delivers agent-to-agent questions as short read-only turns, then asks the leader to review. Session state is written after every step, which is what makes a crash recoverable.

## The approval path

`ExecutionAccess` is the single place that turns a request's permissions into what one invocation may do, for every adapter, so chat, question, plan, build, review and tester calls get the same rights. `ApprovalCoordinator` and `ScopedApproval` handle a decision: what it covers, how long it lasts, and whether it can be remembered at all. Sensitive gates cannot be remembered, and a saved approval never changes a permission switch. `CommandPolicy` produces the command rules each agent is started with, and `McpCallPolicy` decides what a connected tool call needs before it runs.

## The desktop UI

Views are built in C# rather than XAML, apart from the design system in `App.axaml`. `MainWindow` owns navigation, the command palette and the single-instance guard; `Workspace` is the controller between engine events and the views; the pages under `Pages/` are Home, Live work, Projects, Memory, Teams, Tools, AI Team, Skills, Activity, Downloads and Settings. A workspace panel beside the conversation shows what the current work produced: changes, browser pages, commands, previews and files. Theme tokens have light, dark and high-contrast sets, and text size scales the type ramp.

Model reasoning is never requested, read or displayed. Agent output is shown as text, and every message in the interface comes from what an agent returned or from what T-Rex itself did.


## Connected tool ownership

T-Rex owns the MCP tool layer for every enabled agent. It opens each connection, gives the agent tool names and schemas, validates requested calls, and returns tool results. Each request keeps its server session open across calls, including browser calls. An unavailable optional connection does not abort unrelated work. T-Rex never writes connection details into an agent's own configuration. Connected tool calls are deny-by-default: a server's tool names, descriptions and annotations are untrusted and never prove a call is harmless. A call runs without a question only when T-Rex itself classified it as read-only: T-Rex's own resource reads, the reviewed tools of servers T-Rex created (Graphify, the default research connection, the trex_control bridge), matched by object identity, never by name. Every other call asks the user with the exact server, tool, redacted arguments and a server fingerprint; the approval covers only that call and is compared again immediately before dispatch, and the Connected tools switch is read again before every call. A name can only make the question stricter (a delete needs Destructive actions on, a payment or send needs External communication on). Connection tests call a reviewed read-only tool automatically; any other test call is shown to the user first. Tests expire after 24 hours.

The trex_control bridge (offered under Full Access) checks the user's Browser, Network and Run commands switches at every call and again at the operation itself; Full Access never turns one on. Browser addresses on other computers also need Network. The terminal tool also needs the command approval policy and Full Access's shell-command effect. Agents can list skills but cannot enable one: that is the user's saved choice. OpenCode and Antigravity read their servers from a project file, so T-Rex writes the trex_control entry there; that entry names a token file under T-Rex's data folder (`TREX_CONTROL_TOKEN_FILE`, readable only by the user) and never holds the token itself.

The gateway also exposes listed MCP resources and URI templates as `trex_list_resources` and `trex_read_resource`. It validates the requested URI against the server's list or templates before reading it in the same session. Direct chat receives selected skills and connections. A resource-only server is verified by reading one listed resource; T-Rex does not show Connected on a handshake alone.

MCP validation follows capabilities the server actually exposes. Working tools remain usable when optional resource listing fails; a resource-only server must provide a readable resource. Agent process failures are recorded separately from server/tool failures, so a failed agent check does not revoke a previously verified connection. Antigravity uses one CLI process per turn. T-Rex retries once after a transient failure only when no write-capable tool started, after checking process health; T-Rex keeps conversation and project state outside that process. Autodesk bridge health requires a connected application with an open document before claiming it is ready for document work.

External web research uses a no-account T-Rex connection when network and MCP permissions are enabled. Projectless Build requests use a private writable folder per conversation. Follow-up turns reuse that folder; generated files appear as artifacts and can be saved elsewhere. The desktop stores the latest projectless session ID and follows continuation links for Home and Agent Room, while the agent prompt uses only recent turns.

The Autodesk host and plugins communicate through an authenticated local named pipe. Plugins reconnect after a host restart. The host asks a live plugin for current document information when discovery or document tools run, rather than treating connection-time metadata as current. Host, plugin, application and document status remain separate so a missing application never becomes an agent failure.

Configured OpenAI-compatible providers, including OmniRoute, are reached through the T-Rex Models adapter. A project stores its own provider and model choice per agent, inheriting global settings when absent. Each open project has its own Workspace, request state and session chain; windows share the process-wide agent registry and connection settings. Agent failures trigger a bounded health check before another request, while sign-in failures wait for renewed authentication.

CLI credentials remain with the provider's CLI. T-Rex launches its sign-in in a visible terminal, monitors a read-only account status command, and refreshes cards when the app regains focus or restarts. An API key stays in the existing secure store; T-Rex checks it with the provider's read-only endpoint when available. Failed embedded web navigation falls back to the system browser.

T-Rex 2 is one .NET 10 code base with three programs:

```text
src/Trex.Core      platform-independent engine (class library)
src/Trex.Desktop   desktop app (Avalonia UI)         -> T-Rex(.exe)
src/Trex.Cli       terminal command                   -> trex(.exe)
tests/             xUnit tests + a fake agent that speaks every agent protocol
```

The desktop app and the CLI use the same engine in-process and the same data folder, so a request started in one appears in the other's history.

## Why .NET 10 + Avalonia

T-Rex 1 was Windows-only (WPF on .NET Framework 4.8 with a PowerShell engine). Cross-platform needed a new UI stack and an engine that does not depend on Windows PowerShell. Options considered:

| Option | Why not chosen / chosen |
| --- | --- |
| Electron / Tauri (web UI) | Most comparable tools use Electron. Rejected to keep the footprint smaller and the engine in one language; Tauri would have split the engine (Rust/TS) from the existing .NET logic. |
| .NET MAUI | No Linux desktop support; macOS runs through Mac Catalyst. |
| Uno Platform | Viable; Avalonia has the larger desktop-first community and simpler code-only UI. |
| **Avalonia 12 (chosen)** | Mature cross-platform desktop UI for .NET (MIT); Windows, macOS and Linux from one code base; Skia rendering (consistent look, high-DPI/Retina aware); native accessibility bridges (UI Automation on Windows, NSAccessibility on macOS, AT-SPI on Linux); native macOS menu and Dock behaviour; self-contained packages with no runtime to install. |

.NET 10 is the current LTS release (supported until November 2028).

## Engine modules (Trex.Core)

| Namespace | Role |
| --- | --- |
| `Platform` | `IPlatformService` with `WindowsPlatformService`, `MacPlatformService`, `LinuxPlatformService`: data/log/cache folders, PATH discovery (Windows registry PATH; login-shell PATH on macOS/Linux), executable lookup (PATHEXT vs execute bit), known install locations, opening files/URLs/folders/terminals, notifications, start-at-login, and `ISecureStore` (DPAPI, Keychain via `security -i`, Secret Service via `secret-tool`, clearly-labelled file fallback). Nothing else in Core checks the OS, except two prompt hints that exist only because of Windows PowerShell's encoding. |
| `Runtime` | `ProcessRunner` starts agent/tool programs with exact argument lists (no shell), UTF-8 stdin without BOM, concurrent stdout/stderr, capped capture, timeouts, cancellation, whole-process-tree kill, owned-process tracking and sanitized command lines; npm `.cmd` shims unwrap to `node script.js`, other batch files refuse cmd.exe metacharacters. User terminals are separate: Desktop `NativeTerminalPane` owns Porta.Pty/ConPTY and a VT renderer on Windows; `InteractiveTerminalSession` supplies the explicit pipe compatibility shell. Neither accepts agent tool requests or bypasses agent approval. `TrexLog` records redacted lifecycle metadata, never terminal input/output. `Redactor`. |
| `Agents` | `IAgentAdapter` and CLI, Hermes, T-Rex Models and local model adapters; `AgentRegistry` (detection cache, health and recovery), `Discovery` (allowlisted scan, progressive health checks), `ToolLocator`, MCP config summary. |
| `Orchestration` | `RequestClassifier` and `RequestIntent` (mode and needed capabilities), `CapabilityRouting` and `ApprovalRules` (who can do it, what is missing, when to ask), `SkillRelevance` (Auto skills that matter), `RequestEngine` (direct route for chat, questions and plans; plan → approve → schedule → verify → deliver messages → review for work), `LeaderPlanParser` (canonical task ids, dependency resolution by id/title/alias, cycle detection, repair links), `ExecutorReply`, `Router` (presets, leader choice, local-only filter), `IEngineHost` (approval and questions, implemented by the desktop app and the CLI). |
| `Sessions` | Session model (messages, timeline, tasks, runs, artifacts, changes, usage, questions, snapshot), `SessionStore` (one JSON file per session + index, search, retention, crash recovery that respects sessions still owned by another T-Rex process), Markdown export. |
| `Skills` | Catalog (embedded, curated), `SkillManager` (validate, check compatibility, download with SHA-256, install, update, remove, custom skills, MCP servers, startup validation), `SafeArchive`. |
| `Settings` | Versioned settings with step-by-step migrations and backups, per-project profiles, crash-recovery state, export/import. |
| `Projects` | Ignore-aware project listing and change detection; `GitService` snapshots under `refs/trex/snapshots/` built with a temporary index (working tree, index and branches untouched), diffs, restore. |
| `Updates` | GitHub release lookup for this OS/processor, download, required ECDSA signature check of `SHA256SUMS.txt`, SHA-256 check, handing over to the bundled installer. |
| `TrexCore` | Composition root used by both programs; startup checks, team building, diagnostics, repair. |

## A request

```text
User request
  -> RequestClassifier (rules, no model call): Chat | Question | Plan | Build, and the capabilities it needs
  -> CapabilityRouting: which agents and tools have them (built-in browser, Playwright/Windows-MCP tools),
                        what is missing and its fix; LocalWebServer on 127.0.0.1 when a local page is needed
  -> RequestEngine
       Chat / Question / Plan -> one read-only run with a small prompt (no project scan, no plan protocol)
       Build:
       leader prompt (goal, project folder, file list, git status, team abilities, routing guidance,
                      earlier results, agent messages, user answers)
       -> leader agent -> JSON plan (CONTINUE | COMPLETE | BLOCKED | NEEDS_INPUT)
            invalid plan -> one repair attempt
       NEEDS_INPUT -> IEngineHost.AskUserAsync -> answer added to the context
       CONTINUE -> tasks with dependencies and owned files
            scheduler: dependencies satisfied, agent healthy and able, per-agent concurrency,
                       no overlapping files, approval before the first write (+ Git snapshot)
            executor prompt -> agent -> {"result", "messages"}
            verification of claimed file changes against the folder
            agent-to-agent questions delivered in short read-only turns (max 8)
       -> leader reviews (max 6 rounds) -> outcome
  -> events (messages, timeline, tasks, agent states) -> UI / terminal
  -> session saved after every step
```

Teams of local or text-only agents do not plan: a change request becomes one write task, anything else a direct answer.

**Nothing the UI shows is invented.** Messages come from what agents returned (their result text and their explicit `messages` array) or from what T-Rex did (assignments, notices, verification). Model reasoning is never requested, read or displayed: Codex `reasoning` items are ignored, Ollama `thinking` fields and `<think>` blocks are removed.

## Desktop app

Code-built views (no XAML except the design system in `App.axaml`): `MainWindow` (navigation, top bar, team panel, dialogs, toasts, command palette, shortcuts, native macOS menu, single instance via named mutex + pipe), pages under `Pages/`, `Workspace` as the controller between engine events and views. Theme tokens are resources with separate Light, Dark and High-contrast dictionaries; text size scales the type ramp. Long Agent Room conversations use a virtualized list; a session keeps at most 5,000 messages (oldest tool events go first).

## Data

### T-Rex Memory

`Trex.Core.Memory` is an isolated local knowledge/coordination subsystem. It uses a lazily created SQLite database with FTS5, opaque project identities, immutable access grants, provenance, transactional supersession, ledger activity, normalized imports and bounded context retrieval. Existing JSON storage is unchanged. `TrexCore.CreateRequest` binds project permissions; `RequestEngine.RunOnceAsync` checks the actual agent destination before injecting context. The existing capability gateway and on-demand CLI stdio MCP share one memory policy dispatcher. The desktop adds native Memory navigation and an inspectable Memory Used panel. See [Memory design and operations](MEMORY.md).

Schema 2 adds rebuildable versioned semantic generations and C# syntax metadata within the same database. Optional offline ONNX inference is behind `ILocalEmbeddingProvider`; unavailable models or inference failure preserve lexical retrieval. Canonical grants filter candidates before vector scoring. Source hashes fence stale code; project epochs prevent deleted memory from being recreated by active index jobs. Context V2 records bounded evidence categories and adapter-submission state. See [MEMORY.md](MEMORY.md).

See [INSTALL.md](INSTALL.md#where-t-rex-keeps-data). Existing settings and session files use atomic JSON; optional T-Rex Memory uses local SQLite. Settings contain no machine identity and no secrets, so they can be exported and, later, synced.

## Extension points

- New agent: implement `IAgentAdapter` (or derive from `CliAgentAdapter`) and register it in `AgentRegistry.CreateDefault`.
- New skill: a SKILL.md folder, a package, or a catalog entry.
- New platform behaviour: `IPlatformService`.
- New settings field: add it with a default; add a migration step when a field changes meaning.

Details: [DEVELOPMENT.md](DEVELOPMENT.md).
