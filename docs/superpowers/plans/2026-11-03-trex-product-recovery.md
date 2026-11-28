# Trex Product Recovery Implementation Plan

> **For agentic workers:** Execute the bounded tasks below in the current shared workspace. Independent delegated tasks have explicit file ownership; integration and final review remain with the parent.

**Goal:** Integrate reliable downloads, capability-aware media teamwork, scene voice choices, supplied branding and honest release readiness into the existing Trex workspace.

**Architecture:** Reuse RequestEngine, Teams, project Memory, installer owners and the existing native media player. Add one profile-scoped download ledger and extend existing scene metadata without introducing a new framework or changing publication identity.

**Tech Stack:** Existing .NET 10, Avalonia 12, native WebView2, pinned local media tools and current test projects. No new dependency stack.

**Spec:** `docs/superpowers/specs/2026-11-03-trex-product-recovery-design.md`; evidence inventory: `reports/trex-product-recovery-audit.md`.

## Global Constraints

- Preserve the entire existing working tree, profiles, caches, previous review builds and installed applications.
- No commit, push, publication, GitHub release or installed-application overwrite.
- No automatic paid calls, large package downloads, deletion or unrelated process termination.
- Unknown sizes, provider capabilities, dialect support and licenses remain explicitly unknown.
- Reuse the canonical test output and one isolated recovery review build.

## Review Focus

- A persisted download destination edited outside approved roots must never be resumed.
- A vision-capable provider must not be advertised as an image generator without generation evidence.
- Switching Studio surfaces must neither cancel the request nor retain obsolete event subscriptions.
- Changing a voice must invalidate its cached narration identity while preserving unrelated shots.
- Existing private evaluation data and restricted model weights must not enter a public package.

## Task 1: Persistent download lifecycle and integration

**Files:** New `src/Agex.Core/Downloads/DownloadManager.cs`; existing `Connections/Installers.cs`, `Connections/MediaEngineInstaller.cs`, `Connections/ManagedPackages.cs`, `Skills/SkillManager.cs`, `Updates/UpdateService.cs`; new focused Core download tests.

**Interfaces:** `DownloadManager(string profileDataRoot, HttpClient http, IEnumerable<string>? approvedOwnedRoots = null)`; persisted snapshots, `Changed`, `GetAll`, `Start`, `Pause`, `ResumeAsync`, `RetryAsync`, `Cancel`, and registration of externally managed installer operations. Existing constructors retain compatible optional integration parameters.

- [x] Prove cancellation, verified resume, range refusal, hash failure, cache reuse, unknown size and destination containment through controlled HTTP fixtures.
- [x] Route direct installer/update transfers through the shared manager and represent subprocess package installs honestly.
- [x] Run focused Core download and existing installer tests.

## Task 2: Capability-aware production strategy and handoffs

**Files:** `Agents/AgentNativeCapabilities.cs`, new `Agents/MediaCapabilities.cs`, existing `Orchestration/RequestEngine*.cs`, relevant routing tests.

**Interfaces:** Evidence-backed media support and ranked eligible members; explicit strategy decisions feed existing request owners and status/artifact provenance.

- [x] Pin regression cases for image input versus generation, a capable provider on an educational request, explicit procedural rendering and unsupported capabilities.
- [x] Preserve authorized provider/tool routes before host-template fallback; remove blanket delegation restrictions when bounded collaboration is appropriate.
- [x] Verify dependent artifact handoffs using existing task execution and ingestion, with no paid live calls.

## Task 3: Scene voices and imported narration

**Files:** `Production/LocalNarration.cs`, new `Production/LocalVoiceCatalog.cs`, `ProductionModels.cs`, `ProductionPlanner.cs`, `ProductionRuntimeConfiguration.cs`, voice-related portions of `EducationalProduction.cs`; Core voice tests.

**Interfaces:** Public installed preset descriptions; additive `NarrationVoiceId` per shot; optional final voice parameter on `GenerateAsync`; the `imported` scene voice uses verified retained WAV data.

- [x] Verify missing or altered selected voices fail explicitly, voice switching changes cache identity, and one installed language works without requiring another.
- [x] Preserve imported scene recordings and truthful language, dialect, source and license metadata.
- [x] Add scene and creation voice selection using existing Studio controls.

## Task 4: Unified desktop operations and media preview

**Files:** `AgexCore.cs`, `Desktop/MainWindow.cs`, new `Pages/DownloadsPage.cs`, `Pages/ProductionWorkspaceView.cs`, `Pages/InlineVideoPlayer.cs`, `Pages/GeneratedArtifactView.cs`; focused Desktop tests.

- [x] Compose one shared download manager and expose active downloads through shell navigation, palette and setup actions.
- [x] Display metadata, real progress, supported controls and terminal errors; avoid claiming unsupported pause or resume for package subprocesses.
- [x] Reuse the integrity-checked local player for supported audio as well as MP4.
- [x] Bind Studio subscriptions to its visual lifetime and verify navigation retains drafts and active jobs.
- [x] Run relevant Desktop tests for English, Arabic, keyboard access and compact layouts.

## Task 5: Branding, release candidate and evidence

**Files:** Active `Assets/trex*`, `Ui/BrandMark.cs`, `scripts/New-TrexLogo.ps1`, portable documentation, read-only release-readiness script and reports.

- [x] Preserve the supplied original and hash; derive icon sizes by uniform resampling with no redesign or crop.
- [x] Validate package inputs without printing credentials or deleting user data; document unresolved licensing, provider and release-identity blockers.
- [x] Run full Core/Desktop regressions, independent engineering/security/UX reviews and `git diff --check` at the integration gate.
- [ ] Build one isolated recovery candidate, perform safe native demonstrations and deliver exact launcher plus completed/remaining acceptance evidence. Native capture is blocked; build and exact launcher are available.
