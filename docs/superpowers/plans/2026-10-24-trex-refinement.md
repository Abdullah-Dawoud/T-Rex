# Trex workspace refinement implementation plan

**Goal:** Make the existing runtime architecture readable and locally reviewable as a professional agent workspace.
**Architecture:** Keep bounded source events unchanged. Add a deterministic presentation projection, adaptive details, and coordinated workflow visualization. Retain existing security and approval boundaries.
**Stack:** Existing .NET 10 and Avalonia; existing PowerShell runtime and asset generator.
**Spec:** User attachment c58cd4b6-560d-41b4-a5c3-7379d7cf9491/Pasted text.txt. User explicitly delegates design choices and excludes ordinary questions, commits, releases, installed-copy replacement, and previous-profile replacement.

- [x] Inspect current Home, utility panel, terminal, graph, logo and tests.
- [x] Add tested activity aggregation. Never merge across source, task, actor, or run. Preserve raw events and make sparse details compact.
- [x] Improve terminal interaction and evaluate ConPTY against supported rendering and lifecycle requirements.
- [x] Redesign utility navigation and minimal T-Rex identity; validate small icon sizes.
- [x] Replace vertical graph with meaningful phase/actor organization, truthful relationships and coordinated selection.
- [x] Seed realistic synthetic grouped examples in a new profile and separate build directory.
- [x] Run focused and regression tests, rendered theme/width/text-scale checks, independent review, and diff whitespace checks.
- [x] Deliver launch paths, architecture limits, measured performance, acceptance checklist, and repository/system change separation.

Review focus: mixed-source evidence must not become observed success; interleaved concurrent runs must remain distinct; raw selections must map to their containing groups; sparse details must not show blank fields; shell input must remain user-owned and unaudited; Arabic and scaled text must remain readable.

