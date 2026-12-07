# Tirex Product Quality Implementation Plan

**Goal:** Make the existing workspace understandable through project work, an AI team, memory, tools and activity, while retaining the existing backend and permission boundaries.

**Source:** The user's October 21 product brief. The user explicitly requests an internal plan and execution without another design cycle. No commit, publication or installed application changes are permitted.

## Findings and decisions

The current sidebar has ten destinations. Connections and Skills overlap. Memory exposes ten technical sections, permission switches and maintenance actions before showing knowledge. First run asks about work categories before choosing a project. Existing fixed adapters, signed/pinned catalog, connection wizard and capability gateway already own security and installation; reuse them rather than introduce a second installer.

Use seven primary destinations: Home, Projects, AI Team, Memory, Tools, Activity and Settings. Existing internal page IDs and developer surfaces remain addressable. Group teams with AI and instruction skills with tools. Use collapsed Advanced sections in place of a second application-wide mode; this avoids hiding permission notices behind a global preference. Preserve the established app data location unless an explicit TIREX_HOME is supplied, with AGEX_HOME retained as a compatibility alias.

## Implementation stages

- [x] Identity: original geometric vector logo with generated PNG/ICO sizes, Tirex product metadata, explicit profile alias, compatibility tests. Keep internal assemblies/namespaces and repository/update identities.
- [x] Shell and first run: seven navigation destinations, visible text at normal widths, project-first onboarding, AI availability, optional tools/import steps, existing Home composer and attachment flow.
- [x] Memory: project knowledge/search first, Sources, Recent work and Needs attention. Preserve Global, graph, code and all existing maintenance under Advanced. Add bounded format preview and confirmation wizard, dropped-file support, explicit destination, conservative project suggestions, actual import results. Unsupported providers show honest guidance.
- [x] Tools: use existing catalog and reviewed connection wizard. Show source/license/runtime/account/permissions, distinguish local use from external service quotas, offer existing configuration review and testing, retain advanced configuration and instruction skills.
- [x] Projects/activity: project summary before settings, continue work action, existing session detail and operational surfaces remain available.
- [x] Verification: focused tests after each slice; full build/analyzers and tests, rendered layouts at compact/normal widths and three themes, security/privacy review, isolated seeded Debug launcher and delivery report.

## Acceptance and risk checks

1. Existing memory and configuration files remain compatible; explicit test profiles cannot activate the production window.
2. No selected or dropped history is persisted before destination confirmation. File selection is explicit, bounded and cancellable. Unsupported/ambiguous formats are rejected.
3. Switching projects while a dialog is open cannot change its captured destination.
4. Catalog metadata does not imply executable trust or unlimited APIs. Existing installation permission review remains mandatory.
5. All advanced capabilities remain reachable. Narrow layouts, Arabic text and keyboard names stay usable.

## Validation commands

Use the existing user SDK, `$env:USERPROFILE\.dotnet\dotnet.exe`. Run targeted Tirex tests, then build Agex.slnx with analyzers and warnings as errors, run the full solution suite, inspect git diff --check, and render desktop journeys. Review is a separate isolated Debug build; passing tests do not approve its UX.


Execution evidence and explicitly partial scope are recorded in reports/tirex-product-delivery.md. No commit, publication, installed application replacement or global configuration change occurred.
