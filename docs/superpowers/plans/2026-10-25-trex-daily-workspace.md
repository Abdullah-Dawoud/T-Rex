# Trex daily workspace implementation plan

**Goal:** Correct native startup and typing failures, simplify daily work, and deliver a review build with explicit acceptance evidence.
**Authority:** User mission attachment 75461495-2466-4141-ad51-9587bdc24e88. Design choices are delegated. No commits, releases, installed-copy replacement, credential/global changes, paid services or silent dependency installation.

1. Inspect native windows, launch/activation logs, terminal focus and keyboard routing before edits.
2. Make startup failures observable; require acknowledged window activation and verify close/relaunch/recovery. Keep profiles isolated.
3. Fix fallback keyboard focus and input; evaluate a maintained Avalonia/ConPTY renderer. Seek specific dependency authorization before adding uncached packages.
4. Present Simple, Detailed and Diagnostic disclosure; add direct utility switches, saved selection and useful focus behavior.
5. Make Graph task-centric with an understandable goal/phase overview and detailed relationship drill-down.
6. Replace the bronze head with a new abstract T/predator identity selected from distinct concepts against explicit criteria.
7. Audit role context, task routing and memory authority. Improve user access to handoff/retrieval without changing grants or inventing evidence.
8. Run native desktop typing and window journeys, regression tests, layout checks and independent review. Record environmental and authorization blockers honestly.
9. Build and visibly launch a new isolated profile with launcher readiness checks and a full delivery report.

Observed initially: the previous launcher requests hidden startup and returns a transient PID; duplicate launches silently return success even if activation fails. Sandbox-launched review processes can remain without targetable user-desktop windows. An unsandboxed fresh-profile launch is targetable through native accessibility; Windows.Graphics.Capture times out in this environment, so screenshot failure alone is not proof of an unresponsive application. Terminal source does not focus the prompt when attached or when the viewport is clicked. Prior tests assign Text rather than proving native focus and typing.

## Delivery evidence

Implementation stages 1–7 are integrated. Dependency integration received explicit user approval. Stage 8 includes real desktop command/cwd/stdin/interruption evidence, independent source review, 602 passing tests, 93 rendered layout images, and clean build/diff gates. Stage 9 produced the isolated v5 executable/profile and validated clean close/relaunch plus synthetic abnormal-termination restart. See `reports/trex-daily-workspace-delivery.md` for exact paths and limitations.

Remaining acceptance: pointer/visual native-desktop coverage (Windows.Graphics.Capture and geometry unavailable), authenticated live-provider/team/memory workflows, and long-running endurance. These are not represented as passed or as daily-use readiness.
