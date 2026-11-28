# T-Rex runtime architecture and security decisions

The October 24 review extends the existing RequestEngine, SessionStore, MemoryStore, adapter registry, gateway, workspace controller and Avalonia controls. It does not introduce another orchestrator, credential store, memory database, provider account or always-on service.

## Evidence and presentation

`RuntimeEvent` is a public operational envelope with session, sequence, run, task, provider, model, native identity, parent relationship, time, state, duration, optional usage and bounded details. Sources distinguish T-Rex observation, provider reports, agent reports, file comparison and synthetic fixtures. A provider claim is not converted into an independently executed test. Private reasoning and child transcripts are not parsed into activity.

`RuntimeEvents.Append` rejects foreign session IDs, assigns sequence under the session lock, redacts before truncating and retains the most recent 2,000 events. The dropped count remains visible. Details are limited to 8,000 characters. This is bounded retention, not a complete raw event archive. Session messages, observed/provider command evidence, run summaries and selective memory capture remain separate.

Home, the utility panel and historical Room graph project the same persisted events. The activity list uses Avalonia virtualization with a constrained viewport. Refreshes are coalesced. Graphs show the latest 80 non-output events; only supplied run relationships produce edges. A custom panel measures attached styled nodes before arranging them, including scaled text. Filtering remains active on selection; selection highlights existing graph controls without resetting its pan/zoom.

The workspace checks the active Session object before applying queued engine callbacks. Runtime selection is shared between activity and graph. Switching or clearing sessions clears live collections. Existing project-switch restrictions remain in force during running work.

## Memory and capability boundaries

Memory delivery remains project-scoped and cloud sharing remains explicit. Every engine adapter invocation uses the same permission-filtered memory path. Context ranking considers the department and the invocation/task responsibility. A compact session handoff supplies status, task results, changed paths, command completion evidence and remaining verification without dumping transcripts. Source/tests retain authority over instructions, verified evidence, durable memory and imported history, in that order.

Operational activity, session records, working handoffs and selective durable candidates remain different layers. A successful model response is not automatic verified knowledge. Existing write grants and candidate verification rules still apply. No provider configuration is rewritten to install memory.

Capabilities describe the implemented adapter path and its evidence. Native editing, commands, planning, images, model controls and tools remain available subject to their existing permissions. Unknown sub-agent, context, resume and quota support remains unknown. Codex collaboration items and supported Claude task lifecycle events are parsed only when explicitly present. Spawn-call completion does not imply the child completed. Background Bash is not labeled a sub-agent.

Unconstrained native MCP servers survive the memory bridge and are not opened twice by the gateway. Calls with forced gateway routing, allowlists, fixed arguments or sensitive-action approval callbacks retain the enforced gateway. The current engine supplies that callback for connected tools. Full native constrained MCP forwarding would require an approval-preserving proxy; this review does not weaken enforcement to claim unrestricted native passthrough.

## Usage

Usage fields remain nullable. Known, partial and unreported usage are distinct. Zero is retained only when reported, including zero reported cost; local Ollama inference no longer invents a zero cost. Costs are not estimated. Numeric provider usage metadata is retained for diagnostics, with the latest value retained on duplicate keys during aggregation. This is not storage of arbitrary provider payloads.

The UI shows invocation/provider/model figures and project, team, daily and seven-day history from the existing session index. New index summaries retain their team. Older entries without a team cannot be guessed into a team. History without usage is counted explicitly. Event-based totals become partial when earlier events have been dropped.

## Approvals and terminal ownership

Inline approvals retain the existing engine host contract. Each approval captures the project and session, resolves once, and grants only that request. Accepting it does not change project or session trust. Cancellation denies it. Provider fallback requests permission and discloses the configured endpoint, with URL credentials and query removed. Pinned department destinations do not silently switch.

The user terminal is a deliberate separate process-lifetime owner from ProcessRunner's agent/helper runs. It starts a persistent shell with redirected UTF-8 pipes, maintains shell state, streams stdout/stderr, accepts raw input when selected, and kills its process tree on interruption. It is not a PTY or terminal emulator. Restart resets state; console-only/fullscreen programs are unsupported. Already-detached processes can exceed shell cleanup guarantees.

User-terminal audit events record origin and lifecycle, not command contents, raw input or output. Command history is optional and stays in the tab's memory. Agent command tabs remain read-only. The terminal is never used by agent adapters to bypass approvals. Shells retain their original project directory after the workspace changes projects.

## Compatibility and retirement

Visible branding is T-Rex. T-Rex namespaces, assemblies, the `trex` command, repository identity, schema and migration identifiers, existing workflow IDs, `SnapshotContextMode.TirexSession`, old assets and saved profile aliases remain compatible. `TREX_HOME` precedes `TIREX_HOME`, then `TREX_HOME`. Defaults retain the existing T-Rex data directory.

Serena is excluded from the active catalog and packs. Manifest validation rejects the retired identifiers. Startup validation marks legacy installations unavailable without deleting their files or saved settings. Explicit pins, approved-skill injection and MCP spec construction cannot reactivate it. Existing removal controls remain available. Historical documentation and imported evidence are retained as historical records.

## Validation limits

The review uses real local processes, synthetic provider protocol fixtures, local MCP handshakes, SQLite stores and headless Avalonia rendering. No paid model call or real cloud-provider conversation was run. Font scaling tests do not certify Windows DPI, Narrator, keyboard-only acceptance, terminal emulation or every provider version. The delivery report records those remaining manual checks.
