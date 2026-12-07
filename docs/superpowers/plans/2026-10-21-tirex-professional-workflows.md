# Tirex Professional Workflows Implementation Plan

**Goal:** Deliver the approved professional workflows as an isolated, seeded local review build.

**Architecture:** Extend existing team, skills, routing, and memory owners. Keep catalog definitions, user choices, observed readiness, and execution grants separate. Integrate the bounded workstreams below without resetting prior work.

**Tech stack:** Existing C#/.NET 10, Avalonia 12.1.3, SQLite, PowerShell, xUnit and headless UI harness. No duplicate runtimes.

**Spec:** `docs/superpowers/specs/2026-10-21-tirex-professional-workflows-design.md`.

## Execution authority and constraints

The user explicitly approved the full specification and autonomous implementation, including internal plan creation and immediate execution. Do not reopen design, request plan approval, or commit. Work in the current checkout because its uncommitted review implementation is the required starting state; a new worktree would omit it. Use separate file ownership for independent parallel work. No installed production copy or global AI configuration changes.

Preserve project grants, source-first authority, Phase 1/2 behavior, secrets, compatibility IDs, prior review profiles, existing tests, and existing user choices. No paid AI calls, external installations, publication, or releases. External helper setup must remain an explicitly reviewed product flow.

## Review focus

1. Project switches during setup/import/capture retain the captured destination and never cross grants.
2. Installed/attached does not imply enabled, permitted, compatible, connected, or tested.
3. Unknown provider versions, compacted sessions, and invalid/oversized data must not produce false complete history.
4. Cancellation and partial failure preserve completed work and permit idempotent retry.
5. A failed or missing quality gate, capture, or review cannot become a fabricated success claim.

## Task 1: Professional teams, readiness, customization and execution

**Owner/files:** `src/Agex.Core/Teams/*`, settings owners, `AgexCore.cs`, `RequestEngine.cs`, `EngineContracts.cs`, desktop `TeamsPage.cs`, `HomePage.cs`, `Workspace.cs`; focused professional-team tests. Do not edit `RequestEngine.Memory.cs`.

**Interfaces:** Preserve `JobTeamCatalog.All/Get/Brief`, `JobTeamService.Check/Progress`, and existing job IDs. Extend the team with structured roles/gates/memory profiles and project-aware resolution. Shared readiness projects actual existing skill/agent/tool facts into Ready/Partially ready/Needs setup. Existing routing remains the enforcement owner. Guided setup calls `SkillsPage.SetupForTeamAsync(JobTeam)` / `SetupSkillForTeamAsync(string skillId, string teamId)` supplied by Task 2.

- [ ] Write failing tests for 12 distinct definitions, direct/planned/sensitive roles, readiness, safe stack detection, customization roundtrip and compatibility.
- [ ] Implement structured catalog, bounded project evidence, custom overlays, honest readiness, model/role restrictions and adaptive execution.
- [ ] Integrate template choice/configure/check/setup and project recommendation without silent switching.
- [ ] Run focused tests and report exact evidence and remaining gaps.

## Task 2: Guided capabilities and Skills UX

**Owner/files:** `src/Agex.Core/Skills/*`, new skill setup services/workflow resources, desktop `SkillsPage.cs` and new guided setup UI; focused setup and UI tests. Do not edit settings owners, TeamsPage, Workspace or connection gateway.

**Interfaces:** Preserve existing SkillManager installation/state/enable/test/remove APIs. Add reviewed local workflow content through the same manager. Expose `public Task SetupForTeamAsync(JobTeam team)` and `public Task SetupSkillForTeamAsync(string skillId, string teamId)` on SkillsPage, retaining old install/connect entry points for compatibility. Attach uses existing `Settings.TeamSkills` only after approved successful enable/install. Reuse connection configuration flow.

- [ ] Write failing tests for bundled workflow installation, permission preservation, setup attachment, partial failure/retry, and coherent UI entry points.
- [ ] Implement guided review, install/reuse, configure, enable, attach, validation and repair actions; no default all-allow grants.
- [ ] Show available/installed/recommended/needs-setup, usability, agents, team relationships, provenance and update/test truthfulness.
- [ ] Run focused tests; coordinate team API integration with Task 1.

## Task 3: Provider sources, import and structured capture

**Owner/files:** `src/Agex.Core/Memory/*`, desktop `MemoryPage.cs`, `MemoryImportWizard.cs`, new source/capture UI, focused provider/snapshot/isolation tests. Do not edit CLI, Workspace, settings or RequestEngine files.

**Interfaces:** Reuse MemoryStore, MemoryGrant, MemoryIngestion and review candidates. New readers return normalized, version/coverage-labeled content; direct reads never generate/resume sessions. Capture binds the project before asynchronous work, and stores agent snapshots as unverified evidence. Provide native ledger candidate extraction reusable by Task 4 without requiring imports.

- [ ] Fetch/validate current primary documentation and installed-tool version/help interfaces without reading private history or credentials.
- [ ] Write failing provider, snapshot, source persistence, ZIP/import, isolation, changed-source and cancellation tests.
- [ ] Implement Codex supported history reads, OpenCode list/export, supported Gemini history, reviewed Claude SDK helper path and compatible documented Antigravity paths. Unsupported versions remain honest gaps.
- [ ] Add verified cloud export subsets, bounded ZIP/streaming import and source registration/manual sync with exact coverage.
- [ ] Implement three truthful capture modes and review/save, native candidate service, Sources UX and diagnostics.
- [ ] Run focused tests; document actual versus fake/live validation separately.

## Task 4: Native activity and handoff evidence

**Owner/files:** `src/Agex.Core/Orchestration/RequestEngine.Memory.cs`, focused native-memory tests. Integrate the Task 3 extraction service when available; coordinate interfaces without editing its files.

- [ ] Write failing tests for observed test/role evidence, idempotent completion, durable decision candidates, denied grants and isolation.
- [ ] Retain structured native session activity and selective candidate creation; preserve source authority and use existing authorized policy.
- [ ] Improve bounded handoff evidence and error/retry visibility without another paid AI call.
- [ ] Run focused memory and engine regression tests.

## Task 5: Brand assets and reproducible generation

**Owner/files:** `scripts/New-TirexLogo.ps1`, desktop assets, focused branding tests and notes.

- [ ] Add a failing test for required 512px and theme assets plus monochrome palette.
- [ ] Replace duplicated polygon sources with one geometry definition generating SVG and raster/ICO variants.
- [ ] Inspect actual 16/24/32/64 raster results and large/theme previews; validate reproducibility and resources.

## Task 6: Review fixtures, integration, evidence and delivery

**Owner/files:** new phase launcher, CLI demo path only as needed, synthetic fixtures, desktop journey tests, reports, this execution ledger.

- [ ] Integrate components and fix consequential in-scope failures.
- [ ] Run solution build with analyzers, all existing/new tests, headless three-theme compact/normal journeys and safe process/provider checks.
- [ ] Review permission/data boundaries and bounded performance; perform fresh-context review with no additional implementation scope.
- [ ] Seed `.tmp/tirex-professional-review/home` without changing prior profiles or production; label simulated tools honestly.
- [ ] Run `git diff --check`, prepare exact launch command/executable/home paths, test results, actual journey evidence, limitations and manual checklist.

## Commands and evidence

Use the existing SDK `$env:USERPROFILE\.dotnet\dotnet.exe`. Command-local `-p:UsedAvaloniaProducts=` avoids out-of-workspace build telemetry. Focused tests use `dotnet test tests/Agex.Tests/Agex.Tests.csproj --no-restore --filter <class>`; desktop changes use the existing desktop test project and the same command-local property. Final validation uses the solution and no unapproved dependency installation. No commit steps.

## Self-review and execution ledger

Plan self-review: six workstreams cover the approved contract. Team/Skills APIs and exclusive file ownership are explicit; provider research and exact-version evidence remain executable steps rather than invented guarantees. Existing profile and memory behavior are regression gates. User authorization supersedes skill plan-approval and commit defaults.

Ruling: Continue in the current dirty checkout, using existing code as truth, because the user explicitly requires continuation from this local review build. No worktree or reset.

Ruling: Use three independent implementers for Teams, Skills, and provider memory, while the primary agent handles native integration, branding, review and delivery. This avoids conflicting writes and makes the broad authorized phase tractable. No automatic subdelegation.

Progress and exact results will be recorded here as work completes.

### Review delivery — 2026-10-21

The six workstreams are integrated into the isolated local review build. The detailed implementation/evidence report is `reports/tirex-professional-workflows-delivery.md`; its Remaining limits section is authoritative for acceptance scenarios that are not fully verified or implemented. This is a review delivery, not a release or a blanket assertion that every live-provider scenario passes.

- Teams: twelve operational department contracts, proportional activation, pin enforcement, fresh sensitive review, customization/project precedence, shared readiness and bounded local stack recommendations are implemented. Final large-BIM presence detection and passive refresh scheduling fixes passed focused regression checks.
- Skills: guided source/permission/destination review, bundled workflows, reuse/enable/configure/validate/attach/test/repair, project-aware recommendations and optional defaults are integrated. Successful installation-to-attachment and cancellation journeys pass. A persisted multi-item setup-job journal/transactional rollback and aggregate probe scheduler remain limitations.
- Providers: documented read-only Codex/OpenCode/Claude SDK/Gemini paths and supported consumer exports are integrated. Codex 0.155.1 empty-profile app-server handshake was tested with the installed binary. Other populated protocol/schema paths use fixtures. Antigravity remains explicitly Limited because transcript-row compatibility was not established. No private histories or paid models were used.
- Memory: bounded streaming/ZIP review, source registration/manual sync, three snapshot modes, original-destination binding, unverified provenance, native command evidence/candidates, retry and imported/global provenance protection are integrated. Oversized-entry skip-and-continue remains a usability gap. Automatic source synchronization was not added.
- Brand: one geometry source generates theme SVGs, eight raster sizes and seven-size ICO. Regeneration is byte-identical; actual small and large rasters were inspected.
- Integration: solution build passes with warnings treated as errors (zero warnings/errors). Full suite passes 456 core + 21 desktop tests. The last stack-discovery refinement then passed a fresh build and 17 focused tests. Screenshots cover three themes and 720/1280 widths. `git diff --check` passes with an existing CRLF normalization warning only.

Performance: synthetic 5,000-conversation/6.29 MB preview 475 ms after removing per-row project-database reads; two selected imports 529 ms; all twelve metadata checks 461 ms first use and 293–338 ms warm; whole probe peak working set 74.2 MB. Core construction is not visible desktop startup; no cold/warm visible-startup baseline or in-flight cancellation latency claim is made.

The seeded profile is `.tmp/tirex-professional-review/home`; production and previous review profiles remain untouched. The launcher successfully started the isolated desktop executable (PID 68368 observed). No commit, push, publish, release, credential change, runtime installation or global configuration change was performed. Full manual keyboard/text-scale/live-provider review remains in the delivery checklist.

### Contract completion pass — 2026-10-23

The user reaffirmed the specification as the implementation contract and authorized closing remaining implementation gaps without another approval. The October 21 entry above is historical; the following results supersede its open implementation items and counts.

Ruling: Reuse the approved plan and current dirty checkout rather than restarting architecture or creating commits — existing user work and review profiles must be preserved; the cost is that aggregate Git history cannot isolate this phase, so source paths and explicit evidence are used instead.

Ruling: Persist setup progress under the existing Skills owner and use its installer/settings APIs for actions and reviewed undo — no duplicate installation backend. Undo is recoverable per item, not atomic across files/secrets/settings; the cost is visible partial cleanup requiring repair after locked files, rather than claiming a transaction that does not exist.

Ruling: Keep the original ownership fingerprint immutable — subsequent validation or permission actions cannot adopt external edits. The cost is conservative retention of an installation whose current registry/content differs, even when a user might consider removal convenient.

Ruling: Treat explicit reviewed MCP initialization/listing as one-operation consent for Ask each time, while honoring existing denials and effective global permissions — no saved grants change and no tool/AI call is scheduled. Handshake evidence stays separate from AI/tool evidence; newer matching failure blocks readiness.

Ruling: Preserve Limited/Unsupported classifications where no installed provider version or populated real history was validated — no guessed cloud/local compatibility, silent runtime installation, paid generation, or private-history reads. The cost is intentionally incomplete live-provider certification, exposed in the report and UI.

Implemented this pass:

- Atomic per-item setup journal, interrupted-state recovery, resume, pause that stops later actions, reviewed undo with affected-consumer display and opt-in new-unused removal.
- Four-worker, ten-second-per-probe, thirty-second-total team connection checks with cancellation, separate persisted handshake evidence, and failure precedence in both Teams and Connections.
- Oversized-entry exclusion with valid selections retained; full bounded grammar and strict stateful UTF-8 validation still apply to discarded bytes. Malformed sources remain fail-closed.
- Explicit Limited labels for unverified OpenCode/Claude SDK/Gemini text paths; exact provider/format/protocol and SHA-256 fixture pins in the delivery report/artifact.
- Real headless guided install/attach/undo and local subprocess MCP handshake journeys, plus current CLI resolution in process tests.

Final review: one fresh-context reviewer assessed the integrated phase. Four important findings entered one fix pass:

- Final: fixed ownership restamping that could delete edited files — `Undo_preserves_new_install_when_content_was_changed_after_setup` failed before the fix and passed afterward, including an intervening no-op validation.
- Final: fixed oversized-payload validation bypass — three malformed grammar regressions failed before the fix; strict UTF-8 and valid split multibyte cases pass. The full suite exposed decoder state misuse; stateful decoding corrected it before final validation.
- Final: fixed stale Ready after a newer failed handshake — `Team_connection_requires_attachment_permission_and_current_probe_before_ready` failed before the fix and now passes for both department readiness and Connections while retaining prior agent evidence.
- Final: fixed false success after managed-package deletion failure — a Windows locked-file regression failed before the fix and now passes, including retry that continues to report incomplete cleanup.

Final: minor (deferred): individual Skills handshake text does not explicitly explain configuration mismatch/staleness; effective readiness remains checked against current configuration.

Final: minor (deferred): the existing single-install dialog absorbs some install errors, so the journal can retain Pending with a blocker rather than Failed; it does not claim installation success.

Final: Ruling: the reviewer declined live-provider, accessibility, termination-latency and OS-lock certification — retain Limited/manual coverage and no universal latency claim; the cost is those unverified scenarios remaining explicit review tasks. The locked-file path was subsequently verified with an actual Windows FileShare.None fixture.

Final validation: solution build with warnings as errors passed (0 warnings/errors); full project suites passed **473 core + 22 desktop = 495 tests**, zero failures/skips. Current core DLL hashes match all executable/test outputs. `git diff --check` and 108 untracked text-file whitespace checks passed. Final TRX paths and provider pins are in the delivery report.

Performance: 5,000 conversations/6,287,781 bytes previewed in 463 ms; two selected imports including revalidation took 544 ms; retained metadata 1.19 MB; probe process peak working set 79.0 MB. In-flight cancellation acknowledgment was 0.14 ms in the synthetic run. First/warm process input-idle plus window creation took 7.26/2.63 seconds under concurrent test load, without OS cache flush or an old-release comparison.

Review delivery: launcher started PID **3064** from `.tmp/tirex-professional-build/Agex.Desktop/Debug/net10.0/AgexDesktop.exe`, input idle confirmed, using `.tmp/tirex-professional-review/home`. The existing profile was reused without reseeding its choices. No commit, push, publish, release, installed-copy replacement, global provider/configuration change, runtime installation or paid service use occurred.
