# T-Rex premium Home and Relay identity review

This review covers the focused Home live-work redesign and complete identity replacement on 27 October 2026. It is an isolated local review build, not a release. Existing unrelated working-tree changes have been preserved.

## Open the build

From PowerShell:

```powershell
Set-Location 'C:\Users\isc\OneDrive\Documents\ChatGPT\setup'
./scripts/launch-trex-premium-review.ps1 -Launch
```

Executable: `C:\Users\isc\OneDrive\Documents\ChatGPT\setup\.tmp\trex-experience-review-v1-build\Trex.Desktop\Debug\net10.0\T-Rex.exe`.

New isolated profile: `C:\Users\isc\OneDrive\Documents\ChatGPT\setup\.tmp\trex-control-review-20261027-premium-v1\home`.

New empty project: `.tmp/trex-control-review-20261027-premium-v1/projects/Premium Review`. The executable embeds the review profile as its default, so opening this executable directly also selects the isolated profile unless explicit profile environment variables override it. The launcher sets process-local profile variables and restores its environment afterward. `-Build` rebuilds the review output; `-SoftwareRendering` requests software rendering. Close this review instance before rebuilding its output. Other running review instances and installed copies are untouched.

The existing, unused experience review output directory was reused to avoid another complete dependency copy on the nearly full drive. Its compiled profile now points to the new premium profile. No credentials were copied and no task runs automatically. Normal local CLI discovery and sign-in status checks occur at startup; the deterministic tests replace the adapter registry with an in-process fixture and make no model calls.

## Root causes and resulting experience

The previous running Home view presented Current task, Agents, Progress, current action and state as competing headings. It repeated agent identity, displayed an unknown-model line, and placed another disclosure/filter surface inside the conversation. This made a short task read like a monitoring console. Nested reading regions competed with conversation scrolling.

Home now has one compact work surface: current action, quiet state, one responsible agent/model when observed, and at most two useful milestones. Conversation and answer remain primary. A small Details button reveals recent operations, with one expansion level for files, command, source and reported outcome. Full output and exact event metadata remain in Activity/Diagnostic. Home links to Usage instead of repeating its contribution ledger.

In the matched 1440px deterministic running-task screenshots, the work block measures approximately 143px rather than 305px: about 53% less vertical space. This is a visual estimate from the same task stage, not a general performance or task-time claim. Both comparison captures already contain Relay, so this comparison demonstrates Home density, not the old-versus-new logo.

| Evidence | File under `.tmp/trex-premium-visuals/` |
| --- | --- |
| Before, running | `before-home-running.png` |
| After, idle | `after-home-idle.png` |
| After, real request-engine fixture running | `after-home-running.png` |
| Waiting on a real pending approval | `after-home-waiting.png` |
| Expanded details during the long stream | `after-home-details-expanded.png` |
| Tool reports failure while the task continues | `after-home-tool-failed.png` |
| Synthetic fallback event | `after-home-fallback.png` |
| Completed request-engine fixture | `after-home-completed.png` |
| Terminal failed task | `after-matrix-Light-1.25-1280-Failed.png` |

All images are actual Avalonia/Skia headless renders, not product mockups. Synthetic evidence is explicitly labeled in the UI. The waiting screenshot uses `Workspace.RequestApprovalAsync`, verifies that the promise remains pending, and resolves it with Deny. Historical approval evidence never creates a new permission action. Home offers **Review request**, opening the authoritative Activity card with full destination and scope information.

## Grouping and evidence rules

`HomeLiveProjection` reads the retained session snapshot rather than the ephemeral live-event buffer. It filters presentation noise without deleting backend events. Existing `ActivityProjection` boundaries keep source, run, task, provider, model, agent, native identity and parent scope separate. Unrelated commands do not merge. Repeated related file reads become a count; supplied Skills do not become claims of use. Agent/provider file claims say “reported read”; observed Trex/FileWatcher evidence uses observed wording. Test completion without an explicit result does not claim passes. A retry/checkpoint does not imply successful recovery.

Details renders eight recent steps, up to two additional problem steps, and explicitly expanded retained steps. Stable row controls preserve expansion during incoming events. An expanded row remains until collapsed or its underlying evidence leaves the existing 2,000-event retention window. Full output stays outside Home. Original-evidence buttons select the exact retained event in Activity, clear an unrelated search, and use Diagnostic disclosure. If retention has already omitted the event, the UI says so.

Saved running sessions say Saved work, not Working. Waiting is based on actual pending interaction while execution is live. Root completion is distinct from native child completion. A known model appears only for its exact reported root invocation; a child does not inherit the parent's model. Enabled Activity orbs retain their existing lifecycle projection, including unknown/unconfigured health distinctions. No orb, RequestEngine, provider adapter, recovery, terminal, memory, permission or usage-accounting behavior was redesigned.

## Streaming, focus and accessibility

The existing conversation follow controller owns scrolling. It follows within 48px of the bottom, preserves manual reading position when the user leaves the end, and offers Jump to latest. It never takes keyboard focus. The long engine test sends 450 events, keeps the same expanded row instance, retains a mixed Arabic/English unsent draft and composer focus, preserves a manual 150px reading offset, then returns to latest. Details has no nested ScrollViewer. Native terminal focus remains covered by the existing terminal regressions; this phase does not claim a new native cross-window focus test.

Controls retain accessible names and standard keyboard interaction. The live region uses a stable state and heading hierarchy, restrained borders and no new animation. Expanded steps use the actual Fluent Expander theme; independent visual review caught a missing inherited style key before delivery. A null theme during brand-control construction was also fixed and covered by theme tests.

The saved-state matrix switches sessions through waiting evidence, failed and completed-with-fallback states at 720/1280px, 125%/150% layout scaling, and light/dark/high-contrast themes: 36 frames. These are headless layout transforms, not a change to Windows DPI. The existing 84-frame Home/Activity/Graph/Usage matrix also runs at multiple widths and text scales. Existing Arabic/English and page journeys remain in the regression suite.

## Complete identity reset

Five distinct vector constructions were compared at large and native sizes: Relay, Fossil, Counter TR, Talon and Threshold. Relay was selected after visual inspection and an independent design review. Its two paired curved forms and open channel express coordinated work without another T stem or dinosaur face. The dark/ink variants preserve contrast, and 16/24px outputs retain the recognizable silhouette. The design is original work in the broad connection-symbol category; uniqueness and trademark clearance are not asserted.

Preview files under `.tmp/trex-premium-brand/`:

- `concept-comparison.png`: all five concepts on light and dark surfaces, including native-size studies.
- `final-native-sizes.png`: chosen mark, wordmark/sidebar/title/taskbar-scale studies.
- `all-production-native.png`: all 24 production PNGs at their native sizes.

The sidebar and onboarding now use the surface-appropriate shared bitmap, including high contrast. The executable/application icon uses the replacement ICO; the window icon uses the primary Relay raster. All five active SVGs, 24 transparent PNGs and the seven-frame ICO are generated from `src/Trex.Desktop/Assets/trex-geometry.json`. Reproduce with:

```powershell
./scripts/New-TrexLogo.ps1 -Preview
./scripts/New-TrexBrandPreview.ps1
```

`src/Trex.Desktop/Assets/TREX-IDENTITY.md` records concept choices, exact geometry, palette and generation details. All 24 production PNGs were visually inspected in the native-size sheet and checked for size, transparent padding, solid bodies and open central space. The preview's taskbar study is not an actual Windows taskbar capture.

## Independent review and validation

Separate design and engineering reviewers inspected the changes. The design review confirmed the reduction in competing headings, compact action hierarchy, readable narrow/scaled/theme samples and strongest Relay concept. It identified the broken derived Expander theme and an initially incomplete idle capture. The theme was fixed and captures use the headless rendered-frame API. Engineering review checked source boundaries, model attribution, retained IDs, bounded default details, expansion stability, approvals and evidence links. It added adversarial projection and engine-stream tests. An incorrect fixture assumption that the first step was a file read was corrected to select that exact accessible step.

The final independent design recheck passes the inspected headless artifacts. The reviewer reopened idle, running, waiting, tool failure, completed and expanded-detail captures, plus sampled narrow/scaled light, dark and high-contrast cases. Headers, disclosure arrows, populated details and idle controls now render correctly. The reviewer also inspected all production raster sizes. A minor remaining scan limitation is that unnamed tool operations share the generic “Using a tool” heading; exact operation evidence remains one expansion away. This does not affect attribution or retained evidence.

Final verification:

| Check | Result | Evidence under `.tmp/trex-premium-results/` |
| --- | --- | --- |
| Full solution build | 0 warnings, 0 errors | `dotnet build Trex.slnx --no-restore` with the isolated output/profile properties |
| Core regression suite | 627 passed | `premium-core-full.trx` |
| Loopback-only HTTP fixtures | 2 passed | `premium-loopback.trx` |
| Complete desktop suite | 160 passed | `premium-desktop-final.trx` |
| Final screenshot-arrangement fixture | 3 passed | `premium-capture-final.trx`; rerun after a capture-only layout flush |
| Aggregate regressions | 789 passed, 0 failed, 0 skipped | The three final result files above |
| PowerShell AST parsing | All three scripts parse without errors | Launcher and both identity generators |
| Whitespace gate | `git diff --check` passes | Existing CRLF normalization notices are not test failures |

The two HTTP fixtures run outside the filesystem sandbox because that sandbox prevents `HttpListener` handles. They bind only local test endpoints. No external service is called. Earlier failing test runs remain as diagnostic history; the final desktop result supersedes them. This suite includes native ConPTY integration, model-orb lifecycle, usage attribution, capability management, page journeys and the new Home tests.

The last capture-only change flushes dispatcher callbacks and arranges the window immediately before capture. This prevents newly replaced startup chip content from being captured before layout. The design reviewer independently reopened the fresh idle image and confirmed all four example labels plus Auto and Models. No production source changed after the complete suite passed.

## Performance observations

The projection-only 450-event fixture runs ten warmups followed by 100 samples: median 0.234ms, p95 0.415ms, maximum 7.380ms on this machine. Raw results: `.tmp/trex-premium-visuals/home-projection-benchmark.json`. This measures the projection, not input latency, layout, rendering, a provider, native scrolling or Windows DPI.

The 84-frame rendering matrix records a median layout sample of 3.821ms, p95 18.953ms and maximum 129.107ms across Home, Activity, Graph and Usage. These are heterogeneous local elapsed-time samples, not a statistical guarantee or Home-only benchmark. The existing bounded-history fixture submits 10,000 events, retains 2,000, records 8,000 omitted, and projects the retained Activity evidence in approximately 0.291ms. Its graph builds at most 60 grouped nodes. Raw measurements: `.tmp/trex-premium-full-matrix/story-headless-review-metrics.json`.

Home does not build 450 operation controls by default. It uses eight recent rows, two additional problems and user-expanded retained rows. No new animation or whole-card replacement is used during updates. Explicitly expanding many retained steps can still grow the reading surface; that user-driven path is bounded by existing retention rather than a new virtualizer. No claim of measured native frame rate is made.

The broad matrix reports four horizontal bounds observations for controls hidden while Usage is selected. The corresponding dark/high-contrast Usage renders were checked: the visible ledger fits and those Progress/Detailed controls are absent from the rendered surface. Graph overlap observations are empty. These observations are preserved in the metrics rather than silently removed.

## Native acceptance limits

The new native review process started successfully and logged `window_opened`, `Visible=True`, normal window state. Its title is Premium Review - T-Rex and the process responds. The supported Windows Computer Use helper still enumerates older T-Rex windows but does not return the new process in either window or application inventory. No guessed window handle or alternative UI automation was used. Retrying was bounded.

Consequently, native input, live task screenshots, actual Windows 125%/150% DPI, title/taskbar rasterization and native screen-reader behavior remain manual acceptance gaps. They are not represented as passed. The actual request engine, approval wait, synthetic streaming, focus/scroll/expansion and rendering were exercised headlessly instead. No paid provider task ran.

## Change boundaries

Repository changes: focused Home projection/presentation, exact evidence navigation, surface-aware brand consumer, active identity assets/generators, launcher and focused regression fixtures. Existing dirty working-tree changes remain; a repository-wide diff includes work from earlier phases.

System changes: no installation, dependency addition, global environment/configuration, account setup, installed-app replacement, commit, push or publication. Temporary fixture profiles and one separately identified native premium review process were created. Local review build outputs are reproducible artifacts, not distributable release packages.

Suggested future commit message: `feat(desktop): simplify Home live work and introduce Relay identity`.

## Open visual evidence

- [Before running](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/before-home-running.png)
- [Idle](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-idle.png)
- [Running](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-running.png)
- [Waiting](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-waiting.png)
- [Expanded details](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-details-expanded.png)
- [Tool failure](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-tool-failed.png)
- [Failed task](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-matrix-Light-1.25-1280-Failed.png)
- [Completed](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-visuals/after-home-completed.png)

- [Five concepts](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-brand/concept-comparison.png)
- [Final native sizes](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-brand/final-native-sizes.png)
- [All production rasters](C:/Users/isc/OneDrive/Documents/ChatGPT/setup/.tmp/trex-premium-brand/all-production-native.png)

