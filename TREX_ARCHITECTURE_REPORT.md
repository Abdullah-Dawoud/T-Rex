# T-Rex Architecture Report

How T-Rex works from the Send button to the provider and back. Every claim names the file and type where it lives, so you can open the code and check it.
All paths are relative to the repository root. `Core` means `src/Trex.Core` (no UI). `Desktop` means `src/Trex.Desktop` (Avalonia UI).

---

## 0. Map of the solution

| Project | Role |
|---|---|
| `src/Trex.Core` | The engine. No UI code. Owns classification, team selection, planning, task execution, verification, recovery, memory, skills, settings and session storage. |
| `src/Trex.Desktop` | The Avalonia app. `Workspace` is the view-model that talks to `TrexCore`. Pages draw the screen. |
| `src/Trex.Cli` | Command line front end over the same `TrexCore`. |
| `tests/Trex.Tests` | Core tests. |
| `tests/Trex.Desktop.Tests` | Headless Avalonia UI tests. |

The most important types:

* `Core/TrexCore.cs` — `TrexCore`: the facade. `BuildMembers`, `Router()`, `CreateRequest(...)`, `Skills`, `Memory`, `Sessions`, `Registry`, `Platform`.
* `Core/Orchestration/RequestEngine*.cs` — `RequestEngine`: one instance per request. Runs the whole lifecycle (`RunAsync`).
* `Core/Orchestration/RequestIntent.cs` — `RequestClassifier`, `RequestIntent`, `RequestKind`, `NeededCapability`.
* `Core/Orchestration/CapabilityRouting.cs` — `CapabilityRouting.Plan`: which tools a request needs and what is missing.
* `Core/Orchestration/CapabilityTree.cs` — `CapabilityTree`: hierarchical skill, MCP and program tree for Team · Auto.
* `Core/Skills/SkillEquipper.cs`, `SkillManager`, `ReviewedSkillPackages` — equip and install reviewed skills.
* `Core/Orchestration/ExecutionAccess.cs` — `ExecutionAccess.For`: the single rule that turns permissions into rights for one provider call.
* `Core/Agents/*Adapter.cs` — one adapter per provider (see section 1.6).
* `Core/Teams/AutoTeams.cs` — `AutoTeams.Resolve`: the rule-based Team · Auto.
* `Core/Sessions/*` — `Session`, `SessionStore`, `ContextBreakdown`, `ConversationRewind`, runtime events.
* `Core/Memory/*` — `MemoryStore`, `MemoryContextEngine`, `MemoryTools`, `MemoryMcpServer`.
* `Desktop/Workspace*.cs` — `Workspace` (partial class split by topic).
* `Desktop/Pages/HomePage*.cs` — the chat screen. `WorkspacePanel*.cs` — the side panel.

---

## 1. End-to-end message lifecycle

### 1.1 Press Send (Desktop)

1. The user types in the composer on `Desktop/Pages/HomePage.cs` and presses Send (or Enter).
2. `HomePage` calls `Workspace.StartAsync(request, teamId, agentIds, continueFrom, cloneOf, mode, resumeInterrupted)` in `Desktop/Workspace.cs`. Edit, retry and "Build this plan" call the same method with `continueFrom`, `cloneOf` or `mode` set.
3. The user's bubble is drawn by `HomePage.RefreshUserBubble()` and `HomePage.Bubble(...)`. Its Edit and Undo icon buttons come from `HomePage.RewindActions` in `Desktop/Pages/HomePage.Rewind.cs`.

### 1.2 `Workspace.StartAsync`: everything that happens before the engine exists

In order (line numbers refer to `Desktop/Workspace.cs` at the time of writing):

1. **Guards.** A request already running → toast and stop. Empty text → stop. `StorageCapacity.Check` → stop when the disk is full.
2. **Conversation continuity.** If a conversation is on screen for the same project (or both projectless), `continueFrom` becomes that session. A session of another project → "Open the original project".
3. **Recovery state.** Unresolved uncertain writes from an interrupted earlier turn make the request `inspectionOnly`: Ask mode, read-only, and only agents with `Adapter.CanEnforceReadOnly`. A distinct new write request clears the block and adds an "uncertain write" note instead.
4. **Classification.** `RequestClassifier.Classify(request, mode, project, hasAttachments)` — pure regex, no model call, microseconds. Result: `RequestIntent(Kind, Needs, Why)`. See 1.3.
5. **Projectless handling.** No project → `RequestClassifier.WithoutProject(intent)` and a T-Rex owned folder from `ConversationWorkspace.GetOrCreate(...)`. Work that needs existing project files is refused with a toast.
6. **Read-only project guard.** A Build that edits a project that has `AllowWrites == false` is refused.
7. **Members.** `Core.BuildMembers(profile, teamId, agentIds)` builds the `TeamMember` list (adapter, model, effort, privacy, `CanWrite`, `CanReadFiles`). `Workspace.Members()` caches this for a short time.
8. **Team · Auto.** `AutoTeams.Resolve(Settings, profile, request)` returns the combined `JobTeam` plus an `AutoSelection` that says why each team was picked and which were skipped. It is rule based (regex, 200 ms timeout), costs nothing and sends nothing. A toast "Auto team — Using: …" shows the choice. A manual team skips this and uses `DepartmentCustomization.Resolve`. The team can force `ReadOnly` approval (members lose `CanWrite`) or `LocalFirst` efficiency (members are pinned to local models).
9. **No agent ready?** Toast. Only cloud agents and the network is down → the message is queued in the composer (`QueueComposerMessage`).
10. **Capability plan.** `CapabilityRouting.Plan(intent, router.Filter(members), permissions, toolServers, ...)` lists tools to hand out and what is `Missing`. Blocking gaps go through `ResolveMissingAsync` (a dialog), except under Full Access where `TurnOnTool` and `InstallTool` fixes run silently through `Workspace.FixAsync`.
11. **Creative production bridge.** For Build requests that are media production (or, in Auto, where `CapabilityTree` names `program:ffmpeg`), `CreativeProduction.Gaps(...)` checks ffmpeg, a voice engine, ImageMagick and Blender. In Auto these become one checklist (`Ui.ChecklistAsync`) — or install silently under Full Access.
12. **Production tool approval** (Build only): `ApproveProductionToolsAsync`.
13. **Attachments.** Prepared by `Core.Attachments.PrepareAsync` (video frames if the user agrees). A plan says what goes to which provider; the user confirms before files leave the computer.
14. **Privacy disclosure.** Once per project (or once for projectless chat) the user acknowledges which cloud services get project data.
15. **Skills.**
    * Team · Auto and not inspection-only → `Workspace.EquipFromTreeAsync(intent, SkillContext(request))`. It walks `CapabilityTree.Traverse`. If the tree names nothing, it returns at once (this is the greeting fast path, see section 5). Otherwise `SkillEquipper.Missing(...)` finds reviewed skills not yet installed. Full Access installs them silently with `Core.Skills.InstallAsync`; otherwise one checklist asks.
    * `SkillSelection.Resolve(installed, intent, context, projectSkills, teamPins, overrides)` picks the skills for this request. `SkillRelevance.IsRelevant` is the rule: Chat gets none (except web research servers when the network is needed), tree-owned skills follow `CapabilityTree.Wants`, others follow regex rules and prefix families.
    * `SkillManager.PolicyAllows` filters by permissions. Skills that need consent ask once ("Use the skill …?"), or are added silently under Full Access or "Trust this session".
16. **Context and engine creation.**
    * `AutoCompactIfNeeded()` when the visible session is near its context limit (see section 3.1).
    * `ConversationContext(...)` builds the `previous` text from earlier turns.
    * `CaptureNativeWorkspaceGrant(profile, owner)` returns a callback that is true while Full Access is on (section 3.2).
    * `Core.CreateRequest(...)` in `Core/TrexCore.cs` builds `RequestEngine` with a big `RequestOptions` (members, instructions, MCP servers, previous context, capabilities, intent, timings, Full Access callback, memory grant, backup models and so on).
17. **Persist.** `engine.PersistBeforeDispatch()` saves the session before any provider runs. If it fails, the message goes back into the composer and nothing is sent.
18. The thread, live view and engine events are attached, and `engine.RunAsync(...)` starts on a background task. `HomePage` shows live progress through `HomeLiveView`, `LivePlanBar` and `HomeLiveProjection`.

### 1.3 Classification: `RequestKind`

`RequestClassifier.Classify` returns one of four kinds. In **Auto** mode `Auto(...)` decides in this order:

| Order | Test | Kind |
|---|---|---|
| 1 | Empty text | Chat |
| 2 | `SmallTalk()` regex (hi, hello, thanks, who are you, ...; at most 80 characters; no attachments) | **Chat** |
| 3 | `PlanRequest()` | Plan |
| 4 | Imperative verb and the request needs edit, shell, computer control, destructive or external communication | **Build** |
| 5 | Starts like a question or ends with `?` | Question (or Build when phrased "can you fix…") |
| 6 | Needs acts, or imperative | Build |
| 7 | Three words or fewer | Chat |
| 8 | Anything else | Question |

Explicit modes override: Ask → Question (or Chat for small talk), Plan → Plan, Build → Build. Chat clears all needs. Anything that is not Build strips edit, shell, computer, destructive and external-communication capabilities.

### 1.4 `RequestEngine.RunAsync` (Core)

`RunAsync` → `RunOwnedRequestAsync` in `Core/Orchestration/RequestEngine.cs`:

1. Record the user message, timeline "Request received", `RecordExecutionDecision`, and emit `RequestStarted`, `TeamSelected`, `PlanCreated` runtime events.
2. Missing capabilities become timeline warnings; the tool list is logged.
3. `PersistBeforeDispatch()` again (storage guard).
4. A saved clarification question, if the session has one, is asked again (`AskInteractiveAsync`).
5. **Build only:** blender binding and `ProductionToolProblemAsync` (are required production tools ready?). A problem ends the request as BLOCKED.
6. **Health check:** `AgentRegistry.EnsureHealthyAsync` for every member (Build) or only the leader (everything else). A cached healthy result returns at once; an unhealthy one runs `CheckHealthAsync` with a 20 s limit.
7. A Windows Antigravity Full Access incompatibility ends the request early with an explanation.
8. **Branch on kind:**
   * Chat, Question, Plan → `DirectRouteAsync` (section 1.5).
   * Build → the planned route (section 2.2).

### 1.5 The direct route (Chat, Question, Plan)

`DirectRouteAsync`:

1. Pick a responder: the team's pinned "executor" or `PickResponder(needsFiles)` — the leader if it is healthy and has not failed recently, else the first healthy member.
2. Build a small prompt with `BuildDirectPrompt`. Chat: a two-line instruction, the project folder name, and at most 1500 characters of earlier context. Question and Plan add the team brief, a project file inventory (20 to 150 files), project instructions and attachments.
3. `CallAgentAsync(..., direct: true, allowFallback: true)` (section 2.4).
4. `PlainReply` unwraps a reply that the provider wrapped in JSON; the text is saved as a Result message and the timeline says "Replied" or "Answered".
5. `Complete(...)` stores the outcome, usage and timing and raises the finished event.

There is no project scan, no baseline snapshot, no planning protocol and no task graph in this route.

### 1.6 Provider adapters (`Core/Agents`)

`CallAgentAsync` → `RunOnceAsync` → `RunAdapterOnceAsync` fills an `AgentInvocation` (prompt, working directory, `AllowWrites`, `AllowCommands`, `AllowNetwork`, model, effort, timeouts, MCP servers, skills, memory tools, native conversation id) and calls the member's `ProviderAdapter`:

| Adapter | File | Notes |
|---|---|---|
| Antigravity | `AntigravityAdapter.cs` | Native workspace autonomy under Full Access; can continue a native conversation for plain chat (`nativeChat` condition in `RunAdapterOnceAsync`). Windows command auto-approval has a compatibility note. |
| OpenCode | `OpenCodeAdapter.cs` | Uses the project `opencode` configuration; the control bridge is written by `ControlBridgeConfig.EnsureOpenCode`. |
| Claude Code | `ClaudeCodeAdapter.cs` | CLI agent (`CliAgentAdapter` base). Receives the control bridge MCP server in Build tasks. |
| Codex | `CodexAdapter.cs` | CLI agent. Receives the control bridge in Build tasks. |
| Others | `GeminiCliAdapter.cs`, `HermesAdapter.cs`, `OllamaAdapter.cs` | Gemini CLI, Hermes, local Ollama (local-only privacy). |

`AgentRegistry` (`Agents/AgentRegistry.cs`) keeps health, availability (rate limit, usage exhausted, sign-in), recent failures and detection per adapter. Before the adapter starts, `RunAdapterOnceAsync` also: reserves a concurrency slot (`_dispatchGates`), checks the privacy and memory-sharing grant (`CanReceiveSessionContext`), checks budget and time limits, appends `HostIdentity`, attaches memory (`MemoryFor`), reserves the dispatch (`ReserveDispatch`, which saves a checkpoint), then starts inactivity and stall monitors. The result is an `AgentRunResult` (`Outcome`, `Text`, `Reason`, `Failure`, `SideEffectsPossible`, `FallbackEligible`, `ExitCode`, usage).

---

## 2. Multi-agent orchestration and routing

### 2.1 Team · Auto versus manual teams

* **Manual team.** The user picks a `JobTeam` (or none). `DepartmentCustomization.Resolve` returns it. Its brief goes into every prompt, its approval level and efficiency hint constrain members, and its pinned skills are candidates for the request. `ProfessionalDepartments` (`Core/Teams/ProfessionalDepartments.cs`) derives the `ExecutionShape` — `Direct` for Chat and Question, `Planned` for Build, `Sensitive` when the request is sensitive — plus roles and required outputs.
* **Team · Auto.** `AutoTeams.Resolve` combines up to six (`MaximumTeams`) specialist teams from the request text into one synthetic `JobTeam` named "Auto (Smart Multi-Team)". `AutoSelection.Describe` writes the "AUTO TEAM SELECTION (chosen from the request; plan only these teams)" line that the leader reads. 3D teams are chosen only when the request asks for 3D.
* **Capability Tree (Auto only).** `CapabilityTree.Roots` is a three-level tree: domain → capability → provider. Domains: `research` (child `research/video`), `code`, `media` (child `media/compose`). A child is visited only when its parent matched. Providers are a skill, an MCP server or a program, each tagged with a `TreePhase` (Research, Build, Verify, Deliver). Chat never equips anything; programs only for Build. The result order is stable so prompts stay stable. Patterns are adapted from Hermes Agent: skills at the edge, load by need, footprint ladder (skill, then connected tool, then program).
* **Equipping.** `SkillEquipper.Missing(...)` keeps only valid, reviewed (`Trust` not Community or Local), not-yet-installed catalog entries whose required tools are present. Core Hermes skills (`grounded-citations`, `spike`) install from embedded bytes (`ReviewedSkillPackages.HermesPayload`) after a SHA-256 check against the manifest pin; with no embedded copy the verified download is used.

### 2.2 The planned route (Build)

After the Build checks in `RunOwnedRequestAsync`:

1. Sensitive actions (`Intent.Sensitive`) need confirmation (`ConfirmSensitiveAsync`) or the request stops.
2. `ProjectScanner.List` and `TextBaseline.Capture` snapshot the project so changes can be proven later.
3. **Shortcuts:**
   * `DepartmentExecution.ProveIsolatedTextTask` proves a single small text fix → one task `direct-1` run by one executor with self-review, no leader.
   * No member can read files (text-only local models) → `DirectAnswerAsync`.
4. **Round loop** (`while round < MaxRounds`):
   1. `BuildLeaderPromptAsync` makes the planning prompt (project map, memory, skills, team brief, earlier results).
   2. The leader (or the team's pinned lead or reviewer) answers through `CallAgentAsync(... requirePlanning: true)`. Round 0 is "planning"; later rounds are "the progress review".
   3. `ParsePlan` turns the reply into a `LeaderPlan` with a `GoalStatus`: `Complete`, `Continue`, `Blocked` or `NeedsInput`. An invalid plan gets one repair call with the exact parser error; a second failure ends the request.
   4. `Complete` is accepted only when every task is `Done` (or an optional review was skipped) and any required fresh review (`FreshDepartmentReviewAsync`) passed; otherwise `REJECTED`.
   5. `Blocked` ends with the reason, unless the plan only lacks a browser (`BrowserTaskInstead` moves the work to an agent with a browser tool). `NeedsInput` asks the user (`AskInteractiveAsync`, at most three questions, not counted as a round).
   6. A review round that only repeats finished work stops ("proposed no new work").
   7. `AddPlannedTasks` adds `TaskItem`s (objective, agent, affected files, dependencies, `repair_for`). `RecordExecutionDecision` stores `CollaborationExecution.Decide(...)`: how many run in parallel (`MaxParallel`, default 3) and what serializes (conflicting writes share a `ProjectWriteLease`).
   8. `RunTaskGraphAsync` runs tasks as their dependencies finish. Each task is an executor `CallAgentAsync` with its own prompt, task-scoped tools (browser, computer, control bridge) and write scope.
   9. `Verify(task)` checks the result against the declared files and evidence; `UpdateChanges` diffs against the baseline; `DeliverMessagesAsync` hands results between agents.
   10. `FinishVerifiedOutputsAsync` can end the request early when requested outputs exist and pass `RequestedOutcomeValidator` and `MediaQa`.
   11. Stops: a blocked task with an error, a write that needs inspection, a provider quota stop on a single-member team.
5. `Complete(...)` writes the final outcome: status (`COMPLETE`, `BLOCKED`, `REJECTED`, `CONTINUE`, cancelled), headline, reason, verification text, `ProductionReady`.

### 2.3 Hand-offs between agents

Agents never talk to each other directly. The engine passes work: task results are stored on `TaskItem.Result`, messages in `Session.Messages` (`AddMessage`), and the next prompt includes dependency results and evidence (`ContextPack`, `MemoryRoleContext.Handoff`). `PromoteLeader` swaps the leader when another agent answers a call, and reassigns queued tasks (`WorkerReplacement`).

### 2.4 Failover: `CallAgentAsync` decision tree

`CallAgentAsync` in `RequestEngine.cs` is the one place where failure turns into recovery:

1. Request budget check. Pinned destinations (`IsPinnedDestination`) never fall back.
2. **Unavailable before start.** `ConfigurationFailure(member)` (bad model, no permission) or an unhealthy provider → pick `FallbackFor(...)` and ask `ApproveFallbackAsync` (privacy and grants may refuse a switch). No other agent → fail.
3. **Run once** (`RunOnceAsync`). Then, on a failure:
   * *Output contract:* clean exit with no text but all declared files changed → accept as success; Verify still checks.
   * *Bounded hand-off:* write task with a known file scope and `AutomaticRecovery` → another agent may inspect and overwrite those files.
   * *Checkpoint:* `Checkpoint(...)` records the failure. If a write may be half done and not handed off, `WriteInspectionRequired` → the request returns with an "interrupted write requires inspection" failure and nothing is replayed blindly.
   * *Provider connection lost:* explicit continuation only.
   * *HTTP 503 capacity* (read-only): wait 1 s, then 2 s with jitter, up to two retries.
   * *Antigravity stopped before tool work:* check its process and retry once on the same agent (never for writes).
4. **Success** → return (with a "Recovered using X" note after a fallback).
5. **Two-tier failover when not successful and fallback is allowed:**
   1. **Backup model.** If the same agent has a backup model (`RequestOptions.BackupModels[agentId]`, settings `BackupModel`) that differs from the current model, retry the same agent on it (once per agent per call).
   2. **Another agent.** `FallbackFor` orders healthy candidates: not recently failed → role preference → same file ability → highest `ConfidenceOf`. It requires write ability for write work, shell ability when commands are required, planning ability for plans.
      * A **failed Leader** is replaced by the **Backup Leader** (`IsBackupLeader`, settings `BackupAgent`) first, and never by the Backup Worker (`PromoteLeader` logs "Backup Leader … took over").
      * A **failed worker** is replaced by the **Backup Worker** (`IsBackupWorker`, settings `BackupWorker`/`BackupWorkerEnabled`) first. This sets `BackupWorkerActivated`.
6. Limit: `MaxAutoFallbacks` (clamped 0 to 10). Direct replies switch quietly (Activity only); task work also posts a system message explaining why.

Roles are resolved by `Core/Settings/OrchestrationRoles.cs` (`IsLeader`, `IsBackupWorker`, `EffectiveBackupWorker`, ...). A backup may not be the same agent as the leader.

### 2.5 Every end state

| State | Meaning | How it gets there |
|---|---|---|
| `COMPLETE` | Verified or answered | Leader returned `Complete` with all tasks `Done`; direct answer; isolated text fix; verified outputs |
| `BLOCKED` | Cannot continue safely | Missing tool, blocked task, planner blocked, clarification limit, write inspection, user declined a gate |
| `REJECTED` | Leader claimed done but evidence disagrees | Unfinished tasks or failed fresh review |
| `CONTINUE` / round limit | Review limit reached before verification | `MaxRounds` exhausted |
| Cancelled | You pressed Stop | `OperationCanceledException` |
| Interrupted | App or provider died mid-run | Saved with checkpoints; resume with `resumeInterrupted` (`CanResumeToolBlocked`, `CanResumePlan`) |
| Internal error | Engine bug | Caught and shown as "T-Rex hit an internal error"; the app stays up |

---

## 3. Context, memory, permissions and the side panel

### 3.1 Session context and compaction

* A conversation is a thread of `Session` objects (`Core/Sessions/SessionModel.cs`), one per turn, stored by `SessionStore` under `%LOCALAPPDATA%\Trex`. The live turn is `Workspace.Session`; earlier turns are `Workspace.Thread`. `Workspace.ConversationTurns()` returns them oldest first.
* `Workspace.ConversationContext(turns)` turns earlier turns into the `previous` text. The engine truncates it (1500 characters for Chat, 4000 otherwise) in `BuildDirectPrompt`.
* `Workspace.BuildContext()` (`Workspace.Context.cs`) returns the `ContextBreakdown` shown by the context inspector: messages, system prompt, tools, skills versus the largest member context window. Everything comes from this conversation only.
* **Compaction.** `Workspace.CompactContext()` replaces older turns by a short summary stored on the latest turn (`Session.CompactedSummary`, `CompactedAt`). Files and history are untouched. `AutoCompactIfNeeded()` runs it before a request when `NearLimit`; `/compact` runs it on demand.
* **Rewind.** `ConversationRewind` (`Core/Sessions/ConversationRewind.cs`) deletes later turns from the store, detaches the provider's own thread, and can restore project files from a Git snapshot ref (`refs/agex/snapshots/...`). The UI keeps one action: **Undo from here** (`HomePage.UndoFromAsync`), which removes the message and everything after it and puts the text back in the composer. **Edit** (`EditMessageAsync`) does the same and runs the edited text again.

### 3.2 Full Access and folder trust

* `Workspace.FullAccessActive` (`Workspace.Approvals.cs`) is true when the project's base grant exists and the folder is trusted (`Project.Trusted`) or the session has Full Access (`Session.FullAccess`, or `DraftFullAccess` before the first message).
* `CaptureNativeWorkspaceGrant` turns that state into a `Func<bool>` that is passed to the engine as `NativeWorkspaceAutonomy`. The engine reads it as `FullAccessGranted` at the moment of each call, so turning Full Access off stops it mid-request.
* `ExecutionAccess.For(direct, executorTask, planWritesFiles, commandsAllowed, fullAccessGrant, antigravity)` is the single rule for provider rights: writes = plan writes and not direct; commands = allowed and not direct; native autonomy = Full Access and Antigravity and not direct. Direct replies (Chat, Question, Plan) are always read-only.
* Under Full Access `Workspace` also skips questions it would otherwise ask: tool turn-on and install fixes, the Auto tool checklist, the skill equip checklist, skill consent prompts, the saved Blender script prompt.
* Never skipped by Full Access: the cloud-use disclosure once per project, the attachment-leaves-your-computer confirmation, sensitive-action confirmation (`Intent.Sensitive`), and a project that has writes turned off.

### 3.3 Memory and Graphify

* `MemoryStore` (`Core/Memory/MemoryStore.cs`) is a SQLite store of records, scoped to a project plus an optional global scope. A `MemoryGrant` says what the AI may read, write, and share with cloud providers.
* `RequestEngine.MemoryFor` (`RequestEngine.Memory.cs`) builds the memory payload for one provider call: retrieval by `MemoryContextEngine.Build` with role priorities, a bounded handoff (`MemoryRoleContext.Handoff`), and code-graph evidence (`CodeGraphContext`) — all limited by the remaining prompt budget and by what fits the member's context window. It also returns `MemoryTools` that become an MCP server for the provider. **Chat skips all of this** (section 5).
* `MemoryDistiller.Capture` (called from `Workspace` after a finished request) saves lessons from the run without secrets.
* **Graphify.** `Workspace.Graphify.cs` indexes the project in the background when the project has `GraphifyEnabled` and `GraphifyAutoIndex`, safe mode is off, file reading is allowed and Graphify is installed (`Core.Graphify.IndexAsync`). Providers that can read files receive the Graphify skill (`DispatchSkill` checks `member.CanReadFiles`). The Nexus view (`Workspace.Nexus.cs`, `NexusGraphView`) draws the knowledge atlas.

### 3.4 Side panel

* `Desktop/Pages/WorkspacePanel*.cs` is the right-hand panel: surfaces Terminal, Changes, Files, Activity and more (`WorkspaceSurface`), a split view, detach into its own window (`WorkspacePanel.Layout.cs`), browser and preview (`WorkspacePanel.Browser.cs`, `.Preview.cs`), generated artifacts and their run and conversion actions (`.ArtifactRun.cs`, `.ArtifactConversion.cs`, `.ArtifactTimeline.cs`), and diffs (`.Changes.cs`).
* `MainWindow.cs` hosts it: the shell grid `Auto,*,Auto,Auto,Auto` holds the nav slot, the conversation, a splitter and the panel. `SidebarWidth` is the nav width. The panel width is clamped between `PanelMinWidth` (280) and `PanelMaxWidth` (900) and saved in settings.
* The panel is a read model: it subscribes to `Workspace` events (`SessionChanged`, `AgentActivityReceived`, `RuntimeChanged`) and shows what the engine emitted as `RuntimeEvent`s (file changes, commands, browser and terminal activity, artifacts). It never starts provider work by itself; Run, Convert and Preview actions go through `Workspace` and the same permission rules.
* Pop out to its own window stays available from the panel's "more" menu ("Open in its own window"), and a separate icon button for it no longer sits next to the window controls.

---

## 4. Persistence and isolation rules the engine keeps

* `project_id` isolation: a session belongs to one project (or is projectless). `Workspace.StartAsync` refuses to continue a session that belongs to another project. `MemoryFor` throws if the memory grant does not match the active project.
* Settings, sessions, runtimes and skills live under `%LOCALAPPDATA%\Trex\`. Machine-specific paths and credentials never go into tracked configuration.
* The engine saves before every dispatch (`PersistBeforeDispatch`, `ReserveDispatch`), so a crash leaves a resumable record.
* Provider output and logs pass through `Redactor.Redact` before they are stored.

---

## 5. Why "hi" took so long, and the fast path

### 5.1 What happens for "hi" (traced in the code)

1. `RequestClassifier.Classify("hi", Auto)` → `Chat` ("Greeting or small talk."). This is correct and instant.
2. `Workspace.StartAsync` pre-work: storage check, classification, `BuildMembers`, `AutoTeams.Resolve` (cheap regex), capability plan (needs `None`, nothing blocks), then **`EquipFromTreeAsync`**.
3. `RequestEngine.RunAsync` → health check of the leader → `DirectRouteAsync` → `CallAgentAsync` → `RunAdapterOnceAsync`.
4. Before the provider starts, `RunAdapterOnceAsync` called **`MemoryFor`** even for Chat.

### 5.2 The costs that do not belong in a greeting

| Cost | Where | Effect |
|---|---|---|
| Installed skills and catalog read for every Auto request | `Workspace.EquipFromTreeAsync` called `Core.Skills.Installed()` and `Core.Skills.Catalog()` before knowing whether the tree named anything | Disk reads and catalog parse on every message; none are needed when the tree matches nothing |
| Memory retrieval, handoff text and code-graph evidence for a one-word greeting | `RequestEngine.MemoryFor` | SQLite and index work before every Chat call |
| A memory MCP server attached to the provider call | `MemoryFor` returns `MemoryTools`, which `RunAdapterOnceAsync` passes as `AgentInvocation.MemoryTools` | The provider must start and handshake a tool server before it can say "hello" |
| No native conversation reuse | The `nativeChat` condition in `RunAdapterOnceAsync` requires `memory.Tools is null` | With memory attached, the Antigravity chat shortcut never applied, so every greeting paid for a cold provider start |

Provider cold start itself (starting the Antigravity, OpenCode, Claude Code or Codex process, authenticating, loading the model) is the remaining and largest fixed cost. T-Rex cannot remove it, but it can stop adding work on top of it. A provider that has just been used keeps the health result cached (`AgentRegistry.EnsureHealthyAsync` returns at once when healthy), so a second greeting in the same session is much faster than the first.

### 5.3 What changed

1. `RequestEngine.MemoryFor` returns immediately for `RequestKind.Chat`: no retrieval, no handoff, no graph lookup, no memory tools. This also lets the Antigravity `nativeChat` shortcut apply where its other conditions hold.
2. `Workspace.EquipFromTreeAsync` first runs `CapabilityTree.Traverse` (pure regex) and returns at once when it names nothing. Installed skills and the catalog are read only when something might be missing.
3. `SkillRelevance` already gave Chat no skills and `RequestEngine.DirectRouteAsync` already used a two-line prompt, no project scan and no planning, so those stay as they were.

What did not change on purpose: Chat still has no write rights, still honours the cloud-use disclosure, and still follows the health check and failover rules in section 2.4.

### 5.4 How to measure it on your machine

The session log (`agent_readiness_timing`, `tool_readiness_timing`) and the runtime event `dispatch_context_timing` ("Dispatch context prepared") record how long each stage took. Send "hi" twice and compare: the first reply includes provider cold start; the second should return in a few seconds. If the second is still slow, open Activity for that turn and read the "Dispatch context prepared" and provider events to see which provider stage is slow.

This report is based on reading the code. It does not include a live timing run of "hi" against each provider.

---

## 6. Reading order for a new owner

1. `Desktop/Workspace.cs` → `StartAsync` (what happens before the engine).
2. `Core/Orchestration/RequestIntent.cs` (how requests are classified).
3. `Core/Orchestration/RequestEngine.cs` → `RunOwnedRequestAsync`, `DirectRouteAsync`, `CallAgentAsync`, `RunAdapterOnceAsync`.
4. `Core/Orchestration/CapabilityTree.cs`, `Core/Skills/SkillEquipper.cs`, `Core/Orchestration/SkillRelevance.cs`.
5. `Core/Teams/AutoTeams.cs`, `Core/Teams/ProfessionalDepartments.cs`.
6. `Core/Orchestration/ExecutionAccess.cs`, `Desktop/Workspace.Approvals.cs`.
7. `Core/Agents/*Adapter.cs`.
8. `Core/Sessions/*`, `Core/Memory/MemoryStore.cs`.
9. `Desktop/Pages/HomePage*.cs`, `WorkspacePanel*.cs`, `MainWindow.cs`.
