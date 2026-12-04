# T-Rex 2.6.13: OpenCode recovery, no keyword decisions, one download question

Branch: `opencode/recovery` (based on the 2.6.13 release commit e9d83f1).
Scope: the eight work items of the master instruction (A1 to A4, B1 to B4) and the UI changes.

## Facts checked on this computer

| Fact | Result |
|---|---|
| OpenCode version | 2.0.10 |
| Resume option of `opencode run` | `--session <id>` (also `--continue` and `--fork`). T-Rex uses `--session` with the id it recorded. |
| Offline output | `{"type":"error","sessionID":"","error":{"type":"unknown","message":"Transport"}}`, exit code 1. Captured with the network made unreachable through a dead proxy, not with Wi-Fi switched off. |
| Live run on a free model | Not possible: the provider returned `provider.quota` 429 ("Free usage limit reached"). |
| Does the OpenCode `plan` agent block writes? | Not proven. OpenCode is still not marked as able to enforce read-only access. |
| Does the control-bridge MCP entry keep OpenCode alive? | Not tested live. The grace stop ends the whole process tree, so a child that stays alive cannot hold the run open. |
| Backup model profile | Read from the project's agent settings first, then the global settings. The owner's own profile was not inspected. |

## A4. End-of-task stall

What existed: OpenCode can print its final `step_finish` (reason `stop`) and never exit. T-Rex waited for the process, the silence limit (10 minutes) ended it, the run was classed TimedOut and the finished answer was discarded.

Fixed:
- `OpenCodeAdapter.RunAsync`: after a final `step_finish` (reason stop, end_turn or length) or an error event, T-Rex waits a short grace period (`ExitGrace`) and then stops the process tree (`KillAfterProtocolTermination`, recorded as `protocol_shutdown_grace`). The run counts as a success when an answer exists.
- The silence limit is lowered to 5 minutes. Every output line counts as activity.
- An activity line "OpenCode ended: ..." records the end reason (`EndReasonFor`).
- `RequestEngine.AllPlannedWorkVerified`: when every planned task is done and passed T-Rex's checks, the extra progress review run is skipped.

Proof: `OpenCodeRecoveryTests.A_run_that_printed_its_final_step_and_hangs_is_ended_and_its_answer_kept` (the fake process sleeps after its final step; the run ends as Ok with `protocol_shutdown_grace` and the task is done).

## A2. A failure never locks the conversation

What existed: a possible write created a write-inspection checkpoint that stayed for the whole session, "continue" was routed to read-only mode, and the agent list was filtered to agents that can enforce read-only access (OpenCode cannot), so the message was saved with "select an agent with enforced read-only access".

Fixed:
- `RecoveryCheckpoint.BlocksWrites` and `RequestEngine.RequiresWriteInspection` are always false. Checkpoints stay as history only.
- `RequestEngine.CallAgentAsync`: the early return on a write-inspection checkpoint is removed, so the backup model and failover are reached.
- `Workspace.StartAsync`: the inspection-only path and the `CanEnforceReadOnly` agent filter are removed. A model or agent change applies to the next message.
- `Workspace.IsReplayRequest` recognises "continue", "go on", "keep going", "carry on", "proceed", "retry", "try again", "resume" and Arabic forms (for example "كمل", "تابع", "استمر", "أعد المحاولة"). It is used only to resume the saved tasks; it never selects a team, tool, skill or install.
- `RequestEngine.PrepareResume`: finished tasks stay finished; unfinished ones are queued again. The executor prompt gets a "RESUME NOTE (untrusted context)" that files may have changed and must be checked first (`FilesMayHaveChanged`).
- Home: the status text is "The earlier run stopped. Files may have changed. The agent will check them first." Continue, Retry, Try another agent, Start over and Show changed files are shown. "Select read-only agent" is removed.
- OpenCode is not marked as able to enforce read-only access.

Proof: `ConversationRecoveryTests` (resume words in English and Arabic, negatives, an old uncertain write never blocks), `TrexReliabilityVisualTests` (all recovery actions visible, no "read-only" message), `TrexChatRecoveryTests`, `TrexFailureActivityTests`.

## A1. Backup model takes over after any failure

What existed: the backup model was only reached for some failures; a possible write returned before it; timeouts and empty replies were outside the gate.

Fixed (`RequestEngine.CallAgentAsync`):
- After any failure of the main model (provider error, rate limit, quota, timeout, silence, empty reply, process exit, rejected model), the same agent continues on its backup model in the same folder. Only a stop by the user, a permission block or a pinned destination skip it.
- When files may have changed, the backup gets the recovery handoff and is told to check the current files first.
- A timeline line: "Switched to backup model: OpenCode's model X failed (reason). Y takes over ... Backup model from the project setting / global setting."
- The backup run is its own dispatch (`(backup model ...)` in the dispatch key), so it is not refused as a replay of the failed attempt. This was a real defect found by the new tests.
- If the backup model also fails, the existing failover to another agent applies. One existing safety rule is kept: work that may already have changed files or outside records (for example an external tool call) is not handed to a different agent automatically, because that agent would repeat it blindly. Nothing is locked: the timeline says "Type continue to resume, or choose Try another agent", and either one runs at once.
- `TrexCore.BackupModelSource` says whether the backup comes from the project or the global setting, and names the other one when they disagree. The model picker shows it next to the backup model.

Proof: `OpenCodeRecoveryTests.A_failed_main_model_hands_the_task_to_the_backup_model_with_no_lock` for four cases: edit then provider error, timeout (silence), empty reply with exit code 0, and model rejection. Each completes on `fixture/backup` with no blocking checkpoint. `BackupLeaderPolicyTests` updated.

## A3. Network loss and Retry

What existed: a transport interruption returned at once and waited for an explicit continuation; OpenCode runs never resumed their own session.

Fixed:
- `OpenCodeAdapter.IsConnectionLoss` recognises the captured "Transport" message and Bun's connection errors (ECONNREFUSED, ECONNRESET, ENOTFOUND, "Unable to connect", "fetch failed" and others). It maps to `connection_lost`. Unknown errors are not guessed to be network errors.
- The adapter records the OpenCode session id (`ProviderSessionId`) and passes `--session <id>` when `ResumeSessionId` is set (`BuildArguments`; only ids of the form `ses_...` are accepted).
- `RequestEngine.CallAgentAsync`: on a connection loss it shows "Offline, waiting for connection", waits (`WaitForConnectionAsync`: the operating system reports a network and a name lookup of Windows' own connectivity-check host works), then resumes the same OpenCode session. If no session id was given, it continues with a handoff of the saved state and says so. A bounded number of resumes per call; after that the saved work stays available for Resume.
- `AgentCapabilityGateway.Copy` now keeps the session id. The new test found that it was dropped.
- OpenCode's own "Session interrupted: shutdown" is not treated as a network loss (`ProviderConnectionStatus.IsNetworkLoss`), so it is never retried as if offline.
- Retry on an unfinished session resumes (finished tasks stay finished). "Start over" is the separate full restart.
- A network loss creates no lock (A2).

Proof: `OpenCodeRecoveryTests.A_lost_connection_waits_and_resumes_the_same_OpenCode_session` (the fake prints the captured Transport error once; the next run carries `--session ses_offline1` and the task finishes), `The_captured_offline_output_is_a_connection_loss`, `A_saved_session_id_is_passed_to_opencode_run_and_anything_else_is_ignored`.

Open: the process is not stopped while offline if OpenCode stays silent instead of printing an error; the silence limit then applies. The live Wi-Fi-off check was not run.

## B1. No decision from words in the user's message

Removed (word lists that decided a team, skill, tool, program, install, capability, mode or build):
- `AutoTeams`: all team cue lists (advertising, graphics, video, voice, research, software, documents, data, security, devops, CAD, architecture, 3D), the score, `Select`, `Resolve`, `Cues`, `AutoSelection`, `AutoResolution`.
- `CreativeProduction`: `ProductionRequest`, `NeedsProduction`, Arabic production words, `ThreeD`, `ThreeDRefused`, `ConditionalThreeD`, `Negation`, `ThreeDAction`, `Requests3D`, `Gaps`, `PlansThreeDWork`, `Unrequested3D` (the plan check that sent plans back). `IsProduction` now depends only on the team the user picked.
- `RequestIntent` (`RequestClassifier`): `ChangeVerb`, `ArtifactRequest`, `ExistingProjectRequest`, `FixRequest`, `ShellWords`, `BugReport`, `BrowserWords`, `WebThings`, `InteractWords`, `ComputerWords`, `AppWords`, `LocalWords`, `NetworkWords`, `SmallTalk`, `PlanRequest`, `Imperative`, `QuestionStart`. In Auto every non-empty request goes to the planner, which decides whether to answer directly or plan tasks.
- `ProductionTools`: `RequestsBlender`, `RequestsNewScene`; `RequiredFor` no longer reads the request.
- `Recommendations`: the Research, Code and SkillSearch word tips.
- `ProfessionalDepartments.ProveIsolatedTextTask`: the word body.
- `CapabilityRouting`: browser and computer tools are offered when the user's permission allows them, not when a word appears.

Kept, and why:
- Structure parsing: URLs, site names, absolute paths and attachments (data, not word meaning).
- `RequestIntent.SensitivePatterns`: safety only (payments, messages to other people, bulk deletion, account and secret changes, publishing). They can only make T-Rex ask or block.
- `DepartmentExecution` sensitive-risk review: safety review only.
- `ProductionTools.ExplicitlyRequests`: applied to the planner's own task objectives, not to the user's message.
- `Workspace.IsReplayRequest`: resume only (A2).
- Picker choices (Ask, Plan, Build, a hand-picked team) are structured user choices and are respected.

The planner is told to answer directly when it can, to choose skills, tools and programs per task with a reason, and that T-Rex asks once before downloads. Its prompt now also starts with the T-Rex identity line that direct replies had.

Consequences of removing the word rules, decided as follows:
- A greeting such as "hi" in Auto is no longer recognised as small talk by a word list. It goes to one planner call, which answers directly with no tasks. Ask mode still gives one direct reply.
- Both the planner prompt and the direct-answer prompt now start with the T-Rex identity line ("You are the assistant inside T-Rex..."), so an agent that answers directly still knows where it runs.
- Continuing a native provider conversation (Antigravity) is still limited to chat replies. Ask-mode answers start a fresh provider conversation; extending that was not done, because it changes which earlier context a question carries.
- The Ask-mode prompt is larger than the old small-talk prompt because it carries the identity and style notes; it stays well under the planner prompt.
- Commands and file changes are offered to every Auto request and chosen per task by the planner (`BuildRunsCommands`); none is required up front, so turning file changes off no longer blocks a request before planning.
- The built-in web research tools are offered to every work request while the network permission is on (`ResearchCapability.AddDefault`), instead of only when the request mentioned the web.
- Browser and computer tools are offered when their permissions are on. When the planner itself reports that it needed a browser, the work goes to an agent with a browser; that check reads the planner's reason, not the user's words.
- The word-based "isolated text task" shortcut is gone, so a one-line text fix is planned like any other request.

Proof: `OpenCodeRecoveryTests.A_word_in_the_request_changes_nothing_T_Rex_decides` (the words "3D", "video", "ad", "download", "install", "script", "browser" and an Arabic 3D phrase give the same kind, needs and preferences as the same request without them), `Structure_is_still_read_from_the_request`, and the updated tests in `CreativeProductionTests`, `AuditFixesTests`, `CapabilityTreeTests`, `ProductionToolTests`, `AgentContractTests`, `FileTimelineAndCoreProgramTests`.

## B2. Auto never picks a team

Fixed: `AutoTeams` keeps only the Auto marker, `IsActive` and the texts. Submitting under Auto composes no team and shows no "Auto team: Using" toast; the planner receives `PlannerNote` ("No team was chosen in advance. All available skills and tools are open..."). A hand-picked team still applies. Auto stays the default. Explanation: "Auto keeps all skills available and lets the AI choose per task." (Teams screen and Settings.)

Proof: `FullAccessAndAutoTests.Auto_is_the_default_and_never_picks_a_team`, `Submitting_under_Auto_shows_no_team_toast_and_composes_no_team`.

## B3. One question before the first download

Fixed:
- New `Installs/DownloadConsent.cs`: states Not decided, Allowed, Not allowed. The first download asks one chat question with two answers, Allow and Continue without: "Do you want me to download resources, programs or skills into the T-Rex environment or onto your laptop and use them, or continue without?" The question shows the name, source and size when known. The answer is stored. Only one question is shown at a time.
- Using something already installed never asks.
- Full Access no longer makes an automatic download happen by itself.
- Paths covered: production tools such as Blender (`RequestEngine.ProductionToolProblemAsync`), the automatic capability fix in `Workspace` (install tool and production tools), and every install through `InstallPipeline` that the user did not start by hand (agents, the control bridge, Auto, catalog and skill installs). The pinned-source, content-hash and audit checks still run first.
- While a request runs, the question is a chat question card (`RequestEngine.AskDownloadAsync`). Outside a run it is a two-button confirmation.
- When downloads are not allowed, the planner is told to plan with installed tools only.

Proof: `OpenCodeRecoveryTests.Not_decided_asks_once_and_stores_the_answer`, `Continue_without_is_stored_and_no_question_follows`, `Full_Access_does_not_make_an_agent_install_happen_without_the_download_permission`.

Open: model downloads by Ollama and runtime downloads that go through their own installers outside `InstallPipeline` were not all traced; they still use their existing approval prompts.

## B4. Settings switch

Fixed: Settings, Safety: "Auto team may download programs and skills on its own" with Not decided (ask once), Allowed and Not allowed, and its explanation. It is the same stored value as the chat answer, is read before every download and applies at once.

Proof: `OpenCodeRecoveryTests.The_settings_switch_applies_to_the_next_download_without_a_restart`.

## UI

- Live steps show each backup switch, offline wait and resume as its own line.
- The model picker shows the backup model and whether it comes from the project or the global setting.
- Continue, Retry, Try another agent, Start over and Show changed files after a failure.
- The download question is a chat message with two buttons.

Open: a separate step list beside the running state was not added; the existing timeline carries the steps.

## Security rules kept

Payments, credentials, publishing approvals, pinned and hashed installs, the command allowlist and deny-by-default tool approvals are unchanged. The download permission is an extra gate in front of installs; it never replaces the install dialog for external sources.

## Test results

Release build, full suites on this computer:

- `Trex.Tests`: 1533 passed, 0 failed, 2 skipped (1535 in total).
- `Trex.Desktop.Tests`: 435 passed, 0 failed.
- `git diff --check`: no whitespace errors.

Existing tests whose expectations depended on the removed word rules were rewritten to state the new behaviour (the planner decides); none were deleted to make the suite pass.

## Still open

- Live OpenCode timing on a working model (the free quota was exhausted on this computer).
- Wi-Fi-off capture and live resume (the sample came from an unreachable proxy).
- Whether the OpenCode `plan` agent blocks writes; OpenCode stays not read-only enforced.
- Whether the control-bridge MCP entry keeps OpenCode alive (the grace stop covers it either way).
- The owner's backup model profile was not inspected.
- Stopping a silent process at the moment the network drops (today the silence limit applies).
- Ollama model and runtime downloads outside `InstallPipeline`.
