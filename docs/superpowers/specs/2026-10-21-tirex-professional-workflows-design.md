# Tirex professional workflows and production-readiness specification

Date: October 21, 2026, Europe/Istanbul. Status: **Written specification awaiting user approval.**

The user approved the shared architecture direction on October 21. This document defines the resulting product behavior and acceptance conditions. It does not authorize implementation, installation, external account changes, commits, publication, or release. After specification approval, the next deliverable is the implementation plan.

## 1. Outcome and boundaries

Tirex must support daily project work through professional teams, understandable capability setup, and reliable project memory. A department must contribute operational behavior, not merely a name or a long prompt. Users should start with good defaults and see what is available, what is missing, what changes setup will make, and what evidence supports completion.

The phase includes professional team templates, customization, project recommendations, shared readiness, guided skill/tool setup, proportional orchestration, memory sources and capture, a new logo, and an isolated review build. These are coordinated workstreams with separate validation gates; they must not become one unreviewable rewrite.

Mandatory invariants:

- Preserve project isolation, server-bound memory grants, source-first authority, provenance, and Phase 1/2 memory semantics.
- Preserve user data, existing installed AGEX/Tirex copies, existing CLI/assembly identifiers, and technically sensible configuration compatibility.
- Reuse current installers, connection checks, capability routing/gateway, secure store, settings owner, and memory store. Do not add a competing permission or execution system.
- Never change external Codex, Claude, Gemini, OpenCode, Antigravity, or user-global MCP configuration implicitly. A setup approval names its exact destination and scope.
- Do not read credentials, cookies, browser profiles, private history, or arbitrary home directories to populate demonstrations or discovery.
- No silent runtime, package, model, service, hook, or MCP installation. No automated authenticated browser scraping or reverse-engineered private history endpoints.
- Do not commit, push, publish, release, replace an installed application, or claim final UX approval.
- Keep semantic success, warning, error, connection, and selection colors. Monochrome branding must not remove meaningful state colors.

Explicit exclusions: a new provider billing service; an enterprise cloud-history/compliance integration; automatic submissions, job applications, campaigns, deployments, or releases; an agent vendor migration; a replacement memory database; universal support for undocumented formats; a new background daemon; and permanent storage of every message as durable knowledge.

## 2. Inspected baseline and reuse

The current repository is an uncommitted Tirex 2.5.5 local review build. Existing modified and untracked files are prior work and must remain intact. No clean-tree assumption or reset is permitted.

| Existing owner | Evidence and intended extension |
| --- | --- |
| `src/Agex.Core/Teams/JobTeams.cs` | Eleven job teams, requirements, approval guidance, workflow text, program discovery, and readiness checks. Add structured department definitions and shared readiness projection. |
| `src/Agex.Core/Settings/AgexSettings.cs` | Settings schema 7; agent groups, active job team, and team skill associations already exist. Extend through the current settings owner. |
| `src/Agex.Core/Orchestration/CapabilityRouting.cs` | Request capability plan, permissions, recovery actions, browser/computer tool routing. Extend its inputs from shared capability facts; do not bypass its enforcement. |
| `src/Agex.Core/Connections/AgentCapabilityGateway.cs` | Actual agent/tool invocation boundary. Continue using it for runs and applicable tests. |
| `src/Agex.Core/Skills/SkillManager.cs` | Catalog validation, installation, enablement, compatibility, account checks, permissions, updates, removal. Keep this owner. |
| `src/Agex.Core/Connections/ManagedPackages.cs` | Reviewed profile-local packages and fixed launch commands. Reuse for approved executable dependencies. |
| `src/Agex.Desktop/Workspace.cs` | Team briefs, skill selection, request construction, project capture. Bind a resolved department configuration here. |
| `src/Agex.Core/Orchestration/RequestEngine.Memory.cs` | Working memory, per-agent activity, completion ledger. Extend structured evidence capture and failure visibility. |
| `src/Agex.Core/Memory/MemoryIngestion.cs`, `MemoryImportReview.cs`, `MemoryHistoryImporters.cs` | Explicit import preview, conservative assignment, fingerprint checks, original IDs, and review candidates. Extend through provider readers and bounded streaming. |
| `src/Agex.Core/Memory/MemoryCoordination.cs` | Source verification, context assembly, handoff, backup/restore. Add profile-aware ranking without changing grants. |
| Desktop Teams, Skills, Connections, Memory pages | Keep existing navigation IDs and advanced features; present coherent guided flows across their existing owners. |
| `scripts/launch-tirex-review.ps1`, `scripts/New-TirexLogo.ps1` | Existing isolated profile and reproducible asset generation. Extend instead of adding another launcher or graphics stack. |

Baseline evidence from the preceding inspection: seven focused core Tirex tests and ten focused desktop Tirex tests passed. A command-local empty `UsedAvaloniaProducts` property avoided a sandbox-denied Avalonia telemetry write; no ACL or global setting changed. This is baseline evidence only, not validation of this specification or the future implementation. Existing `git diff --check` had no whitespace errors and reported a pre-existing CRLF/LF warning.

## 3. Shared domain architecture

Separate immutable catalog definitions, saved user choices, observed availability, and request execution. UI state must not manufacture readiness.

### 3.1 Department definition and customization

A team definition contains a stable ID and revision; name and purpose; task examples; expected outputs; specialist roles and activation policies; capability requirements; recommended workflow skills and tool providers; preferred agent characteristics; default permission recommendations; workflow stages; review and quality gates; handoff schema; fallback rules; and a memory retrieval profile.

Keep existing IDs such as `software-builder`, `research-lab`, and `architecture-bim`. Rename Software Builder to Software Engineering in presentation. Add `ui-ux-design`. Ship the twelve departments in section 6, retaining Computer Operations, Job Search & Applications, and Local / Private AI alongside the nine required core departments.

Built-ins are immutable defaults. Configure saves a user overlay; Reset restores that team's defaults after showing the affected settings. Duplicate produces a new stable custom ID with its own name and complete saved configuration, retaining origin ID/revision for provenance. Users can rename, enable/disable roles, pin supported agent/model choices, add/remove skills and tools, and tighten or request changes to permissions. A permission recommendation is never a grant.

Overrides are profile-local. Project selection and project-specific overrides are saved with the existing project profile. Precedence is built-in definition, profile customization, then explicit project override. Existing saved agent groups remain agent pools, not department definitions. Show this distinction in advanced settings; do not silently replace either selection with the other.

Invalid or deleted selections are visible and repairable. Unknown capability/provider IDs remain in saved custom data as unavailable references. An invalid custom record must not discard the rest of the configuration. Deleting a custom team requires reassignment or clearing affected project selections and never deletes skills, accounts, or memory. Disabling a role cannot bypass a task's mandatory safety gate.

### 3.2 Capability facts and providers

A capability is a precise outcome, such as local repository inspection, remote issue access, library documentation, browser testing, BIM model inspection, or document rendering. Do not equate local filesystem access with remote GitHub access.

A capability definition specifies acceptable provider alternatives and required operations. A provider can be an agent feature, built-in tool, instruction skill, managed MCP, or explicitly imported connection. A requirement records required/recommended/optional importance, purpose, triggering project/task evidence, privacy restrictions, and safe fallback.

An instruction skill provides workflow guidance. It does not provide a browser, terminal, database connection, or model capability by itself. A browser-testing capability may require both a workflow and a usable browser provider. Alternative providers satisfy only equivalent operations. Native browser access can substitute for a reviewed browser MCP when its real capabilities and permissions match.

Shared observations include installed/enabled state, team attachment, compatible selected agents, runtime prerequisites, authentication, effective permissions, transport/configuration validity, last test result/time, and observation source. Availability is contextual to project, selected agents, privacy policy, and task operations. A catalog recommendation is never proof of availability.

The shared service projects these facts into existing team checklists, skill cards, connection rows, and request `CapabilityPlan`. Request dispatch revalidates enforceable facts. It does not trust a cached card, recommendation, serialized team, or agent-written claim.

### 3.3 Honest readiness

Use no readiness percentage. Each item has one primary state, a plain-language reason, additional blockers, and a repair action:

| Item state | Meaning and repair |
| --- | --- |
| Ready | A compatible enabled provider exists and required prerequisites and effective grants permit the intended operation. Show verification scope and age. |
| Needs install | No usable installed provider; review the selected provider's installation plan. |
| Disabled | Installed but globally disabled or excluded from the selected team; offer the relevant enable/attach choice separately. |
| Needs login | A supported check identifies missing or expired authentication; open the provider's existing login flow. |
| Needs permission | The provider exists but the operation is denied or needs an unapproved grant; show scope and request change. |
| Needs prerequisite | A runtime, program, dependency, model, or agent capability is missing; name it. |
| Needs configuration | Required settings are missing or invalid; edit them in the guided flow. |
| Needs check | State is unknown/stale or a required safe probe has not run; offer a bounded check. |
| Unavailable | Unsupported platform/version, failed provider, or unavailable catalog reference; explain alternatives or retry. |

Optional is an importance badge, not an availability state. A broken optional provider must not make a usable team appear blocked. Required unsupported items remain blockers; do not remove them from the denominator or silently call them optional.

When several blockers coexist, show the first actionable blocker in this order: unsupported platform/version or invalid reference, missing installation, global/team disablement, incompatible agent or missing prerequisite, invalid configuration, missing login, denied permission, failed/expired required probe. Keep every other blocker in details. A failed probe never masks an explicit permission denial. A cached successful probe cannot clear a newer denial, logout, or configuration change.

Team aggregation:

- **Needs setup:** any baseline required capability is not Ready, including the ability to run the core workflow with at least one suitable enabled agent.
- **Partially ready:** all baseline required capabilities are Ready and at least one recommended capability is not Ready.
- **Ready:** all required and recommended capabilities are Ready. Missing optional capabilities remain visible without changing this state.

Display required blockers separately from recommendations. A Partially ready team can run supported tasks with disclosed limitations. A Needs setup team can still show details and run a different explicitly supported read-only task; it cannot start the blocked operation. Task preflight may impose additional requirements, such as browser testing for an interactive UI change or authorization for model edits. Team readiness never means every conceivable task is supported.

Unknown/stale observations are never treated as freshly verified. Show presence, configured state, connection-tested state, and AI-tested state distinctly. An instruction skill passes a validation check, not an invented live execution test. An account check must not trigger an AI call.

## 4. Project evidence and recommendation rules

Use offline evidence before external research: known manifest names and bounded contents, project configuration, recognized source extensions, and user-declared workspace purpose. Respect ignored folders and links. Do not execute project manifests, package scripts, macros, build files, or arbitrary detection commands.

Recognize C#/.NET/Avalonia, JavaScript/TypeScript with React/Next.js, Supabase configuration/dependencies, Python, Flutter, Unity, and design/BIM/document workspaces. A marker needs a valid readable file or declaration, not a substring in a random filename. Record evidence path and detection time. Conflicting/mixed stacks produce multiple scoped suggestions; absent evidence produces no confident stack claim.

Examples of recommendation behavior:

- C# + .NET + Avalonia suggests Software Engineering with local repository inspection, Git, code search, current .NET/Avalonia documentation, and appropriate tests. Browser tooling is optional unless the task has a web surface.
- Next.js + Supabase suggests documentation, browser testing, and Supabase integration. A Supabase MCP remains recommended only for work that needs remote project access; no database credential is read during stack detection.
- A Figma-linked design workspace suggests UI/UX Design and Figma connection; local screenshots can support design review without Figma.
- Python data files suggest Data Analyst; Unity and Flutter suggest their relevant software workflows without installing all language tools.
- Local/private policy excludes cloud-only providers and tools that send project data externally. Explain which recommendation was excluded and offer a local alternative when one exists.

Project recommendation never auto-switches the active team or changes agents, models, permissions, or installations. Users can dismiss or choose a different team. Show at most three initial suggestions with reasons and an expandable full list.

## 5. Role activation and execution contract

Roles are responsibilities, not a promise of one process or paid call per role. The existing request intent, explicit user mode, task plan, relevant files, and risk evidence determine activation. Keyword matching alone cannot prove low risk.

Use three execution shapes:

1. **Direct:** a question, analysis, or small isolated task uses one suitable agent. The agent performs the applicable self-checks. The result labels self-review accurately.
2. **Planned:** a multi-step feature, cross-file change, multi-artifact deliverable, or coordination task activates lead/planning, execution, and review responsibilities. One agent may cover sequential responsibilities. Parallel agents require explicit independent tasks and bounded write ownership.
3. **Sensitive:** authentication/authorization, secrets, production configuration, migration, destructive work, financial logic, externally sent content, or safety-relevant BIM changes add the relevant risk review and approval gates. Uncertain risk uses the more conservative gate until resolved.

Before execution, show the goal, department, active responsibilities, selected agent/model destinations, applicable permissions, and blocking capabilities. Reuse existing request planning and approval surfaces rather than adding a compulsory large wizard to every small task.

Agent/model selection uses actual adapter capabilities, enabled state, health, authentication, configured model availability, privacy, project needs, and explicit user pins. Software prefers repository-capable editing/testing agents; design prefers image-capable inspection for visual tasks; research requires source access; data needs a permitted analysis runtime; local/private requires verified local destinations. Do not hard-code an unverified model name or assume one provider is always best. Unavailable pinned models produce a visible repair or approved fallback, not silent substitution.

Sequential work is the default for shared files. An execution plan names task dependencies and allowed write paths; overlapping or unknown write sets serialize. Revalidate ownership before writes. Existing snapshots/undo remain in force. No task may acquire wider scope by being handed to another role. Parallel completion does not imply integration success.

A review finding can send work back to execution. Quality gate status is Passed, Failed, Not run, or Not applicable with evidence/reason. Only actual tool output can support a reported test pass. If a required gate fails or cannot run, the outcome remains incomplete or explicitly limited. An unavailable independent reviewer is disclosed; if independence is required by the risk policy, the task cannot be certified as reviewed.

The default policy requires a fresh reviewer context before sensitive writes can be declared complete, including authentication/authorization, secret handling, schema/data migrations, financial logic, production infrastructure/configuration, and destructive operations. This is a separate review pass and may use the same provider/model; it must not reuse an implementer's unsupported success claim as evidence. Users can request broader independent review. Read-only analysis does not activate a second process merely because its subject is sensitive. Disabling the reviewer role leaves sensitive execution awaiting review rather than bypassing this rule.

Use existing fallback limits and avoid unbounded retries. Do not repeat a write on another provider after uncertain execution until current file/task state is inspected. Preserve completed work on cancellation. External quota exhaustion pauses or selects a permitted visible alternative; it never purchases credits or weakens privacy. Never start multiple agents merely because the template contains multiple roles.

## 6. Built-in professional departments

The following definitions are mandatory product behavior. Each has distinct capability links, workflow guidance, memory priorities, activation rules, gates, and outputs. Catalog entries that are absent remain honest setup gaps; they are not falsely presented as installed.

### 6.1 Software Engineering (`software-builder`)

- **Purpose and roles:** repository diagnosis and delivery. Implementer is the baseline; lead activates for cross-module work; tester activates for changed behavior; reviewer for nontrivial changes; security/reliability reviewer for sensitive paths.
- **Capabilities and skills:** require a suitable agent and project inspection; code changes additionally require write approval and snapshots. Recommend Git, repository search/code intelligence, systematic-debugging, test-driven-development, verification-before-completion, and requesting-code-review. Planning guidance applies to planned work.
- **MCP/tools:** recommend Context7 for library-specific work and GitHub for remote issues/PR tasks. Browser testing through Playwright/native support is task-dependent. Serena, Repomix, Supabase, and other database tools are suggested only with matching evidence and need.
- **Workflow and review:** inspect source/tests and current memory, reproduce or define acceptance, plan proportionally, change, test, review, verify, hand off. Review targets correctness, regression, security boundaries, and missing tests.
- **Quality/output:** relevant build, tests, static checks, and manual behavior where applicable; deliver files changed, evidence, risks, and remaining work. Missing toolchains permit analysis, not a false tested claim.
- **Memory:** architecture, decisions, bug lessons, important files, test commands/results, and unresolved issues. Default project writes require existing approvals; pushes/releases remain separately approved.

### 6.2 UI/UX Design (`ui-ux-design`)

- **Purpose and roles:** product usability and implementation-ready interaction design. Product designer is baseline; researcher for user evidence; information architect for navigation/flows; system designer for reusable patterns; accessibility/visual reviewer for delivered interfaces.
- **Capabilities and skills:** require project/artifact inspection and a suitable agent. Recommend a first-party product-design workflow covering evidence, user flows, responsive behavior, accessibility, and handoff; frontend-design and webapp-testing apply to code-backed UI work.
- **MCP/tools:** Figma connection for Figma deliverables; browser inspection/Playwright for live interfaces; screenshot/image support for visual review. Figma is not required for a screenshot-based audit. No generic creative-tool bundle.
- **Workflow and review:** inspect current product and constraints, identify user problems, map flows, define interactions and states, apply design system, inspect compact/large layouts, validate accessibility, and hand off. Review includes empty/loading/error/disabled states and keyboard behavior.
- **Quality/output:** usability rationale tied to evidence; hierarchy and consistency; contrast, focus order, labels, responsive layout, and implementation feasibility. Deliver flow/spec, annotated assets or designs, component/state guidance, and unresolved validation needs. A text-only agent cannot claim visual inspection.
- **Memory:** design decisions, tokens/components, user feedback, accessibility issues, and implementation constraints. External design edits/uploads require the existing scoped approval.

### 6.3 Research Lab (`research-lab`)

- **Purpose and roles:** evidence-led investigation and synthesis. Researcher is baseline; source evaluator for consequential/contested claims; synthesizer for multiple source sets; contradiction reviewer for conflicting evidence.
- **Capabilities and skills:** require a suitable agent and access to the selected sources. Recommend a first-party evidence-research workflow, PDF/document reading, and citation verification.
- **MCP/tools:** recommend Fetch for selected public pages and one suitable search provider when live research is needed. Show actual account/quota requirements. Context7/DeepWiki apply to technical/public repository research; paid search is never selected silently.
- **Workflow and review:** frame question and date scope, choose primary sources, retain citations, compare evidence, identify contradictions, and state uncertainty. Review claim coverage and source freshness rather than code style.
- **Quality/output:** sourced report, comparison, evidence gaps, and dated conclusions. Offline work remains useful but is labeled as based on provided/local sources; current-web claims need current access.
- **Memory:** source references, durable findings, conflicting evidence, freshness limits, and unresolved questions. Default read access plus approved local report output; no account signup or website submission without approval.

### 6.4 Architecture & BIM (`architecture-bim`)

- **Purpose and roles:** building-design support and model/document QA. Architectural analyst is baseline; BIM coordinator for model relationships; quantity reviewer for schedules; regulation researcher for jurisdiction-sensitive questions.
- **Capabilities and skills:** recommend a first-party BIM review workflow covering units, coordinate/reference systems, assumptions, revision provenance, quantities, and drawing/model consistency; PDF and spreadsheet workflows support schedules.
- **MCP/tools:** optional Autodesk AI Bridge with explicit read/edit distinction; Revit/AutoCAD only when installed and needed; document tools and source research for drawings/codes. IFC/PDF analysis does not imply native RVT/DWG editing support.
- **Workflow and review:** establish project units, jurisdiction, model/document versions, inspect copies, identify issues, validate schedules and cross-references, review, and hand off. High-impact model edits activate a specialist review gate.
- **Quality/output:** traceable issue list, assumptions, schedules, drawings/report references, and verification limits. Do not certify regulatory compliance or infer local codes without evidence.
- **Memory:** design constraints, units, model revisions, coordination decisions, code references, and unresolved clashes. Model writes, issued drawings, and external delivery retain explicit approval; unavailable bridge falls back to supported artifacts.

### 6.5 Marketing & Growth (`marketing-growth`)

- **Purpose and roles:** positioning, acquisition planning, content, and experiments. Strategist is baseline; analyst for audience/market evidence; copy specialist for content; claims/brand reviewer before delivered campaigns.
- **Capabilities and skills:** recommend a first-party campaign workflow covering audience evidence, positioning, claims, channel constraints, experiment hypothesis, and success metrics; document/data workflows for briefs and reports.
- **MCP/tools:** public web research, browser inspection for landing-page audits, and optional connected analytics. Publishing tools are optional and remain separately authorized. No assumption that API search or analytics is free.
- **Workflow and review:** inspect brand/audience, research, choose measurable hypothesis, produce variations, review factual claims and brand consistency, deliver an execution plan. Review distinguishes measured results from estimates.
- **Quality/output:** campaign brief, supported messaging, content calendar, experiment plan, and measurement gaps. Offline exports can support analysis without live accounts.
- **Memory:** audience, positioning, voice, approved claims, campaign evidence, and measured outcomes. Publishing, sending messages, spending budget, and uploading customer data always retain approval.

### 6.6 Data Analyst (`data-analyst`)

- **Purpose and roles:** reliable data cleaning, analysis, visualization, and reporting. Analyst is baseline; data-quality reviewer for joins/cleaning; statistical reviewer for inference; visualization reviewer for shared charts.
- **Capabilities and skills:** require readable permitted data and an agent. Executed analysis requires an available approved runtime; recommend a first-party data-analysis workflow, jupyter-notebook for notebook tasks, and spreadsheet workflows for workbooks.
- **MCP/tools:** local file/data inspection first; Python/SQL tools when present; database MCP only for requested data sources with least-privilege access. Production database writes are not a default capability.
- **Workflow and review:** inspect schema and units, profile missingness, preserve input, record transformations, analyze, validate totals/joins, visualize, report reproducible steps. Review checks denominators, leakage, uncertainty, and misleading charts.
- **Quality/output:** reproducible analysis, cleaned derivative data, charts, data-quality findings, and limitations. A missing runtime permits a plan or qualitative inspection, not invented computed numbers.
- **Memory:** schemas, definitions, cleaning decisions, validation results, and reproducibility instructions. Avoid promoting raw personal rows or large data payloads into memory; cloud sharing needs the existing grant.

### 6.7 DevOps & Release (`devops-release`)

- **Purpose and roles:** safe delivery and operability. Platform engineer is baseline; release coordinator for multi-stage delivery; configuration reviewer for infrastructure; rollback/recovery reviewer for deployment work.
- **Capabilities and skills:** recommend gh-fix-ci, verification-before-completion, appropriate deployment workflow, configuration validation, and rollback planning. Commands and environment access are task-specific requirements.
- **MCP/tools:** Git/CI inspection; GitHub for remote CI; Docker only for container work; matching cloud documentation/integration only for the selected platform. Never enable every cloud provider.
- **Workflow and review:** inspect target environment and desired state, validate configuration, identify blast radius, prepare rollback, stage changes, verify, and hand off. Review checks secrets, drift, rollback, and target identity.
- **Quality/output:** validated configuration, deployment/release plan, checks, rollback instructions, and observed environment status. Without credentials, stop at local validation and plan.
- **Memory:** environment topology without secrets, release decisions, failure lessons, runbooks, and verification evidence. Production changes, infrastructure writes, publishing, and releases require explicit scoped approval.

### 6.8 Security Review (`security-review`)

- **Purpose and roles:** evidence-backed vulnerability and configuration assessment. Security analyst is baseline; threat modeler for trust-boundary work; finding validator for candidate issues; remediation reviewer for fixes.
- **Capabilities and skills:** recommend security-best-practices, security-threat-model, differential-review, semgrep-scan when applicable, and verification guidance. Use read-only inspection by default.
- **MCP/tools:** repository/code intelligence, dependency data, and matching scanner if installed and approved. Network scanning or exploitation is never enabled as a generic default.
- **Workflow and review:** establish authorized scope and assets, inspect trust boundaries, discover and validate findings, calibrate impact, propose fixes, and verify only within approved scope. Review eliminates unsupported findings and documents residual uncertainty.
- **Quality/output:** actionable findings with source locations, evidence, impact, reproduction constraints, and remediation. Missing scanners do not prevent static inspection; results disclose coverage.
- **Memory:** validated patterns, boundaries, mitigations, and lessons, without secrets or weaponized payload dumps. Expanding scope, active probes, and remediation writes require their normal approvals.

### 6.9 Document Office (`document-office`)

- **Purpose and roles:** professional reports, PDFs, spreadsheets, and presentations. Author is baseline; editor for long-form consistency; data checker for numerical content; layout/accessibility reviewer for exported artifacts.
- **Capabilities and skills:** recommend pdf-documents and a first-party artifact-production workflow with document, spreadsheet, and slide-specific checklists. Available instruction guidance must not be confused with an installed renderer or editor.
- **MCP/tools:** existing extraction/rendering capabilities, Office/LibreOffice when available, and optional connected document services. Avoid installing a duplicate office/runtime stack.
- **Workflow and review:** inspect reference/template, establish audience and format, draft, verify claims/formulas, render/export, inspect visual output, and deliver editable source plus requested formats.
- **Quality/output:** readable pagination, typography, table/chart correctness, citations, accessibility, and requested file format. If rendering is unavailable, disclose that visual QA is Not run; do not certify layout from text alone.
- **Memory:** document conventions, approved terminology, reusable structure, source references, and revision decisions. No automatic external sharing, emailing, or overwriting source documents.

### 6.10 Computer Operations (`computer-operator`)

- **Purpose and roles:** controlled browser/desktop procedures. Operator is baseline; procedure planner for multi-step work; verification responsibility checks actual post-action state.
- **Capabilities and skills:** require the specific browser or desktop-control capability the task needs, with explicit permissions. Recommend a first-party operations checklist and browser workflow where relevant.
- **MCP/tools:** reviewed Windows MCP or browser provider selected by task; filesystem alone never satisfies desktop control. Unsupported platforms show the correct limitation.
- **Workflow/review/output:** inspect current state, define reversible steps, perform approved actions, observe results, report changes and recovery steps. Gate on target identity, confirmation of sensitive actions, and observed success.
- **Memory and fallback:** retain safe procedure steps and recovery lessons, never passwords, cookies, or private screen dumps. If control is unavailable, provide an explicit manual procedure without claiming execution.

### 6.11 Job Search & Applications (`job-search`)

- **Purpose and roles:** evidence-based job matching and application preparation. Career researcher is baseline; resume editor for tailoring; application reviewer checks factual claims and requirements.
- **Capabilities and skills:** recommend research and artifact-production workflows; browser inspection and document tools as needed. Account access is optional for research and required only for an explicitly selected account operation.
- **MCP/tools:** one selected search/browser provider and optional approved document services. No bulk outreach or account automation by default.
- **Workflow/review/output:** inspect approved career facts, compare role requirements, tailor truthful materials, review, and deliver a shortlist, resume/letter drafts, and application checklist. Gate on factual accuracy and personal-data exposure.
- **Memory and fallback:** retain approved career facts, preferences, and application state within the selected project. Offline postings remain usable. Sending, applying, uploading a resume, or contacting a person requires explicit approval.

### 6.12 Local / Private AI (`local-private`)

- **Purpose and roles:** useful work under a strict local-data policy. Local assistant is baseline; sequential planner/reviewer responsibilities activate only within the local model's demonstrated abilities.
- **Capabilities and skills:** require a verified local endpoint and local model; reject cloud-routed model aliases and external-only tools. Recommend local repository/document workflows matched to actual adapter capabilities.
- **MCP/tools:** built-in project inspection and explicitly local services; network access to external services is disabled for this profile. Local loopback use does not authorize an arbitrary remote endpoint.
- **Workflow/review/output:** inspect permitted inputs, disclose model/tool limits, produce a bounded answer/artifact, self-check, and hand off. Read-only text models cannot claim file editing, browser use, or test execution.
- **Memory and fallback:** prioritize project constraints, durable local decisions, and unresolved work. Local tools remain available subject to permissions. If local execution is unavailable, stop with a repair action; never fall back to a cloud model silently.

First-party workflow skills mentioned above must contain substantive task instructions, evidence requirements, failure behavior, and handoff guidance. They must use ordinary manifests and existing skill selection/validation. Bundle their reviewed local content so core department setup need not download instructions. External catalog skills retain their existing source and trust metadata. Do not create twelve empty wrapper skills to make checklists appear complete.

## 7. Skills and team setup experience

### 7.1 Discovery and detail

Tools retains its main destination. Skills is a clear first-class view within Tools, reachable directly from team requirements and Home. Provide Available, Installed, Recommended, and Needs setup filters plus search and team/project filters. A team-linked entry opens the same capability detail flow in place; it does not require unrelated navigation.

Every card shows purpose, instruction/tool type, installation and enablement, selected-team attachment, usable agents, recommending teams, readiness reason, and the next meaningful action. Detail shows permissions, source/revision/license/trust, requirements, destination, test scope/time, and update status. Unknown update status says Not checked, never Up to date. Advanced paths and raw configuration stay available but are not prerequisites for normal use.

Supported actions are Install, Enable, Disable, Configure, Validate/Test, Attach/Detach, and Remove as applicable. Global enablement and team attachment are distinct. Attaching to a team cannot silently enable a globally disabled skill, broaden agent access, or override a project exclusion. Disabling/removing shows affected teams and projects. Removing a skill does not delete associated user documents or external service data.

### 7.2 Guided setup transaction

The shared flow is Select capability/provider and team, inspect prerequisites, review changes and permissions, explicitly approve, install/configure, enable and attach as approved, validate/test, show actual result. Support installing an already selected skill and setting up all selected recommendations through the same flow.

The review lists each action, source and pinned version, trust, runtime requirement, disk/config destination, effective scope, permissions, network destinations, accounts, quotas or unknown costs, and any future AI test cost. Optional tools start unselected. Already installed items are reused; existing disabled/denied choices remain visible. Dangerous grants and external account steps retain their specific approvals. Paid/limited external services never receive a blanket free label.

Preparation is read-only and captures project ID/path, team ID/revision, provider version, action list, and requested permission changes. Before execution, revalidate these inputs. A project switch cannot retarget an open setup flow. Changed trust/version/permission facts invalidate the review and require a refreshed preview.

Installation uses the existing managers with explicit permission choices; never pass an implicit all-allow default for new setup. Keep existing deny choices. Risky actions default to Ask each time where supported. Installer prerequisites never run merely because the wizard opens. Provider login uses existing account flows and secure-store references; secrets never enter team definitions, logs, source control, or exported profiles.

Each item records Pending, Running, Completed, Failed, Cancelled, or Skipped with a sanitized reason. Commit attachment only after the approved item is successfully installed/enabled; connection-test failure may retain the configured item as Needs check/Unavailable but must not call it Ready. One failure does not erase successful independent items. Do not execute dependent items after a failed prerequisite.

Cancellation stops new actions, cancels the current operation where supported, preserves known successful installations, and reports partial progress. Retry reuses completed work and rechecks prerequisites. Rollback can detach newly attached items and remove newly installed unused items only after showing affected consumers; never remove a previously installed shared provider automatically. A crash must leave a recoverable per-item result, not a false success.

### 7.3 Validation and troubleshooting

Instruction validation checks manifest/content integrity, compatibility, effective permissions, enablement, and selection. Tool validation adds safe configuration/runtime/transport checks and the current gateway's allowlisted probes. No arbitrary MCP tool call is guessed as a test. AI-assisted use testing is a separately labeled action with provider/quota disclosure and existing request approvals.

Diagnoses distinguish missing runtime/dependency, permission denied, unsupported agent/version, missing MCP, login required, disabled/excluded, invalid configuration, startup failure, offline service, and quota failure. Show a direct repair action and sanitized details. Raw stack traces are hidden behind diagnostic export and redacted; no secret appears in a toast. A check that cannot safely prove usability says Not checked.

## 8. Memory source architecture and research

### 8.1 Source types and visible state

Preserve three source classes: **Tirex session activity**, **external history/import**, and **agent-provided summary snapshot**. They can reference one another but cannot be relabeled as equivalent evidence. An external cloud product and its CLI are separate entries: ChatGPT versus Codex; Claude versus Claude Code; Gemini Apps versus Gemini CLI; Antigravity App/CLI/IDE where their documented stores differ.

A source registration records a stable ID, provider/client kind, method and parser/protocol version, bound project, approved root or endpoint reference, selected session filters, grant reference, source limitations, consent time, last attempt/success, errors, and sync checkpoint. Credentials remain in the existing secure store. Registration is profile-local, not portable machine-specific configuration in tracked source.

Memory Sources presents Connected, Available, Manual import, and Capture from AI. Source badges use Connected, Needs login, Manual export required, Local history found, Unsupported, or Limited integration. Show failures and last-sync time separately. Connected means an authorized path is usable, not that every chat exists locally or all content has synchronized. Local history found means approved metadata was discovered; it does not mean imported. Tirex Sessions says Connected only when project activity capture is enabled and storage is usable.

Source registration, import, and snapshot save require a selected project. Projectless sessions retain existing behavior and are not silently assigned to whichever project opens next. Unsupported personal/global-history storage is not introduced through this flow.

### 8.2 Provider research conclusions and delivery contract

The following findings were checked against primary documentation on October 21, 2026. Documentation access is not a real-account integration test. Exact protocol/format support must be pinned and tested during implementation planning; unsupported installed versions must fail visibly without guessed parsing. No new provider integration is implemented by this specification.

| Client | Primary finding | Required path for this phase and honest limits |
| --- | --- | --- |
| Codex | The documented app-server can list/read stored threads and page history without resuming. Local rollout import already exists in Tirex. [Codex App Server](https://learn.chatgpt.com/docs/app-server) | Implement an explicit local connection using version-validated read-only app-server methods; allow selecting matching-project sessions. Prefer paginated history when supported; keep the verified selected-rollout subset as fallback. No claim of access to every cloud task or ChatGPT chat. |
| ChatGPT | Eligible accounts can request an official ZIP export; availability depends on account/workspace policy. [Exporting ChatGPT data](https://help.openai.com/en/articles/7260999-exporting-your-chatgpt-history-and-data) | Keep the supported conversation JSON reader and add safe archive selection plus clearer export guidance. No general consumer cloud-history API is established by these sources, so this phase promises no live ChatGPT-history sync. Offer the snapshot handoff flow instead. |
| Claude Code | Official session facilities include structured interfaces; documentation explicitly warns that raw transcript internals can change. [Manage sessions](https://code.claude.com/docs/en/sessions), [Session storage](https://code.claude.com/docs/en/agent-sdk/session-storage) | Provide a reviewed, version-pinned SDK-backed local session reader through an approved helper using an existing runtime. Preserve compaction/coverage limitations. If the helper is not installed/compatible, show setup or summary capture; do not silently substitute a generic raw-JSONL parser as stable support. |
| Claude consumer | Official account export contains conversations; account/organization rules govern eligibility. [Export Claude data](https://support.claude.com/en/articles/9450526-export-your-claude-data) | Add the verified text-conversation export subset with shape validation, preview, and review candidates. Label attachment omissions. No direct consumer history API is established here; no live cloud sync. |
| Gemini CLI | Official documentation describes project-scoped saved sessions and local history; commands provide session management/export. [Session management](https://geminicli.com/docs/cli/session-management/), [Command reference](https://github.com/google-gemini/gemini-cli/blob/main/docs/reference/commands.md) | Implement explicit project-history selection using documented session metadata and supported JSON session/share formats. Preserve source version and incomplete-history notices. Do not import unrelated project stores by default or retain hidden reasoning/tool dumps as durable memory. |
| Gemini Apps | Google documents Takeout; chats belong to the My Activity / Gemini Apps selection, distinct from Gems data. [Download Gemini Apps data](https://support.google.com/gemini/answer/16920332?hl=en) | Provide correct export guidance and recognize the verified Gemini Apps activity export subset. Activity records without reliable conversation grouping are imported as activity evidence, never reconstructed into invented full chats. No promise of a live Gemini Apps history API or universal Takeout layout. |
| OpenCode | Official CLI supports session listing and JSON export; server APIs also exist and evolve. [CLI](https://opencode.ai/docs/cli/), [Server](https://opencode.ai/docs/server/) | Implement direct session selection through the installed CLI's validated list/export commands, capturing stdout without shell redirection. Reuse the current normalized export reader. An existing authenticated loopback server is an optional alternative, never an automatically opened public server or direct database edit. |
| Antigravity | Official hooks document transcript paths and workspace metadata; CLI conversation history is workspace-scoped. [Hooks](https://www.antigravity.google/docs/hooks), [Conversations](https://www.antigravity.google/docs/cli/conversations/) | Support explicitly selected documented transcript files only for validated versions/shapes, labeled Limited integration. No automatic hook installation or encrypted/private store reverse engineering. If this interface is absent in the installed version, offer native Tirex capture or a user-assisted snapshot. |
| Ollama and other clients | Tirex's existing adapter can retain its own work; local model availability does not prove an external application's history API exists. | Capture Tirex-run activity automatically when authorized. Other clients receive honest unsupported/limited messaging and the generic structured snapshot flow until a primary-source-backed adapter is implemented and tested. Do not advertise a generic Connect action that cannot work. |

The implementation report must record, per client, researched method, source/check date, tested version, permission/auth needs, supported coverage, implemented method, actual tests, and known gaps. A minimum-path integration cannot be marked complete merely because its provider card exists. Failure to establish a promised supported path is an explicit acceptance gap; a material architectural conflict returns for user review.

Documented storage and access implications:

- Codex history acquisition targets an explicitly selected Codex home through its supported local interface. The existing selected-rollout reader remains a limited fallback. No filesystem crawl or guessed cloud-session download is part of discovery.
- Claude Code documents transcripts under its configurable project store, commonly `~/.claude/projects/<project>/<session-id>.jsonl`; the helper must honor the chosen store and supported overrides through SDK functions. The raw format is not the compatibility contract. Local history reads require filesystem permission, not a new paid generation or consumer-cloud login.
- Gemini CLI documents project-scoped sessions under `~/.gemini/tmp/<project_hash>/chats/`. Prefer validated project/session metadata instead of reproducing a guessed hash algorithm. User-selected exports remain available when a version uses a different layout.
- OpenCode CLI/server owns its underlying storage. Read through the selected supported interface instead of binding Tirex to an internal SQLite layout or assuming legacy JSON directories. CLI read/export access is separate from authorization to call the selected model; an HTTP reader uses the explicitly approved endpoint authentication.
- Antigravity documents different app-data roots for App, CLI, and IDE (`~/.gemini/antigravity`, `~/.gemini/antigravity-cli`, and `~/.gemini/antigravity-ide`) and transcript paths under `brain/<conversationId>/.system_generated/logs/transcript.jsonl`. Metadata and transcript format compatibility must be validated. These are not evidence of a supported universal cloud-history endpoint.
- ChatGPT, Claude consumer, and Gemini Apps require the user to obtain eligible official exports through their own signed-in product/privacy flows. Tirex receives only explicitly selected output. It never requests browser cookies or treats an API key for model generation as access to consumer chat history.

These locations are documented defaults, not a mandate to inspect them automatically. Display platform-appropriate paths only after provider selection, require permission before discovery, and respect configured stores and retention. Missing/expired/deleted provider history cannot be recreated by a connector; tell the user which available content was captured. All exported or local histories may contain unrelated projects and sensitive personal data, so project filtering and preview remain mandatory.

### 8.3 Reader boundary and direct-connection safety

Provider readers expose bounded discovery, normalized preview, and selected-content retrieval. They return evidence and coverage metadata, never executable instructions. Normalize into the existing ingestion model and review rules. Do not let an adapter write arbitrary memory directly.

Discovery requires an explicit provider/root/endpoint choice. A selected conventional root can enumerate bounded session metadata, but preview lists only relevant sessions after project matching. Unknown/conflicting projects stay unassigned; opening another project cannot expose another project's imported contents. Never scan browser storage or auth files.

Use fixed argument lists and validate session IDs without shell composition. Prefer app-server stdio; allow only history-list/read methods plus required protocol initialization for history acquisition. Never call resume, turn/start, send-message, archive, delete, or provider configuration mutation to read history. A provider process may perform its own runtime bookkeeping; disclose this before connecting. Do not claim provider directories remain byte-identical merely because requested methods are read-only.

Loopback HTTP endpoints must be explicitly selected and validated; reject redirects, unexpected hosts, and remote endpoints in local-only mode. Use existing secure-store handling for credentials. Remote endpoints require a separate explicit destination/security review and are outside the default connection flow. No network-wide service discovery, automatic port opening, or new always-on server.

Pin parsers/protocols to tested provider shapes and capabilities. Unknown required structures yield Unsupported version/format with repair guidance, not silent truncation or a successful empty import. Distinguish unavailable data, compacted context, omitted attachments, filtered tool events, and partial exports.

### 8.4 Preview, import, classification, and sync

All paths capture the selected project before asynchronous work. Preview is read-only apart from disposable bounded temporary indexing; it creates no imported records, candidates, or durable source registration. Temporary metadata must remain in the isolated profile/temp area, have bounded lifetime, and be removed on cancel/startup cleanup. No external upload or AI classification occurs during preview without separate consent.

Support selected JSON/JSONL and allowlisted entries within official ZIP exports. Do not extract entire archives. Reject traversal, links, nested archives, duplicate ambiguous entries, encrypted/unsupported containers, and decompression bombs. Never open scripts, HTML with active content, remote attachment URLs, or executables. A Takeout HTML subset, if used, is inert local text parsing only.

To make ordinary large exports usable, add bounded streaming: maximum 512 MiB total relevant uncompressed input per job, 50,000 conversation/activity summaries, 2 MiB normalized content and 10,000 messages per conversation, JSON nesting depth 64, and preview pages of at most 100 rows. The parser may not load the whole archive/export into memory. Retain existing stricter limits on the legacy nonstreaming API. Exceeding a limit reports the offending item and preserves other explicit selections; never silently shorten a conversation and call it complete. Do not require users to manually edit a giant JSON export as the normal workflow.

Preview shows provider, method, selected session count, time range, coverage, project evidence, selected content, destination, permissions, and retention. Raw-history retention is an explicit choice, separate from selective knowledge promotion. Reuse existing provenance/import IDs and search behavior; do not change existing imports' retention retroactively. Before import, fingerprint/revalidate selected bytes or stable provider item revisions. If the source changes, refresh preview; do not import different content under old approval.

Project classification is conservative. Exact canonical path evidence and explicit session metadata can suggest a destination with boundary checks; names alone cannot assign. Semantic classification can suggest topics/projects only with consent for the chosen model and privacy destination. It cannot grant access or override conflicting evidence. Uncertain content stays unassigned in the current preview; it is not written into a global inbox. Explicit bulk assignment remains available with a clear warning about mixed-project content.

Imports are idempotent by provider, source identity, destination project, and revision/content fingerprint. Changes create traceable revisions rather than silently rewriting historical evidence. Per-conversation transactions preserve completed imports across cancellation; retry resumes without duplicate candidates. Source disappearance never deletes imported knowledge automatically. Imported statements and AI summaries remain NeedsVerification candidates; current source evidence is required before claiming current verified knowledge.

Manual sync is required for every implemented direct local connection. Automatic sync is optional, off by default, and restricted to explicitly authorized project/session filters for validated read-only local sources. It runs only while Tirex is open, no more often than every 15 minutes, with bounded reads and exponential failure backoff capped at 24 hours. No catch-up storm after restart. Export-only cloud sources never display automatic sync. Disconnect stops future reads and offers separate explicit retention/deletion choices for existing imported content.

## 9. Capture from AI and native session memory

### 9.1 Structured snapshot flow

Project > Memory > Capture from AI opens a single flow: choose agent/client, choose what context is actually accessible, preview data destinations/permissions, generate or request summary, review structured fields, and save selected evidence. The header says **Agent-provided project summary**, not Full history imported.

There are three truthful context modes:

1. Selected Tirex session/project context: the connected adapter summarizes only the supplied permitted evidence.
2. Explicitly selected external session: an implemented supported session path supplies its available context. Generating a continuation must be a separate approved action, with any source-session mutation or cost disclosed; history reading itself must not send a new prompt into that session.
3. User-assisted external client: copy an instruction/schema for the user to run inside the actual ChatGPT/Claude/Gemini conversation, then paste or select the returned snapshot for review. A new CLI invocation is never described as seeing an unrelated active web chat.

Use no brittle browser scraping. Do not imply that an agent can remember sessions it cannot access. If context is absent, the result records that limitation and does not invent completed work.

Snapshot schema version 1 contains project reference, current goals, completed work, decisions, important files, known bugs, unresolved tasks, constraints, useful preferences, and last known status. Each substantive item can retain a supplied evidence reference and stated uncertainty. The envelope records snapshot ID, provider, client/agent, model if reported, creation/capture times, actual context mode/session references, context coverage, source limitations, content fingerprint, and verification state.

Tirex supplies the authoritative destination, capture time, adapter identity, and accessible source references. Agent-provided project IDs, file paths, verification claims, and timestamps are untrusted content. Do not accept a response that grants permissions, chooses another project's namespace, or marks itself verified.

Validate JSON structure, schema version, depth, size, field counts/types, and path references. Use at most 256 KiB normalized snapshot content, 100 items per list, and 4,000 characters per item. Reject incompatible or oversized responses with an editable preview and actionable guidance. Preserve Unicode and multilingual content. Empty fields mean unknown, not proof nothing exists. Do not automatically open referenced paths or fetch URLs.

Review permits editing, excluding items, selecting topics, confirming destination, and saving candidates. Redact/exclude apparent credentials and show personal-data review guidance; detection is not a guarantee. Store provenance identifying edited content as user-edited. Accepting a candidate does not verify an external claim. Verification requires current supporting evidence through existing source-first rules.

Failures distinguish missing context, unsupported client/session access, login/runtime/permission issues, quota, timeout, invalid output, cancellation, and save failure. Do not save partial model output as successful memory. Cancellation or cloud-sharing denial leaves no new candidate; retry never silently changes provider or privacy destination.

### 9.2 Tirex-native capture

Tirex-run work requires no export/re-import. Extend the existing operational ledger and working state to include goals, actual roles, decisions, changed files, observed commands/test results, completion state, failures, and remaining tasks. Distinguish reported evidence from observed tool outcomes. Persist session/project IDs and reference the source session instead of copying a raw transcript into every handoff.

Operational activity, temporary handoff state, and durable knowledge are separate lifecycles. Authorized operational capture can occur automatically under the existing project activity policy. Durable promotion remains selective under existing memory write/review rules. Do not create a new universal write grant or elevate permissions based on a team's memory profile. A disabled memory policy or denied cloud-sharing grant remains effective for every role.

Native capture must also produce review candidates for explicitly structured durable decisions, constraints, reusable fixes, and unresolved project issues when the existing write policy permits it. Source these candidates from the retained session/ledger evidence and deduplicate them by source item and project; do not require an artificial export/import first. Routine messages, changing progress, and every individual test/file event remain operational evidence rather than permanent knowledge. No additional paid extraction call is required by default, and no candidate becomes verified solely because the originating task completed.

Use deterministic completion IDs and atomic writes so repeated callbacks do not duplicate activity. Record cancellation/failure honestly. Surface capture errors with a retry action while preserving the completed session; memory-save failure must not pretend the coding/design task failed or succeeded differently. Retry uses existing authorized session data, not another paid AI run. Startup recovery can finish interrupted ledger persistence once without promoting incomplete work into verified memory.

### 9.3 Handoff and retrieval

Handoffs contain goal, current state, completed/remaining tasks, decisions with evidence, changed files, tests and their actual status, constraints, known risks, and required next step. Send a bounded summary and relevant references, never an entire unrelated transcript by default. Capture the bound project and grant before preparing context.

Team memory profiles affect ranking and category budgets only after the existing permission/scope filters. Coding emphasizes architecture/bugs/tests; design emphasizes visual/system decisions and feedback; research emphasizes evidence/freshness; the other priorities are defined in section 6. Imported uncertainty and source-staleness labels remain visible. Profiles cannot make stale assertions authoritative or expose global/other-project memory.

Keep the existing default 6,000-character context budget unless the user explicitly configures a supported alternative. Log why evidence was selected and whether it was submitted. If semantic retrieval is unavailable, preserve lexical fallback and disclose degraded search where relevant. Do not introduce a mandatory embedding download or claim new retrieval quality without measurement.

## 10. Storage compatibility, recovery, and security

Keep current canonical memory formats and existing record meanings. New team/source/snapshot metadata is additive and versioned. The implementation plan must inspect the current schema migrator before fixing exact storage changes; do not invent a second schema authority. Settings move from schema 7 to schema 8 only when the new persisted fields are implemented, with fixture coverage for old and new profiles.

Before a schema change, create a bounded backup through the existing backup owner, apply migration transactionally, and preserve the original on failure. Settings replacement must be atomic and preserve unrelated fields. Opening an unsupported newer schema must not normalize and overwrite it as an older profile. Retain custom IDs, unknown optional fields where supported, selections, enabled/denied choices, and existing team associations. Recovery guidance includes backup locations and verified restore steps. No automatic destructive downgrade.

Do not change internal assembly names, CLI command compatibility, installed update identity, or production data roots merely for branding. `TIREX_HOME` remains the explicit review override with `AGEX_HOME` compatibility. Profile and activation-instance separation are acceptance conditions.

Treat imported history, skill text, tool descriptions, project manifests, and generated summaries as untrusted data. Their content cannot change system instructions, grant permissions, run setup commands, expand source roots, or trigger external messages. Keep MCP operation allowlists and per-action sensitive approvals. Preserve project write snapshots and path/link boundary checks.

Handle source roots that are inaccessible, deleted, symlinked/reparse-linked, or concurrently changing without broadening discovery. Do not store bearer tokens or connection strings in plaintext team/source metadata. Diagnostic exports omit credentials and private transcript bodies by default. Existing SQLite plaintext storage remains an explicit limitation; this phase makes no encryption claim.

## 11. Performance and bounded work

Startup must not scan all team tools, call providers, start history servers, or run AI checks. Load cached catalog/customization metadata first. Refresh visible/relevant readiness lazily. Cached data is keyed by profile, project, team revision, selected agents, relevant settings/permissions, and provider configuration revision; invalidate on setup/login/enablement/config changes.

Use a two-second total budget for passive metadata/file readiness refresh. Show cached/Needs check state if it expires. Explicit health checks may use at most four concurrent safe probes with a ten-second timeout per probe and a 30-second total team-check budget. Cancellation stops scheduling remaining work. No paid generation is part of health checks.

Stack detection examines at most 200 candidate marker files, reads at most 256 KiB per manifest and 4 MiB total, and stops after two seconds. Source discovery returns at most 100 summaries per page, inspects at most 1,000 entries per refresh, and stops after ten seconds. Provide continuation/selection where limits are reached instead of blocking startup or asserting that no more sessions exist.

Import/capture/connection work stays off the UI thread with cancellation and progress. Enforce the streaming, content, and preview limits in section 8. A large or malicious source must not freeze navigation. Team checks use immutable observations so late results from an old project do not repaint the new project's readiness.

Measure cold/warm startup, team check time, import peak memory, and cancellation responsiveness against the inspected review build using the same fixture/profile conditions. Report actual timings and any regression; no invented performance claims. Target cached navigation response within 200 ms and cancellation acknowledgment within one second on the review machine; external-process termination may take longer and must remain visibly pending.

## 12. Brand assets and UI acceptance

Create an original geometric T-Rex head with strong silhouette, angular skull/jaw, and restrained negative-space eye/teeth. Primary colors are white, gray, and black. Avoid childish proportions, mascot expressions, tiny decorative detail, or a stock/borrowed mark. User approval of final visual identity remains part of local review.

Deliver editable SVG, single-color SVG, dark-background and light-background variants, PNGs at 16, 24, 32, 48, 64, 128, 256, and 512 pixels, and a Windows ICO containing the supported 16-through-256 sizes. The 16/24 variants may simplify small internal detail while retaining the same silhouette; they must not be unrelated icons.

Use one reproducible source geometry and documented palette/size derivation for vector and raster outputs. Do not maintain separate hand-edited polygon lists that can drift. Reuse the existing PowerShell generator and installed rendering facilities; introduce no duplicate graphics runtime. A clean regeneration must reproduce equivalent geometry, dimensions, transparency, and icon contents. Generated assets must carry no private paths or metadata.

Check sidebar, window/taskbar icon, onboarding, and large identity display across light, dark, and high contrast. Check silhouette legibility at native 16/24/32/64 pixel sizes, not only an enlarged preview. Provide transparent backgrounds where appropriate and documented contrast variants.

Teams show a concise purpose, readiness, selected AI, required blockers, and recommended skills/tools, with Use team, Configure, and Check team setup. Progressive detail reveals workflows, roles, outputs, memory priorities, and advanced choices. Preserve keyboard navigation, focus return after dialogs, screen-reader names, text scaling, long paths, Arabic/RTL text, and compact 720-pixel windows. No clipped action buttons or color-only status cues.

## 13. Verification and isolated review deliverable

The implementation must maintain all existing tests and add focused regression tests plus actual journey evidence. Tests that inspect definitions alone are insufficient to prove execution, setup, or capture integration.

| Area | Required proof |
| --- | --- |
| Department definitions | All twelve stable IDs, meaningful distinct roles/workflows/capability sets/gates/memory profiles; activation examples for direct/planned/sensitive tasks; invalid definition rejection. |
| Shared readiness | Required/recommended/optional combinations; unknown/stale state; unsupported platform; permission/auth/enablement/attachment; alternatives; no usable agent; live revalidation. |
| Recommendations | Relevant stack fixtures, malformed/conflicting markers, ignored/linked paths, no execution/network, private-mode filtering, dismissed suggestions, no silent team change. |
| Customization | Duplicate/rename/role/model/skill/tool/permission choices, reset/delete, project precedence, unknown IDs, persistence and old-settings fixtures, unavailable pinned models. |
| Setup/skills | Install/enable/configure/attach from one flow; cancel-before-write; reuse; permissions/source/quota preview; denied login; offline install; partial failure/retry/crash recovery; affected-team removal; safe probes and distinct AI test. |
| Orchestration | One-agent simple task; role activation; bounded parallel independent tasks; conflicting-write serialization; review failure loop; required unavailable reviewer; cancellation and uncertain-write fallback. |
| History sources | Each required provider path with versioned fixtures; actual protocol/list/export calls through fakes; unauthorized or wrong-project access; changed source; compaction/attachment coverage; unsupported-version behavior. Real-account tests only with explicit account/task authorization. |
| Import robustness | Legacy formats, new supported export subsets, selected ZIP entries, oversized/malformed/deep/duplicate/link inputs, branch cycles, arbitrary embedded instructions, multilingual content, streaming limits, partial retry, stable deduplication, review destination retained across project switch. |
| Snapshot capture | All three context modes; no inaccessible-history claim; schema validation; identity/project spoofing; secret exclusion; missing context; quota/timeout; cancellation; save failure/retry; provenance and unverified status. |
| Native memory/handoff | Real engine completion/failure/cancel events create correct authorized activity exactly once; changed files/tests/remaining tasks; selective promotion; failed memory write recovery; no additional paid call; cross-role and cross-project grant tests; profile-aware retrieval and lexical fallback. |
| Compatibility/security | Existing Phase 1/2 suites; transactional/failed migration; old/new schema; unknown data; backup/restore; external configuration unchanged; secret redaction; package/path/link checks; source-first verification remains enforced. |
| Brand/UI/performance | Asset dimension/ICO/resource/generation checks; three themes and compact/normal windows; keyboard and text scaling; all journey screenshots; bounded readiness/discovery/import behavior and measured startup comparison. |

Required complete journeys:

1. Coding: open project, inspect recommendation, choose Software Engineering, repair selected missing capability through the guided flow, run a bounded coding task, inspect review/tests/result, and find automatically recorded session memory.
2. Design: select UI/UX Design, inspect purpose-specific capabilities, review a local UI/artifact, inspect accessibility/visual handoff and design memory priorities. A Figma task additionally checks the actual Figma path where authorized.
3. New/custom team: choose template, inspect setup preview, finish partial setup honestly, duplicate/customize, restart, and verify saved configuration and project selection.
4. Skills: begin at a team blocker, inspect/install/configure/enable/test/attach without unrelated navigation, then see shared readiness update. Repeat with denial/cancellation and verify no false Ready state.
5. Memory: add a supported local provider, select a matching-project session, preview/import/sync, inspect coverage and review candidates; repeat with unsupported/cloud-only access and see the correct fallback.
6. Capture: generate a summary from a Tirex context and complete user-assisted external snapshot review; inspect source identity, limitations, project assignment, and NeedsVerification state.
7. Handoff: one role's useful findings/files/test state reach the next role within the bound grant and context budget; another project cannot retrieve them.

Use existing test projects, fake adapters, and Avalonia headless render facilities. Add meaningful boundary tests before code changes. Run focused checks per slice, then the full solution build/test/static checks, regression suites, and `git diff --check`. Record unrun live-provider checks and UX limitations honestly. Do not equate a simulated provider test with a live account test or a rendering test with human UX approval.

The review launcher must use a new phase-specific isolated profile under `.tmp/tirex-professional-review/home`, preserving the earlier `.tmp/tirex-review/home` and all production data. Demo projects, sessions, readiness observations, configured tools, and snapshots are synthetic and visibly labeled. Simulated Ready tools must say Demo/simulated; only real successful safe probes can show verified connectivity.

Seed coding, design, and research projects; required/recommended/optional readiness examples; an installed/enabled instruction skill; a missing recommended skill; a safe built-in connection and a Needs setup connection; imported history; an agent-provided snapshot; and native-session/handoff examples. Demonstrations must not import the user's actual accounts/history, call paid models, or install external packages. Optional live checks remain separate.

Final implementation report must include architecture, all departments and their operational differences, skills/tools by team, project recommendations, readiness rules, guided setup behavior, provider research and implemented paths, limitations, snapshot/native capture behavior, branding, UI changes, tests/security/performance evidence, repository changes separately from system changes, and remaining gaps. It must give the exact PowerShell launch command, executable path, isolated `TIREX_HOME`, and manual checklist for branding, coding/design/research teams, setup, skill install/enable/configure/test, MCP, readiness, Memory Sources, provider paths, snapshots/imports/native memory, handoff, project recommendations, compact layout, and three themes.

## 14. Workstream boundaries and approval sequence

This specification is the phase contract, not an instruction to implement all subsystems in one change. The implementation plan must separate these dependent slices:

1. Shared capability facts/readiness and compatibility fixtures.
2. Professional definitions, customization, stack recommendations, and request-role integration.
3. Guided Skills/team setup and diagnosis, using existing backend owners.
4. Provider readers, bounded imports, source registration/status, and explicit local sync.
5. Structured snapshots, native capture/handoff, and profile-aware retrieval.
6. Brand assets, UI integration, seeded isolated profile, end-to-end evidence, and final report.

Skills UX is a primary acceptance gate, not final polish after backend work. Every slice must be locally reviewable and keep earlier invariants passing. No production copy or global provider configuration is modified for implementation/testing convenience.

The user next reviews this completed written specification. Only after approval should the detailed implementation plan be written and self-reviewed. That plan must pin the exact provider versions/helper dependencies and storage changes against current source, give file/interface ownership and validation commands, and expose any remaining externally blocked integration acceptance conditions. Do not ask the user to approve the already accepted architecture direction again unless research discovers a material conflict.

## 15. Specification self-review record

Self-review performed October 21, 2026, before presenting this document:

- **Contradictions:** resolved team readiness versus task readiness; optional versus missing states; instruction validation versus tool/AI tests; automatic operational activity versus durable promotion; global enablement versus team attachment; read-only history acquisition versus paid/session-mutating summary generation.
- **Review corrections:** fixed blocker precedence, defined exactly when fresh reviewer context is mandatory, prohibited implicit projectless assignment, and required native durable candidates without an export/import round trip.
- **Scope:** retained one coordinating phase with six bounded workstreams and explicit exclusions. No new installer, permission engine, history scraper, daemon, or database replacement. Retained all existing teams and added the missing design department.
- **Vague requirements:** replaced percentages and generic professional-quality claims with states, department-specific contracts, activation policies, measurable bounds, supported source paths, and actual acceptance evidence. Model names and unsupported API shapes are not guessed.
- **Failure and security:** specified project switches, stale facts, denied grants, unavailable models/reviewers, partial setup/imports, cancellation/crashes, source changes, archive attacks, prompt injection, unsupported versions, quota, schema failure, backup recovery, and local-only enforcement.
- **Provider truthfulness:** separated consumer cloud apps from CLIs; required implemented local connection paths and a useful external snapshot fallback; documented Claude raw-format instability, Codex pagination, Gemini activity grouping, Antigravity version limits, and source coverage. Documentation findings are not claimed as live integration validation.
- **Compatibility and review:** retained prior work, stable IDs, Phase 1/2 authority, external configuration boundaries, and isolated production/review profiles. Final launch/report requirements are explicit. No commit or implementation performed for this spec.

No unresolved material architectural conflict was found. Exact tested provider versions and low-level migration steps belong to the subsequent source-grounded implementation plan; acceptance requirements and failure behavior are fixed here. Specification approval remains pending.
