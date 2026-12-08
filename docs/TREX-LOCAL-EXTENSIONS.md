# Local extensions in T-Rex

Open **Tools → Local extensions**. T-Rex installs reviewed Python package versions into private environments through its existing managed installer. Updates appear when T-Rex ships a newer reviewed pin. Uninstall removes the managed package and leaves project settings and graph indexes available for reinstall.

## Graphify Local

Enable Graphify for a project, then choose **Index project**. T-Rex runs Graphify's code-only update in the background. It stores the index under the T-Rex data root, keyed by project path. It respects Graphify's repository ignore rules and does not register the package with any external assistant. The package uses a T-Rex-owned runtime home.

**Open code graph** opens the Relationships and Query results tabs. Relationship entries show their direction, confidence, and source location. Automatic refresh batches filesystem changes and runs Graphify's incremental update. Agents can use the latest complete index while a refresh is pending. Verify source leads against current files.

MCP access requires a separate project opt-in and T-Rex's file-read and MCP permissions. Graphify serves the project graph over local stdio. Agents can send graph results to their selected provider under the project's cloud policy. Graphify's code graph and the existing memory and collaboration graphs have separate storage and purposes.

Memory Search and Code show Graphify source leads alongside project memory when Graphify is enabled. With agent access enabled, eligible memory context includes bounded source leads and provenance alongside the existing task handoff. Code graph evidence is never written as a durable memory record.

## Cisco Skill Scanner

The scanner uses Cisco's static and static dataflow analyzers. T-Rex does not request cloud analyzers, LLM analysis, or live dependency vulnerability lookups. The scanner reads staged files and does not run skill code.

Desktop catalog downloads, GitHub skill imports, folder and archive imports, and updates can offer a scan before promotion. Enable automatic scanning in Tools to start scanning without a separate prompt. Installation still asks you to review findings or explicitly continue if the scan is skipped or incomplete. A clean report cannot guarantee safety.

The real-package integration test installs both pinned packages into an isolated profile. Set `TREX_TEST_REAL_EXTENSIONS=1` when running `TrexLocalExtensionTests` to exercise it with package network access.

Graphify and Cisco Skill Scanner declare Apache-2.0 package licenses. Graphify's package also includes a MIT license file and notices. These optional packages require no paid service for the local features described here.
