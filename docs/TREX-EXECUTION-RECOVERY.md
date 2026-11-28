# T-Rex execution recovery

## Windows 10 live provider verification

Antigravity listed models using the signed-in Windows profile. T-Rex verified the exact `gemini-3.8-flash-low` route first in Ask mode, then dispatched a single authorized file edit using `accept-edits`. Build session `20261118-210223-4e9476` completed and recorded `trex-test.txt` as an artifact. A separate Ask session `20261118-210441-25a974` reported a completed native read and returned the exact 26-byte file contents. The file-only mode preserves native rules. Antigravity command auto remains unavailable on Windows 10. [Antigravity execution modes](https://antigravity.google/docs/cli/modes)

Codex authenticated. The exact `gpt-5.6-sol` route completed an Ask and a separate Build, which recorded its own exact 26-byte artifact. The Build trace revealed that the native shell was still available with T-Rex commands disabled. T-Rex now passes the Codex shell-tool setting for those requests. The live follow-up `20261118-211130-e946a7` returned `NO_FILE_TOOL` and recorded zero commands, so this model's file-read path requires its native shell. Codex Auto picked `gpt-6.2-sol`, which the signed-in account rejected with `model_not_found`.

OpenCode's private server started. The saved `opencode/deepseek-v4.1-flash-free` route returned `provider.no-route`. Its live private catalog supplied no alternatives, including with a disposable local-provider configuration. T-Rex preserves exact model selection and surfaces the route failure. The native Ollama adapter completed an Ask with `qwen2.5-coder:7b` on a temporary loopback server. Gemini CLI returned `IneligibleTierError` for the installed client's Gemini Code Assist individual tier.

The live CLI runs used a disposable profile with a pre-authorized workspace scope and produced no T-Rex approval prompts. The desktop records prompt origin, operation, scope, existing grant and reason. Its interactive prompts require separate verification.

## P0 review of the 326-second Antigravity and OpenCode runs

The Antigravity session contains two provider invocations. Planning took 262.7 seconds, host waiting totaled 22.7 seconds, and planning after clarification took 39.2 seconds. The second invocation initialized in `request-review` mode. Native step 2 reported a permission denial for the unsandboxed PowerShell command before it ran. No command exit code was reported. The CLI independently exited 0 with no useful result. A read-only PowerShell enumeration of the same directory succeeded outside the provider. That isolates the recorded denial to native provider policy. This host runs Windows 10, which lacks the documented Antigravity terminal sandbox for Windows. No T-Rex approval request was recorded for the command.

An independent Windows PowerShell test exposed another path issue. With brackets in a Unicode working directory, Windows PowerShell 5.1 started in a different shell location. The process working directory remained correct. An explicit literal enumeration succeeded in that process and in PowerShell 7.

Clarification previously invoked a fresh Antigravity conversation even after a harmless read. T-Rex now reuses an exact provider conversation ID when the same invocation scope produced the question without uncertain effects. If no ID is available, it resends the context and saved answer. Write-capable or uncertain attempts pause with a saved question instead of automatically launching a second operation. Planning receives an authorized local inventory and directs the provider to use file tools for necessary file contents.

OpenCode v2 exited 1 after 26.6 seconds of planning and reported `Session interrupted: shutdown`. The desktop lifecycle showed no app shutdown and the process log showed no host termination or timeout. The underlying trigger inside the provider service was not retained. Direct OpenCode 2.0.10 could not open its usual log in this diagnostic environment. With disposable environment directories, its default background service exited 1 while a private server started. The selected model still returned structured `provider.no-route`. T-Rex now uses a private service for OpenCode v2 and records provider errors separately from OS process exit, host stop, and incomplete streams. Structured file reads and completed shell calls have separate recovery evidence.

The captured sessions do not identify the two desktop prompts the user reported. Desktop preflight can independently ask for cloud disclosure, a tool grant, or a skill capability. New decision IDs and origin records distinguish those prompts from runtime approvals. A safe workspace grant reuses file authorization. Commands use their own grant. A per-request production-tool profile copy no longer loses the active project's Full Access grant.

The direct Antigravity probe and T-Rex CLI both reached the signed-out state. With the exact saved OpenCode model pinned, the direct standalone probe returned `provider.no-route` in 1.19 seconds. Repaired T-Rex returned the same provider code in 1.0 second without changing the fixture file. The disposable PowerShell, process, and provider fixtures cover the reproduced boundaries. The P0 release gate requires a genuine completed task through T-Rex before promoting a review build.

## Exit-zero execution incident

The saved November 18 request lasted 27m39s. The planner ran for 158s and produced four tasks. The first task started 22m47s after planning completed. Antigravity ran for another 108s, reported a pre-execution denial for the same PowerShell command it had announced, and exited with code 0 without a successful result. No command exit code was reported. T-Rex recorded `NoResult` and required write inspection even though the one declared file was unchanged.

The new adapter recognizes that protocol-level denial on either process exit status. T-Rex leaves uncertain-write protection in place if another operation could have side effects, ownership is unbounded, or file observations differ. The scheduler now records sensitive department approval start, resolution and elapsed time. Idle approval time appears as waiting. The saved trace had no event identifying what occupied the full scheduling gap.

Full Access remains scoped to the active project window. Eligible Antigravity write dispatches request a native terminal sandbox with `--mode auto` when commands are authorized, or `accept-edits` for file edits. T-Rex validates the installed CLI version before launching that mode. Extra skill roots, attachments or connected tool context cause a pre-dispatch configuration error. Activity reports the requested configuration and any execution mode returned by the provider. Native provider rules still apply. T-Rex writes no global provider configuration.

Antigravity continuation uses the exact conversation UUID reported by the provider for a successful, tool-free direct chat with one pinned model. T-Rex reuses it only on an explicit continuation in the same project and model scope. Other contexts carry saved conversation text. The installed CLI reported 1.5.11 and its model catalog required sign-in, so authenticated execution and native session reuse remain unverified on this machine.

## Earlier planning incident

The saved request from November 18 opened one Antigravity planning process. The provider initialized in request-review mode. It announced directory enumeration, then reported a permission refusal for the same step before execution. The process returned `-1` after 35.1 seconds. No tasks, artifacts, or workspace changes were recorded. T-Rex had already accepted the request-level approval, which did not authorize Antigravity's separate native command.

The launch log shows that T-Rex omitted `--sandbox` for this planning invocation. The engine inherited command and network availability from the build request. T-Rex counted the command announcement as side-effect evidence and never reconciled the same step's terminal refusal. It then required write inspection. The retained diagnostics sampled only the beginning of the provider log. They do not establish who ended the process.

## Recovery behavior

Antigravity planning now keeps its native terminal sandbox enabled. The adapter assigns a distinct permission failure to verified pre-execution denials. An exact denial can clear only the matching pending command. Completed or unclassified operations still require conservative recovery. T-Rex does not retry a native permission denial automatically against the same provider. A permitted alternate agent still requires the existing destination policy.

T-Rex recognizes the old reporting defect for a saved planning run only when the matching denial is the sole command operation and the run has no recorded changes or artifacts. Historical records stay intact. A user can then retry planning. Other interrupted writes still require inspection.

## Task admission and the recorded delay

The saved plan had four tasks. The first task had no dependencies. The trace shows no provider launch between the end of planning and the start of that task. Reapplying the original department rule to the recorded input identifies a required approval: it matched “production” in instructions to use Blender as the main production environment and author a production Python script. That explains why a sensitive approval was possible in routine creative work. The release did not timestamp that approval, so its exact duration and its share of the 22m47s gap cannot be recovered.

The department rule now recognizes operational production targets and actions. Creative usage of known local tools no longer triggers the gate on its own. Sensitive paths, explicit sensitive capabilities, operational production work and fresh-review requirements still apply.

The scheduler keeps one admission in progress and finalizes work that completes while admission is pending. It rechecks agent capacity and workspace ownership before launch. The runtime records wait start, resolution, reason, owner, task and elapsed time. Home shows current wait reasons. Historical Activity retains the transitions. Evidence also includes agent slot reservation, context preparation, native permission requests, process start and first public provider activity. Raw first-output timing remains in the process log.

On Windows, Antigravity command auto mode requires its terminal sandbox. T-Rex rejects versions below Windows 11 24H2 before planning a single-agent write request in that mode. Newer operating systems still require a compatible update and account. Activity reports requested provider settings separately from provider initialization. [Antigravity execution modes](https://antigravity.google/docs/cli/modes)

## Provider boundaries

Antigravity supports exact conversation IDs in headless mode. Claude Code and OpenCode expose their own explicit resume flags. T-Rex carries linked request history for Claude Code and OpenCode.

- [Antigravity headless execution](https://antigravity.google/docs/cli/headless)
- [Antigravity execution modes](https://antigravity.google/docs/cli/modes)
- [Claude Code sessions](https://code.claude.com/docs/en/sessions)
- [OpenCode CLI commands](https://opencode.ai/docs/cli/commands.md)

Native command permissions remain with the provider. T-Rex controls workspace routing, scoped approvals, and its MCP gateway. Provider-native capabilities without a verified permission or event interface remain limited.

- Codex requests a read-only or workspace-write sandbox. Network access uses the workspace-write configuration when authorized. [Codex network and approvals](https://github.com/openai/codex/blob/rust-v0.155.1/codex-rs/skills/src/assets/samples/imagegen/references/codex-network.md)
- Claude Code requests `acceptEdits` for writes. The adapter requests or disallows Bash through tool policy. [Claude Code headless permissions](https://code.claude.com/docs/en/headless)
- OpenCode requests its `plan` agent for reads or `--auto` for writes. Explicit native denials still apply. [OpenCode permissions](https://opencode.ai/docs/permissions/)
- Gemini CLI requests `auto_edit` for writes. Other tools use the native approval policy. [Gemini CLI configuration](https://github.com/google-gemini/gemini-cli/blob/main/docs/reference/configuration.md)

## Measured latency

The affected request spent approximately 7.0 seconds in desktop preparation, 1.6 milliseconds in its agent readiness check, 3.1 seconds in a Graphify process, and 17 milliseconds in dispatch context preparation. The Antigravity process occupied 35.1 seconds. Nearby discovery runs measured 2.89 seconds for Antigravity, 1.67 seconds for Codex, and 0.32 to 0.92 seconds for OpenCode.

Process logs now separate launch and first-output timings. Diagnostics record when T-Rex requests termination after the protocol shutdown grace period and retain a bounded sample of public errors from the end of the provider log.
