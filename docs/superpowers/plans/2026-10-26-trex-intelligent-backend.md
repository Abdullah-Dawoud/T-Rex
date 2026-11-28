# Trex intelligent backend implementation plan

**Goal:** Extend the existing Trex platform with safe shared Skills, useful fresh memory, provider-aware recovery and bounded file previews, then deliver a new isolated review build.

**Architecture:** Keep SkillManager, MemoryStore, RequestEngine, SessionStore and provider adapters as owners. Add typed evidence and policy at those seams. Preserve the Daily Workspace UI, native terminal and startup behavior.

**Spec:** User attachment `e0b67de9-1886-4702-ba8c-846de1a6c64d/Pasted text.txt`. The user explicitly delegates design, internal self-review and execution, opting out of routine planning/approval loops.

**Constraints:** No commits, push, publish, release, installed-copy replacement, discarded dirty work, paid model usage, account/credential access, sensitive global changes or unapproved executable/runtime dependencies. Existing source and grants are authoritative. Synthetic evidence stays labeled. No provider compatibility or usage claims without observation.

## Decisions and alternatives

Extend existing owners rather than create separate registries, orchestration services, databases or schedulers. Use a Trex install-once registry view with provider-specific compatibility; do not write into provider home directories. Keep lexical/optional local semantic retrieval; benchmark before altering ranking. Use Ask before switching by default, with explicit exact-destination operation grants for bounded automatic continuation and Stay selected. Treat uncertain writes as inspection-required, never replay permissions. Preview files with existing parsers/runtimes and bounded safe subsets; disclose unsupported rendering.

## Review focus

- Malicious manifest/source paths must not gain permissions or escape installation directories.
- Stale and duplicate memory must not consume authorized context as current source truth.
- Unknown quota cannot mean exhausted; timeout cannot mean crashed; fallback cannot broaden account, cost, privacy or capabilities.
- Failed/uncertain writes must be checkpointed and inspected before new writers run.
- File archive expansion, external references, malformed media and unsupported multimodal destinations fail safely.

## Bundle A: Shared Skills

Files: existing `Skills/*`, `SkillsPage*`, `SkillPicker`, new focused tests and source documentation. Add failing source/format/compatibility/registry tests, implement validation and install-once views, exercise two real adapter command builders with local fixtures. Research official pinned sources; retain executable dependency approval boundaries. Expose catalog filters and exact readiness/supply distinctions. Gate: focused Skill and gateway tests pass.

## Bundle B: Memory

Files: existing `Memory/*`, `RequestEngine.Memory`, `MemoryRoleContext`, `NativeSessionRecorder`, benchmark tool/tests. Measure bilingual baseline, add failing stale-source/dedup/capture tests, implement fresh role-scoped bounded retrieval and structured handoff capture. Compare latency, recall, writes, growth, context and repeat-discovery correctness. Gate: isolation/freshness/adversarial/handoff tests and reproducible benchmark.

## Bundle C: Coordination and recovery

Files: `Agents/AgentRegistry`, new `AgentAvailability`, existing `RequestEngine*`, `EngineContracts`, `SessionModel`, `AgexSettings`, `AgexCore`, targeted Settings UI. Add tests for typed health, explicit quota, exact grants, bounded fallback, saved checkpoints, uncertain writes and scheduling. Implement modes and exact account/provider/model/destination grants; preserve pins, LocalOnly and original permission boundaries. Reuse graph scheduling, serialized overlapping writes and scoped handoffs. Gate: real fixture engine continuation and all existing orchestration tests.

## Bundle D: File workspace

Files: existing `Attachments/*`, provider attachment dispatch, workspace preview partials, new image viewer and focused tests. Add malformed/oversized/unsupported/security tests before implementation. Implement async bounded previews, zoom/fit/pan/metadata and honest multimodal dispatch. Gate: local image/PDF/Office-subset preview journeys and unsupported-provider rejection.

## Bundle E: Integration and review

Audit all twelve department behavioral routes and gates with representative task fixtures. Integrate shared APIs and targeted UI controls. Run independent review across Skill supply chain, freshness/isolation, recovery grants/writes, media/attachments and startup/terminal. Fix reproduced findings with regression proof. Build and seed a NEW isolated review profile with explicitly simulated recovery states and local file examples. Run full tests, build and diff checks, native acceptance where available, record timing and limitations. Deliver exact launch command, executable/profile, report and manual checklist. No production-ready claim.

Self-review: the five bundles cover all eighteen brief sections. Real authenticated provider certification, native CAD/Office editing, hard billing enforcement for providers without cost controls and new executable renderers require explicit capability/authorization; do not fabricate them. Work proceeds in the shared dirty workspace with disjoint file ownership and isolated output roots, preserving previous user work.

## Final execution record

All five implementation bundles are integrated in the isolated intelligence v2 review build. Final solution build: 0 warnings/errors. Final nonoverlapping tests: 594 Core + 2 loopback HTTP + 88 desktop/headless = 684 passed, 0 failed/skipped. Independent review corrections and the withdrawn ZIP expansion hypothesis are documented in `reports/trex-intelligent-backend-delivery.md`. Private memory provenance and exact destination consent are rechecked before dispatch. Earlier dirty work, installed applications and review profiles are preserved; no commit or external-provider run occurred.

V2 seeding and responsive native startup pass. Native accessibility reads the workspace, but preview clicking fails with unavailable input geometry and keyboard navigation is not confirmed. Physical image/clipboard/terminal interaction remains manual acceptance, not an inferred pass. Full Office/PDF rendering, universal live-provider compatibility, live-agent productivity and hard native-provider billing caps remain explicitly outside the verified claims. The implementation report supplies exact paths, launch command, measurements and manual acceptance.
