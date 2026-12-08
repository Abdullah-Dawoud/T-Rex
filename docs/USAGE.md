# Use T-Rex

## Start a task

1. Open a project from Home or the project selector.
2. Open AI Team if no AI is ready. Install or sign in only when you choose the corresponding action.
3. Describe the task on Home. Attach files with the plus button or drag them onto the composer.
4. Leave mode on Auto, or choose Ask, Plan or Build.
5. Review permission requests. T-Rex shows the result, changes and any failure after the task.

Tools and memory are available only according to the existing project and request permissions. Connecting a tool is separate from allowing its use. External agents retain their own execution and account restrictions.

## Open an existing project

Projects shows recent AI work and important project knowledge before settings. Choose **Ask Trex** or **Continue previous work**. The continuation request explicitly asks the AI to inspect current files and review recent work before making changes.

Expand **Project settings and permissions** for agent selection, model choices, instructions, ignored folders, trust and allowed capabilities. The underlying project profile format is unchanged.

## Connect AI

AI Team shows supported agents, installation status, account status and data destination. Installation and sign-in use the existing supported adapters and official distributions. Optional routing, custom AI services and detailed team settings remain under Advanced. Team workflows remain accessible from the AI Team header.

T-Rex does not install an AI or modify global agent settings merely because setup opened. You may skip onboarding and return later.

## Import AI history

Open Memory and choose **Import AI History**, or drop one export onto Memory.

Supported formats:

- ChatGPT: conversations.json from your data export.
- Codex: the verified rollout JSONL transcript subset. Compacted and rolled-back histories are rejected.
- OpenCode: the verified session JSON export. Reverted sessions are rejected.
- Trex/T-Rex: project session JSON exports.

Claude, Gemini and unknown formats show unsupported guidance. Renaming a file does not convert it. T-Rex does not search private history directories or browser sessions.

Preview shows the detected provider, conversation count, exact project matches and unassigned count. By default, only conversations with exact path evidence for the chosen destination are imported. If the whole export belongs to the destination, explicitly choose **All conversations to [project]**. Confirm before any import writes occur. The destination remains fixed even if the active workspace project changes while review is open.

Completed conversations remain after cancellation; retry uses existing source IDs. A changed export is not silently substituted after preview. Changed versions of an already accepted source require deliberate revision handling; the importer preserves the existing evidence and reports the conflict.

After import, review suggested decisions, tasks and lessons under **Needs attention**. Acceptance creates unverified project knowledge. Imported AI text does not become current truth automatically.

## Search and inspect memory

Memory opens with Project knowledge, Sources, Recent work and Needs attention. Type in the search box; T-Rex chooses the retrieval method and falls back to lexical search when a local model is unavailable.

Expand **Permissions** to control what AI can read, remember or share. Expand **Advanced** for Global memory, the Knowledge Graph, code intelligence, explicit retrieval modes, model/index maintenance, scoped export and database backups. Choose Overview in the Advanced section selector for maintenance controls.

Live work contains **Memory used**, showing prepared versus submitted context, recipient and evidence. Submission to an adapter is not proof that the downstream model consumed or obeyed it. Current source and tests always outrank memory. See [Memory details](MEMORY.md) and [manual MCP setup](MEMORY-MCP.md).

## Add tools

Tools opens with local-first catalog suggestions. Expand a tool's details to inspect source, version, license, runtime, permissions and dated popularity metadata. Choose **Review and connect**, review the concrete installation and access summary, then approve if appropriate.

The existing installer checks dependencies, installs a pinned package in the profile, stores secrets through the existing secure store, starts the server and tests it. It reuses managed installations rather than downloading them again. Missing runtimes are explained and require explicit approval before installation. npm lifecycle scripts are disabled; packages needing additional setup can fail safely rather than running unreviewed scripts.

Local operation has no T-Rex usage credits. Browser destinations, AI providers and external APIs may charge or rate-limit independently. Open-source adapter code does not remove external service quotas. Unknown limits are shown as unknown.

Connected tools shows existing installations and applicable actions. **Test connection · no AI call** performs only the server handshake for local entries. **Test with an agent** can consume that AI's quota. Public registry discovery, raw server commands, custom endpoints and protocol details remain under Advanced; registry or GitHub presence does not establish trust.

## Review activity and hand off

Activity lists saved requests, messages and results. Open a previous request to inspect it or continue. **Live work and handoff** opens messages, task progress and Memory used. Memory's Advanced Overview also offers **Copy task handoff**; copying does not submit it to another AI.

Usage details are collapsed and use only reported token/cost data. Missing usage is not estimated. Existing session undo, clone, retry and export capabilities remain available in request details.

## Run a request in the terminal

`trex run "<request>"` runs one request in the terminal. `--yes` answers routine approval prompts for that run and does not grant Full Access; Full Access needs its own `--full-access` flag, which prints the grant, asks once, records it in `access-grants.jsonl` and is never saved (`--accept-full-access`, or `TREX_FULL_ACCESS_ACCEPT=1`, accepts it where no terminal can ask).

Skills are installed and updated in the app, where a skill's permissions and trust are shown before it is enabled. `trex skills install` and `trex skills update` refuse and say so. `trex settings import <file>` prints every setting the file would change, permission and grant settings included, and applies nothing until you answer yes or pass `--confirm`; `--yes` does not answer it.

## Review build

Run `./scripts/launch-tirex-review.ps1 -Build` from the checkout in PowerShell. Add `-FirstRun` for onboarding or `-Semantic` to prepare the existing optional experimental model. The launcher uses a separate `TIREX_HOME` and does not replace the installed application. Exact local paths and the acceptance checklist are in the delivery report (local report `reports/tirex-product-delivery.md`, not in the repository).

This is a local review build, not a published T-Rex release. Provider support depends on provider installation, sign-in, account access and adapter behavior. Check release readiness (local report `reports/trex-product-recovery-release-readiness.md`, not in the repository) before treating checkout documentation or generated packages as public release guidance.
