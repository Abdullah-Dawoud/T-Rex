<p align="center">
  <img src="src/Trex.Desktop/Assets/trex-512.png" alt="T-Rex" width="150">
</p>

<h1 align="center">T-Rex</h1>

<p align="center">
  <a href="https://github.com/Abdullah-Dawoud/T-Rex/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Abdullah-Dawoud/T-Rex/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://github.com/Abdullah-Dawoud/T-Rex/releases"><img alt="Latest release" src="https://img.shields.io/github/v/release/Abdullah-Dawoud/T-Rex"></a>
  <img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-blue">
  <img alt="Platforms: Windows, macOS, Linux" src="https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux-lightgrey">
</p>

<p align="center"><b>One workspace where all the AI agents on your computer work together as a team, with shared memory and smart token spending.</b></p>

<p align="center">
  <a href="#download-and-install">Download</a> ·
  <a href="#highlights">Highlights</a> ·
  <a href="#features-in-detail">Features in detail</a> ·
  <a href="CONTRIBUTING.md">Contributing</a>
</p>

<p align="center">
  <img src="docs/images/demo.gif" alt="T-Rex at work: the agents run, the capability graph lights up as tools and files are used" width="900">
</p>

T-Rex is a desktop app, plus a `trex` terminal command, that runs a team of AI agents on your own computer. You describe the work, T-Rex plans it, hands each part to the right agent, and shows you the result.

## Why I built it

I kept switching between Claude Code and Codex. Every new model or feature made me want to try it on my own project, and every switch cost me the same thing: memory, notes and instructions lived in different places, and some of them just disappeared. Plugins, skills and tools were never shared between agents either, so I set them up again for each one.

T-Rex fixes that. Your agents stop being separate tools and start working as one team, on one project, with one shared project memory.

## Highlights

- **One team, many agents.** T-Rex detects the agents already on your computer, such as Claude Code, Codex, OpenCode and Antigravity, and puts them to work together. A leader plans, the others work in parallel, and no two tasks touch the same file at once. It goes beyond coding: research, design, documents and any other task your agents can do.
- **Auto team mode: no expertise needed.** Pick a team for your field, or just choose Auto. T-Rex reads your request, and only if the request needs extra tools, it finds the skills and MCP servers that fit and sets them up. A simple request gets none. It uses the programs and connections you already have, and can set up free, open-source alternatives from the catalog when you don't. For example, it can install Blender and its MCP server, then use a matching skill to drive it. Catalog items install after one question, or silently with Full Access. Anything from an outside source always asks first.
- **Spend tokens where they matter.** Give each agent a confidence level and a consumption limit. Your strongest model plans and takes the hard tasks. A cheaper or free one (for example DeepSeek through OpenCode) gets the routine work. If an agent fails or runs out of quota, its work moves to the next one automatically.
- **One memory for every agent.** Each agent keeps its own memory, so notes and instructions get lost when you switch. T-Rex keeps one local project memory that every agent can search, and it can import the history you already have from your agents, such as Codex and OpenCode.
- **Set up once, use everywhere.** Install a skill or MCP server one time and enable it for any agent or team. T-Rex runs the tool connection for all of them and checks every call. The catalog is curated, pinned to exact versions and checksummed, with free options marked.
- **A second opinion.** The leader reviews what another agent did, so no agent grades its own work.
- **Local.** No T-Rex account, no server, no telemetry. Desktop app and terminal, on Windows, macOS and Linux.

T-Rex is an early release, and I develop it continuously. I keep adding new skills and MCP servers and updating the library, so it grows with every release. See [Current state and known limitations](#current-state-and-known-limitations) and the [changelog](CHANGELOG.md).

## How it works

```mermaid
flowchart LR
    U([Your request]) --> L{{Leader agent<br/>plans the work}}
    L --> A[Strong agent<br/>hard tasks]
    L --> B[Cheaper or free agent<br/>routine tasks]
    L --> C[Any other agent<br/>on your computer]
    A & B & C <--> M[(Shared project memory)]
    A & B & C <--> T[[Skills and MCP tools<br/>set up once]]
    A & B & C --> R{{Leader reviews<br/>the result}}
    R --> O([You accept it])
```

1. You describe the work. T-Rex decides whether it needs a plan at all.
2. The leader splits it into tasks and gives each one to the agent that fits it best, by confidence and remaining quota.
3. Agents work in parallel, share one memory, and use the same set of skills and tools.
4. Another agent reviews the result, and you decide whether to accept it.

## Get started in a minute

1. Install at least one agent you already use and sign in to it.
2. [Install T-Rex](#download-and-install) with one command.
3. Open a project, or just start a chat, and describe what you want. Leave the team on Auto if you are not sure.

## See it in action

<table>
  <tr>
    <td colspan="2"><img src="docs/images/who-did-what.png" alt="Execution summary: Claude Code and OpenCode worked on the same request, with tokens and time per agent"><br><b>Several agents, one request.</b> Claude Code and OpenCode worked on the same request, and the summary shows the tokens and time each one used.</td>
  </tr>
  <tr>
    <td colspan="2" align="center"><img src="docs/images/graph-map.png" alt="The capability graph: agents, tools, files and skills, with similar tools folded into one counted symbol" width="380"><br><b>See everything at once.</b> Agents, tools, files and skills in one live graph. Many similar tools fold into a single symbol, like these 34 tools.</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/auto-team.png" alt="Pick a team, or leave it on Automatic"><br><b>Auto team mode.</b> Pick a team for your field, or let T-Rex choose for each request.</td>
    <td width="50%"><img src="docs/images/roles.png" alt="Agent roles: Primary Leader, Backup Leader, Backup Worker, Normal Worker"><br><b>Roles for every agent.</b> One leader plans and reviews. Backups take over when an agent fails.</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/confidence-consumption.png" alt="Confidence and consumption sliders for an agent"><br><b>Confidence and consumption.</b> Strong agents get the hard tasks, cheaper ones get the routine work, and nobody goes past the limit you set.</td>
    <td width="50%"><img src="docs/images/catalog.png" alt="Skills, MCP servers and programs in one list"><br><b>One library for every agent.</b> Skills, MCP servers and programs in one place, installed once.</td>
  </tr>
</table>

## Contents

- [Download and install](#download-and-install)
- [Features in detail](#features-in-detail)
- [Build from source](#build-from-source)
- [Where your data lives](#where-your-data-lives)
- [How it is put together](#how-it-is-put-together)
- [Current state and known limitations](#current-state-and-known-limitations)
- [Contributing](#contributing)
- [License](#license)

## Download and install

The one-command install is the primary route on every platform. It downloads the newest release, checks its signature and checksum, installs T-Rex for your user and starts it.

Windows (PowerShell):

```powershell
irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.ps1 -OutFile "$env:TEMP\trex-install.ps1"; powershell -ExecutionPolicy Bypass -File "$env:TEMP\trex-install.ps1"
```

Windows (Command Prompt):

```bat
powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.ps1 -OutFile $env:TEMP\trex-install.ps1; & (Join-Path $env:TEMP trex-install.ps1)"
```

macOS and Linux (Terminal):

```sh
curl -fsSL https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.sh | sh
```

Linux without curl:

```sh
wget -qO- https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.sh | sh
```

The installer shows the download progress, retries a dropped connection and resumes where it stopped.

These builds are unsigned: no Windows code-signing certificate and no Apple Developer ID is configured for this release. The release workflow refuses to publish a version tag without the signing secrets, so a build only goes out unsigned while the repository is deliberately set that way. The one-command install fetches the package with curl, which does not set macOS's quarantine flag, so an installed build starts without a Gatekeeper block. A package downloaded by hand in a browser is marked quarantined, and the first launch then needs the step in [docs/INSTALL.md](docs/INSTALL.md); on Windows an unsigned build shows a SmartScreen warning. Packages for Windows on x64 and ARM64, macOS on Apple silicon and Intel, and Linux on x64 and ARM64 are on the [releases page](https://github.com/Abdullah-Dawoud/T-Rex/releases) with a `SHA256SUMS.txt` and its signature, so a manual download can be checked before it is run.

[docs/INSTALL.md](docs/INSTALL.md) covers installing, verifying and updating. To build from source instead, see [Build from source](#build-from-source).

## Features in detail

### Projects

A project is a folder you open. T-Rex lists it, tracks what changes in it, and keeps settings per project: which agents take part, model and effort per agent, extra instructions sent to every agent, ignored folders, whether the project may be written at all, and whether it is trusted. The same project opened in the desktop app and in `trex` is one project, with one history.

### Agents

T-Rex starts an agent as a separate program with a fixed argument list and the prompt on standard input, working in the project folder. There is no "run any command" agent. Each adapter declares what it can do, which platforms it runs on, where its data goes, and how many runs it allows at once.

| Adapter | Runs | Stability |
| --- | --- | --- |
| Codex | `codex` | Stable |
| Antigravity | `agy` | Stable |
| Claude Code | `claude` | Stable |
| OpenCode | `opencode` | Stable |
| Hermes | `hermes` | Beta |
| T-Rex Models | any AI model you connect with your own API key | Beta |
| Ollama | local models through the Ollama server | Beta |

Availability depends on what is installed and signed in. T-Rex detects each agent, shows the state it found, and stops sending work to an agent that just failed. Sign-in runs the agent's own login in a visible terminal, so the credentials stay with the agent.

### Approvals and permission scopes

Permissions are separate switches, not one switch: read project files, read files outside the project, write project files, run commands, use the browser, control the computer, use the network, use MCP tools, send externally, and perform destructive actions.

Above them sits an approval mode: **Ask every time**, **Smart approvals**, or **Trust this session** (which resets when T-Rex restarts). A decision can be remembered at a scope that matches the thing it covers: once, this task, this session, this project, or this project with this provider. A remembered approval is checked again against the project and the capability before it is used, is listed under Settings, and can be revoked. There is no global always-allow.

Shell commands from an agent follow one policy. Without Full Access an agent may run a short list of read-only commands, such as `git status` and version probes, plus the exact commands you approved for this request. A denied command becomes a question that shows the whole command; a command longer than 2000 characters or spread over several lines cannot be shown in full, so it is refused rather than partly approved.

Full Access is granted per request, printed, confirmed once, recorded in `access-grants.jsonl`, and never saved. It widens what the agents and T-Rex's own tools may do for that request; the browser, computer control, sending and destructive switches keep their own answers.

### Plans and the live view

A request is classified before any model call: chat, question, plan, or build. Chat and question run once, read-only, with a small prompt. A build asks the leader agent for a JSON plan whose status is one of `CONTINUE`, `COMPLETE`, `BLOCKED` or `NEEDS_INPUT`, with tasks that carry dependencies, owned files, an executor, a phase and the output they owe. An invalid plan gets one repair attempt. A question goes to you, and your answer joins the context.

Tasks run in parallel where dependencies and file ownership allow, up to the per-agent and global limits, and two tasks never own the same file at once. Every claimed file change is verified against the folder, a task that declared an output it never produced does not count as done, and the leader reviews the result before T-Rex reports it. A review done by the agent that did the work is shown as "Checked by the agent itself", not as an independent review.

The plan is pinned above the conversation as it exists, not as it was promised: the bar shows done, left, the active task with a running timer, and the task list, all counted from the live task states.

### Skills

A skill gives agents extra know-how or an extra tool. Two kinds are supported: instruction skills in the open Agent Skills format (a folder with `SKILL.md`), and MCP tool servers. T-Rex never runs skill content itself; agents use a skill inside their own permissions.

The catalog ships inside the app, pinned to a commit with a SHA-256 for every file. Installing checks the operating system, the minimum T-Rex version and any required programs, shows the permissions the skill declares, and lets you set each one to always allow, ask each time, or do not allow. Skills are enabled per agent and per team, and a skill whose files changed since install is turned off at the next start.

### MCP servers and the catalogue

T-Rex owns the connected-tool layer for every agent: it opens the connection, gives the agent the tool names and schemas, validates each requested call and returns the result. Connected calls are deny-by-default. A call runs without a question only when T-Rex itself classified it as read-only, by object identity rather than by name. Every other call asks with the exact server, tool, redacted arguments and a server fingerprint, and the approval is compared again immediately before dispatch.

The Tools page is one list with a type on every row: skill, MCP server, connector, GitHub project, program or extension. Each row states its source, status and what it needs before anything is installed. Servers that need no account of their own come from the catalog; a server that needs a paid plan stays in the skill catalog instead.

### Memory

Memory is a local SQLite database with full-text search, kept per project. It holds project knowledge, sources, recent work, and anything you import: ChatGPT `conversations.json`, the verified Codex rollout subset, OpenCode session exports, and T-Rex session exports. Other formats are not supported and say so. Imports are previewed and matched to a project before anything is written; an uncertain match stays unassigned.

Search is project-scoped and uses lexical retrieval, with an optional local embedding model for semantic retrieval. When that model is unavailable, search falls back to lexical rather than failing. Current source and tests always outrank memory.

### Preview

When a request needs a page on this computer, T-Rex serves the project folder on the loopback address, at a port it picks. The server listens on the loopback address only, answers `GET` and `HEAD`, serves only files inside the project, never lists a folder, and never serves hidden files such as `.env` or `.git`. It stops with T-Rex. The embedded web preview loads local files from the previewed folder and pages on this computer; anything else is blocked.

### Changes, acceptance and undo

Every request records the files it changed, with the kind of change and the lines added and removed. A change T-Rex put back is marked as reverted rather than removed from the record. For a Git project, T-Rex saves a snapshot before the first write, under a ref of its own, using a temporary index so the working tree, the index and your branches are untouched. **Undo** restores that snapshot. Snapshot refs are deleted with the session they belong to.

When a build finishes, the result panel shows what the run verified and what it changed, and the decision is yours: **Accept result** records the session as accepted, **Request revision** opens the composer for your own words about what to change, and **Run again** repeats the request. T-Rex does not mark a build as accepted on your behalf.

## Build from source

### Prerequisites

| Requirement | Why |
| --- | --- |
| .NET 10 SDK | `global.json` holds the SDK pin, with roll-forward to a later feature band, and every project targets .NET 10. |
| Windows 10 (1809 or newer) or Windows 11, x64 or ARM64 | The desktop app is built for both, and the manifest declares Windows 10 and 11. |
| About 1 GB of free space on the build drive | The Windows build stops before compiling if less is free. |
| Internet access for the first restore | NuGet packages are restored from nuget.org. |
| No administrator rights | The app runs as the signed-in user (`asInvoker`), and installs nothing machine-wide. |

Git is not required to build. When it is present, the build stamps the commit into the assembly so two builds of the same version can be told apart.

### Build, test, run

From the repository root in PowerShell:

```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'

dotnet build Trex.slnx
dotnet test tests/Trex.Tests
dotnet test tests/Trex.Desktop.Tests
dotnet run --project src/Trex.Desktop
```

`dotnet run --project src/Trex.Cli -- help` lists the terminal commands, which include `trex run`, `trex doctor`, `trex agents`, `trex sessions`, `trex memory`, `trex skills`, `trex settings` and `trex repair`.

The engine tests start `tests/Trex.FakeAgent`, a program that speaks the protocols of Codex, Antigravity and Claude Code, so no account and no real agent are needed. The desktop tests render the Avalonia views headless. `TREX_ONLINE_TESTS=1 dotnet test tests/Trex.Tests --filter Online` downloads the catalog sources from GitHub and checks every file hash.

To keep everything in one folder, set `TREX_HOME` before running. The tests do this already, so they never touch your own settings or sessions.

### Notes for a first run

Nothing works until at least one agent is installed and signed in. T-Rex detects agents but does not install one or change an agent's global configuration on its own. On Windows the embedded browser depends on the WebView2 runtime.

## Where your data lives

Settings are a single `settings.json` with a schema version and step-by-step migrations; a file written by a newer version is read as far as possible and not rewritten until you change something. Each project has its own small profile, keyed by the project path, holding its agents, models, instructions, ignored folders, write permission and trust. Settings can be exported and imported, and every import prints the changes and asks before applying them.

| Data | Windows |
| --- | --- |
| Settings, project profiles, sessions, skills, backups | `%LOCALAPPDATA%\Trex` |
| Logs | `%LOCALAPPDATA%\Trex\logs` |
| Cache | `%LOCALAPPDATA%\Trex\cache` |

Sessions are one JSON file each, plus an index for listing and search, and are saved after every step of a request. T-Rex keeps no account, no server and no telemetry; the only outbound traffic is an update check, a skill or tool you install, and the agents themselves, which talk to their own providers under their own terms.

Secrets, where a skill or a provider needs one, go to the operating system's secure store (DPAPI on Windows, Keychain on macOS, Secret Service on Linux), not into settings or logs. Logs and diagnostics pass through a redactor that strips keys, tokens, passwords and private keys.

## How it is put together

### Three programs, one engine

```text
src/Trex.Core      platform-independent engine (class library)
src/Trex.Desktop   desktop app (Avalonia)            -> T-Rex.exe
src/Trex.Cli       terminal command
tests/             engine tests, headless UI tests, and the fake agent
```

`Trex.Core` holds everything that is not a window: platform services, the process runner, agent adapters, orchestration, sessions, skills, memory, settings and updates. `TrexCore` is the composition root both programs build. Code that differs between operating systems goes behind `IPlatformService`, so Core has one place that knows about folders, PATH, secure storage and notifications.

Agents and helper programs are started only through `ProcessRunner`: exact argument lists, no shell, UTF-8 standard input without a byte-order mark, concurrent output capture, timeouts, cancellation and whole-process-tree cleanup.

### The run loop

`RequestEngine` is the part worth reading first. It classifies the request, builds the prompt for the leader, parses the returned JSON plan into tasks, then schedules them: dependencies first, an agent that is healthy and able, the per-agent concurrency limit, and no two tasks owning the same file. Before the first write it asks for approval and takes the snapshot. Each executor returns its result and any messages; T-Rex verifies the claimed changes against the folder, delivers agent-to-agent questions as short read-only turns, then asks the leader to review. Session state is written after every step, which is what makes a crash recoverable.

### The approval path

`ExecutionAccess` is the single place that turns a request's permissions into what one invocation may do, for every adapter, so chat, question, plan, build, review and tester calls get the same rights. `ApprovalCoordinator` and `ScopedApproval` handle a decision: what it covers, how long it lasts, and whether it can be remembered at all. Sensitive gates cannot be remembered, and a saved approval never changes a permission switch. `CommandPolicy` produces the command rules each agent is started with, and `McpCallPolicy` decides what a connected tool call needs before it runs.

### The desktop UI

Views are built in C# rather than XAML, apart from the design system in `App.axaml`. `MainWindow` owns navigation, the command palette and the single-instance guard; `Workspace` is the controller between engine events and the views; the pages under `Pages/` are Home, Live work, Projects, Memory, Teams, Tools, AI Team, Skills, Activity, Downloads and Settings. A workspace panel beside the conversation shows what the current work produced: changes, browser pages, commands, previews and files. Theme tokens have light, dark and high-contrast sets, and text size scales the type ramp.

Model reasoning is never requested, read or displayed. Agent output is shown as text, and every message in the interface comes from what an agent returned or from what T-Rex itself did.

## Current state and known limitations

The version this checkout builds is in the [`VERSION`](VERSION) file at the repository root. T-Rex is usable, and it is early.

- Real-device testing is Windows only. [`reports/platform-compatibility.md`](reports/platform-compatibility.md) (dated 2026-09-24, and written before the current version) records one Windows 10 Pro x64 machine tested end to end; macOS and Linux are supported in source and exercised by CI on hosted runners, which do not start a desktop session.
- Four adapters are marked Stable (Codex, Antigravity, Claude Code and OpenCode) and the rest are Beta. A beta adapter has not been run against enough real accounts to call it settled.
- Parallel work is kept apart by file ownership, not by separate Git worktrees. That is weaker for broad changes, and worktree isolation is listed as future work in [`docs/ROADMAP.md`](docs/ROADMAP.md).
- There is no budget limit. Usage is shown only where an agent reports it, and it is never estimated.
- These builds are unsigned: no certificate is configured for this release, so an unsigned Windows build gets a SmartScreen warning and a hand-downloaded macOS build needs the first-launch step in [`docs/INSTALL.md`](docs/INSTALL.md). The one-command install avoids the macOS block because curl does not set the quarantine flag. [`reports/platform-compatibility.md`](reports/platform-compatibility.md) records the same state.
- T-Rex does not intercept an agent's own shell. A command an agent runs itself, outside T-Rex's tools, does not pass through these approvals, and at a high native access level such a command can run without asking.
- On Windows the data folder inherits your profile's permissions. On a shared computer, keep it in a profile only you can sign in to.
- Memory import covers ChatGPT, Codex, OpenCode and T-Rex exports only. Other history formats cannot be imported.

## Contributing

[`CONTRIBUTING.md`](CONTRIBUTING.md) has the rules: keep `Trex.Core` platform-independent, add agents as adapters rather than as command runners, and record runtime dependencies in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

[`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) covers the build, the tests, the skill catalog, adding an adapter and settings migrations. `docs/` is indexed in [`docs/README.md`](docs/README.md), and [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) is the longer version of the section above.

## License

T-Rex is open source under the MIT License. The full text is in [LICENSE](LICENSE).
