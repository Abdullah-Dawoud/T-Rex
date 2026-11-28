# Trex unified capability implementation plan

**Goal:** Deliver one understandable Tools journey backed by existing owners, audit internal surfaces, and prove integrated workflows entirely headlessly.

**Architecture:** Keep Skills installations, connection checks, credential storage, capability gateway, team selection and request engine unchanged as owners. Add a read-only capability projection and a progressive-disclosure hub in the existing Tools destination. Existing technical pages remain available under Advanced. Reuse their reviewed setup, permissions, update, remove and test actions rather than create another installer.

**Spec:** User attachment `c983bbc0-1ebf-4ff3-93d1-78f0d645a7ac/Pasted text.txt`. The user explicitly delegates design and implementation and opts out of routine approval loops. This plan is an execution record, not an approval request.

**Constraints:** Strict headless development. No desktop control/capture, visible launch, focus change, OAuth/login, account access, paid provider call, new dependency, global configuration change, commit/push/publish or installed-profile replacement. Preserve all earlier dirty work. Offscreen Avalonia tests use the installed headless platform only. Prepare a new profile and manual launcher; never run the visible launch path.

## Design choice

A second capability manager would duplicate state and weaken security. A cosmetic set of links would preserve the fragmented journey. The selected approach is a unified, read-only projection over current SkillManager/ConnectionService/checks plus contextual actions reusing existing setup dialogs. Capability cards distinguish instructions, executable tools and account-backed connectors. Installed, configured, handshake-connected, AI-tested and supplied-versus-used remain separate evidence.

## Initial usability evidence

- Tools currently separates catalog, connected tools and a navigation link to Skills. Type/readiness/recommendation filters cannot span these owners.
- Skills introduction labels instructions and MCP tools together as Skills.
- Tool catalog uses broad Ready labels before tool-handshake/AI evidence and presents multiple technical actions.
- Connection readiness can ignore instruction-provider compatibility and denied operations.
- Embedded-browser failure can launch the external browser automatically; project terminal entry can launch an external terminal.

## Bundle A — Internal surfaces

- [x] Independently inspect every browser/terminal external launch path and lifecycle owner.
- [x] Add failing headless routing tests; require explicit user external action after unsupported embedded navigation.
- [x] Route project terminal entry to existing internal ConPTY; preserve native agent shell execution and explicit advanced external action.
- [x] Run surface regressions and document manual physical interaction limits.

## Bundle B — Unified Tools

- [x] Add failing projection tests for discover/install/connected/attention/recommendation filters, truthful account/permission stages, incompatible adapters and one next action.
- [x] Implement `CapabilityHub` as a read-only model using existing manifests, installed registry, connection state and checks. No probes/installations while browsing/searching.
- [x] Extend ConnectionsPage with Discover, Installed, Connected, Recommended and Needs attention plus type/search filters. Cards expose one next step and details.
- [x] Reuse Skills setup/details, ConnectWizard, secure credential flow and existing removal/update/rollback under contextual details; return to Tools/task without forced navigation.
- [x] Add offscreen tests for filtering, setup cancellation, local install/attach, readiness and repair; inspect rendered output.

## Bundle C — Reliability

- [x] Correct reproduced permission/provider readiness mismatches at ConnectionService, not only the new view.
- [x] Verify check fingerprints invalidate on actual configuration/credential changes without storing secrets.
- [x] Audit all built-in manifest/connection/team references and disclose unsupported authentication/runtimes.
- [x] Keep task resolver selection proportional; inspect existing team/private grants, capability failure evidence and bounded handoffs before adding behavior.

## Bundle D — Integration and delivery

- [x] Run actual local Skill installation and two adapter supplies, MCP initialize/list/tools, unavailable auth/manual repair, scoped memory, rate-limit recovery and PNG/PDF/Office previews as coherent headless journeys.
- [x] Record bounded discovery/navigation/projection/setup/handshake/preflight/handoff/recovery/preview timings; label deterministic versus live evidence.
- [x] Independent final review of changed boundaries; fix source-proven defects with regressions.
- [x] Build with existing restored packages into a new isolated headless-phase output. Seed only synthetic fixtures with new isolated profile guard.
- [x] Run full Core/desktop/loopback tests and diff checks. No visible launch. Deliver exact manual command/paths, limitations and acceptance checklist.

## Review focus

Consent, secrets and test provenance must not become stale Ready badges. Unknown login is not authenticated. Instructions do not grant API access. Format compatibility does not prove tool availability. A handshake is not an AI test. Revoked permissions block supply even after success. Search/navigation must not spawn services, scan remote catalogs or read credential values. Browser fallback must be explicit. Headless tests must not initialize a real desktop backend.

## Final execution record

All four bundles are integrated. Final solution build: zero warnings/errors. Nonoverlapping final tests: 605 Core + 2 loopback HTTP + 97 headless desktop = 704 passed, zero failed/skipped. Separate surface/capability reviews and root fixes are recorded in reports/trex-unified-capabilities-delivery.md. Real local protocol/files/storage and deterministic adapter fixtures are distinguished from unverified live services.

The new guarded profile was prepared without -Launch. No interactive desktop control, capture, visible app/browser, OAuth or notification occurred. Physical UI/system browser/account acceptance remains manual. Only disposable intermediate outputs created this phase were removed after disk exhaustion; earlier profiles/builds/source/evidence were preserved. No commit, dependency installation or global configuration change occurred.
