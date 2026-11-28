# Trex runtime and review implementation plan

**Goal:** Continue the dirty professional review build into a locally reviewable Trex control center, without commits, releases, installed-profile changes, or paid AI calls.

**Architecture:** Extend Session and RequestEngine with one bounded, provenance-bearing operational event stream. Keep native adapters and existing permission enforcement. Home and utility views consume the same session events. Durable memory remains selective and source-subordinate.

**Stack:** Existing .NET 10, Avalonia 12, SQLite, PowerShell and xUnit. No added runtime stacks.

The supplied 61-section brief is the specification. The user delegates product decisions and explicitly opts out of ordinary design questions. Existing uncommitted work is the starting point and is never reset.

## Tasks

- [x] Pin runtime event isolation, redaction, ordering/bounds, nullable usage, removed-tool behavior and capability evidence with focused tests.
- [x] Add session runtime events, provider metadata and capability evidence. Connect engine phases, native provider activity, files, memory, usage and completion. Preserve raw usage allowlisted metadata, never private reasoning.
- [x] Improve role-specific memory and compact working handoff. Preserve project/cloud grants, source authority and selective durable capture.
- [x] Replace hidden Home activity with expandable operational timeline. Reuse event selection across graph and utility views; expose Agents, Memory, Usage, Tools and Problems without duplicating execution controls.
- [x] Replace isolated terminal commands with persistent streaming shell sessions and explicit platform limitations. Keep user commands separate from agent execution and auditing.
- [x] Apply targeted Trex branding, new reproducible head identity, and explicit retired Serena blocking without erasing legacy data.
- [x] Audit shared layout primitives and compact long-content layouts. Exercise Arabic/mixed text, themes and scaled fonts through headless measurements and inspect rendered output where available.
- [x] Create a new guarded synthetic review profile and launcher. Seed all observable event kinds with Synthetic provenance, including partial/missing usage and parent/child relationships.
- [x] Run focused then complete suites, throughput/startup checks, independent security/correctness review, regressions, diff check, isolated build and launch. Write exact evidence, coverage and limitations in delivery report.

## Review focus

Project/task switch callbacks must not populate the next session. Reported tests must never become observed command evidence. Missing usage must not appear as zero. Legacy removed skills cannot execute through explicit pins. User shell sessions retain their original project scope and never grant agent permissions.

## Decisions

Keep Agex assemblies, settings keys, migration IDs and legacy workflow IDs for compatibility. TREX_HOME takes precedence while TIREX_HOME/AGEX_HOME remain aliases. Use redirected persistent PowerShell sessions if robust ConPTY integration requires platform/dependency risk; disclose lack of terminal emulation. Never infer provider sub-agents from prose. Graph nodes require actual events, with demo fixtures clearly identified.

## Delivery evidence

Implementation and validation evidence, coverage limits, native gateway and terminal constraints, and manual acceptance are recorded in reports/trex-control-center-delivery.md. No commit or release was created. The existing dirty checkout was retained because the request explicitly continues its uncommitted review build.
