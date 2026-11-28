# Premium Workspace Implementation Plan

**Goal:** Implement the approved Premium Workspace UX & Live Collaboration Graph brief using the existing application and real execution evidence.

**Architecture:** Retain Avalonia controls, NativeWebView, Workspace state and RequestEngine events. Browser views retain their native instances; model discovery remains owned by the model service; media previews use bounded asynchronous decoding; graph entities derive only from recorded events, tasks and artifacts. Preserve the transparent logo, settings, credentials, projects and previous RC package.

**Tech stack:** Existing .NET 10, Avalonia 12.1.3, Avalonia.Controls.WebView 12.1.0. No new framework or large downloads.

**Spec:** The user-approved “TREX — PREMIUM WORKSPACE UX & LIVE COLLABORATION GRAPH” brief and its two visual references. Reference labels and fictional statuses are not product data.

## Implementation checklist

- [x] Browser: simplify WebPreview and WorkspacePanel browser presentation; retain tabs and separate session boundaries. Native WebView navigation/resizing remains unverified.
- [x] Models: hide the standalone provider adapter from ordinary selection without deleting data; cached-first composer model refresh with cancellation, timeout, single-flight and preserved selection.
- [x] Attachments: bounded asynchronous image thumbnails, safe video-poster fallback, file metadata and preview actions; restore from saved attachment provenance.
- [x] Graph: expand the existing evidence projection and retained canvas into agent/task/tool/artifact relationships; incremental controls, bounded layout, filters, navigation, details and persisted viewport.
- [x] Integration: focused tests, independent review, full Core/Desktop gates, actual supplied-image renders and real local FFmpeg fixture.
- [x] Delivery: reuse the isolated recovery review build and runtime dependencies; report exact launch command, hashes and unverified acceptance conditions.
- [ ] External acceptance: native helper does not expose the verified review window; fresh OpenCode model inventory fails because its managed-service port is occupied. No native/live-provider success claim. See `reports/trex-premium-workspace-verification.md`.

## Ownership

Browser worker owns WebPreview.cs, WorkspacePanel.Browser.cs and coordinated browser-only WorkspacePanel.cs changes. Model worker owns model-service/selector and catalog changes, excluding HomePage attachment methods. Graph worker owns AgentGraphView.cs, AgentGraphProjection.cs and graph helpers. Parent owns attachment preview controls, HomePage attachment methods, integration, documentation, builds and verification. No simultaneous builds into shared output directories.

## Validation and stopping rule

Exercise cancellation, stale completions, corrupt/missing files, unavailable providers, selection retention, panel expansion, RTL/LTR, restart and bounded large workflows. Preserve browser and approval security boundaries. Do not commit, push, publish, replace installed applications, change global configuration or manufacture workflow evidence. Stop when the brief's paths work and the remaining external verification limits are explicitly documented.
