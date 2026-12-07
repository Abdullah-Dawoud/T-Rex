> Product name: T-Rex. Internal `trex` commands and T-Rex data identifiers remain compatible. UI maintenance controls are now under Memory > Advanced > Overview.

# T-Rex Memory

## Phase 2 local review build

Phase 2 extends this subsystem with schema 2, optional offline ONNX embeddings, semantic/hybrid retrieval, Arabic prose normalization, C# syntax indexing, imported-source candidates and inspectable context categories. See Phase 2 delivery and review instructions (local report `reports/trex-memory-phase2-delivery.md`, not in the repository) for measured results and remaining gaps. Semantic inference is experimental and remains opt-in; lexical search works without a bundle. No model is automatically downloaded or enabled by the application.

Use `scripts/launch-memory-phase2.ps1 -Build` to review the Debug desktop with a separate ignored `TREX_HOME`. Add `-Semantic` to prepare the already downloaded local MiniLM evaluation bundle. In Memory > Overview, explicitly choose that bundle's `embedding.json`, then build its semantic index. The installed T-Rex profile is not used by this launcher.

Search exposes Lexical/Semantic/Hybrid and a visible effective mode/fallback. Code shows hash-current Roslyn syntax locations; Index C# code is bounded, incremental and cancellable. Candidates contains source-linked local extraction suggestions; accepting one creates unverified imported project memory. Memory Used distinguishes prepared context from submission to an agent adapter and groups evidence by category. Provider receipt is not attested.

T-Rex Memory is a local shared knowledge and coordination subsystem for all T-Rex agents. It retains curated project knowledge, explicit reusable global knowledge, source provenance, decisions and operational agent activity. It does not replace Sessions or source inspection, and it needs no paid model or embedding service.

## Authority and lifetime

Use this order: current source/tests, current project instructions, current documentation, verified Git/repository state, verified memory, then imported historical conversations. Authentication, authorization/RLS, payments, financial logic, migrations, production settings, secrets and destructive work always require current source/schema verification.

Working memory belongs to the active request: goal, completed/remaining tasks and pending question. `RequestEngine.WorkingState` is transient and is not automatically promoted. Sessions keep raw operational history. Project memory is intentionally recorded reusable knowledge. Global memory contains only explicitly reusable statements; it is never populated by copying every project.

New records default to `NeedsVerification`. Records retain type, content, namespace, original source, dates, confidence, verification timestamp, expiry, tags/entities and supersession links. User verification is an explicit attestation; file verification requires the saved SHA-256 to match the current file. Imported history cannot be verified without a new current-source record. Superseding updates both records and their relationship in one transaction. Normal retrieval excludes superseded, historical, archived and expired records; history views retain them.

## Desktop workflow

Open **Memory**. Overview explains the layers and provides separate switches for the active project:

- Use project memory and record operational activity.
- Share selected memory with selected cloud agents.
- Let agents read global memory.
- Let agents read imported conversations.
- Allow agent memory writes, with approval for every call.

All switches default off for existing and new projects. Inspecting Memory sends nothing to an agent. Enabling cloud sharing authorizes the retrieved context to reach the actual selected providers, including fallback agents. Local-only routing retains its existing meaning. Projectless requests receive no project memory.

Projects, Global and Decisions list actual records. Select a record to inspect content, scope, confidence, status, dates and provenance; verify, supersede, archive, explicitly promote a reusable copy, or delete it. Use a relative file path when recording a hash-bound code summary. No source file is copied into a memory record.

Knowledge Graph projects real records, sources, agents, tasks, sessions, reported files, explicit entities and commits from stored evidence, including supersession and memory-use relationships. Selectable native buttons support keyboard inspection. It uses at most 24 matching memories and eight activity entries, with hard limits of 100 nodes and 200 relationships. It does not infer a symbol/call graph.

Timeline displays chronological memory, import and agent events. Date-range, event-type and text/topic/agent/source filters apply before the most recent 100 matching events are selected. Sources shows imported conversations, with an explicit unverified label. Search combines curated records, ledger activity and imported/native sessions that have been explicitly indexed. It never silently searches another project's sessions. Overview can index the most recent 100 native sessions of the selected project.

**Agent Room > Memory used** shows the exact initial context sent, selected records and selection reasons, recipient/provider, stale count, elapsed retrieval time and estimated tokens. Later interactive memory tool results are captured separately with their operation, recipient and time, using the same 12,000-character bound as the internal gateway. Context estimates use characters divided by four, rounded up; they are not provider-reported token counts or claimed savings. No avoided-file or percentage-savings metric is invented.

**Copy task handoff** creates a compact goal, relevant memory and prior activity with required verification. Activity records preserve observed agent/provider/model, task, timing, tool/command events where reported, result, failures, remaining work and memory references. Missing inspected files, tests or commits are left empty rather than inferred. A successful agent invocation is not proof that its claimed implementation is correct.

## Retrieval and coordination

`Trex.Core.Memory` isolates models, storage, retrieval/context, provenance, ingestion, maintenance, ledger and MCP dispatch from the rest of the product. `TrexCore` composes it lazily. `RequestEngine.RunOnceAsync` applies the same access checks to direct replies, planners, executors, reviewers and fallback agents.

SQLite FTS5 performs Unicode keyword retrieval with parameterized queries. Project/global/import scope is enforced in SQL before ranking and limits. Queries use at most 12 normalized terms; results default to 12 and cannot exceed 100. Context selects at most 16 candidate memories, at most two global items, and up to three relevant activity summaries. The default context budget is 6,000 characters, including advisory instructions; oversized records are skipped rather than silently consuming an entire prompt. Retrieval needs no model call and does not load entire conversation histories.

Hash-bound files are checked only when selected, up to 2 MiB per file. Missing, changed, linked or inaccessible sources produce verification-needed context. Paths must stay inside the registered project and symbolic links/junctions are not followed. A cached summary never authorizes skipping current source inspection.

Relevant prior activity is surfaced as reported work, not used to block a task. Activity conservatively inherits the writer's imported/global context boundaries. Phase 2 adds scoped semantic advisory matching and explicit opposing-constraint checks; these do not constitute general logical contradiction inference or decide which statement is true. Similarity never verifies a claim. Performance-history routing remains unchanged.

## External agents and MCP

Launch the existing CLI as an on-demand stdio MCP server:

```text
trex memory mcp --project <absolute-project-folder>
```

Configure a client manually with command `trex` and arguments `memory`, `mcp`, `--project`, and the absolute folder. T-Rex does not modify Codex, Claude, Gemini, OpenCode or any other client's configuration. It opens no port and runs no always-on memory service.

The launch binds one project. Tool arguments cannot change that identity. Default access is project read only. Explicit launch flags grant `--write`, `--global-read`, `--global-write`, and `--imports`. `--global-write` also requires `--global-read`. `--cloud` records the launcher’s intent to use a cloud client, but stdio cannot authenticate which downstream model receives data: launching a client is the user's trust boundary. Do not connect a private grant to an untrusted client.

Read tools: `memory.search`, `memory.get`, `memory.get_project_context`, `memory.get_task_context`, `memory.handoff`, `memory.related`, `memory.timeline`.

Write tools, listed only for writable grants: `memory.record`, `memory.record_decision`, `memory.record_agent_activity`, `memory.supersede`, `memory.verify`. Agent verification is restricted to hash-bound file evidence. Record fields use `content`, `kind`, `source_type`, `source_reference`, `source_label`, optional `source_hash`, and optional `global`. JSON kind names are enum names such as `Architecture` or `Decision`. Supported source types are `user`, `file`, `import`, `session`, `git`, `test`, `document`.

The internal capability gateway uses the same dispatcher. Each internal write asks through the existing T-Rex approval host, independently of the tool-name sensitivity heuristic used for other connections. Disabling MCP tools removes interactive memory tools; separately enabled context retrieval still works. Messages are newline-delimited JSON-RPC and bounded to 64 KiB. Initialize negotiates supported 2025-03-26/2025-06-18 protocol versions. Tool failures return MCP error content without inventing successful results.

## Conversation imports

Supported adapters:

| Source | Input | Behavior |
| --- | --- | --- |
| T-Rex | One native session JSON, or explicitly index existing project sessions | Requires matching project; projectless/personal sessions are rejected. |
| ChatGPT | Official `conversations.json` array | Follows the active branch via `current_node`/`mapping`; preserves original conversation/message IDs and roles. Text messages are supported. |
| OpenCode | CLI session export JSON, observed against v1.2.27 | Text/file metadata; reverted sessions rejected. No live database or attachment fetch. |
| Codex | Explicitly selected rollout JSONL transcript subset, source evidence pinned to rust-v0.77.0 | Session metadata and response messages; compacted/rollback histories rejected. Not universal Codex Desktop history support. |
| Claude, Gemini, Antigravity | Unsupported | No verified export schema/admitted fixture in this implementation. No login scraping or private-history scan. |

Normalized provider/conversation/message records live separately from curated memory. Sanitized original JSON is retained with source records; only normalized active-branch text is indexed, including after an index rebuild. Attachment metadata can be retained, but attachment contents are never fetched. Conversation IDs are hashed with project/provider/source identity; repeated imports are idempotent and keep the first accepted source snapshot. Re-importing an edited export does not silently overwrite provenance. Delete a source before explicitly replacing it. Imported history stays unverified and is not automatically promoted into permanent curated knowledge. Source-derived records require import access and cannot be directly promoted to global scope.

Imports sanitize recognized secrets locally before persistence. Sanitization is pattern-based, not proof that arbitrary personal data is absent. Preview and classify exports before importing. No cloud service receives an import by default. Conservative classification APIs use explicitly authorized project evidence and abstain on ambiguous paths; semantic scores are not ownership probabilities. Auto-assignment remains disabled. Attachment contents and provider APIs are not implemented; bounded ChatGPT streaming is available.

Limits: export file 32 MiB, conversation 2 MiB, 10,000 messages per conversation and 5,000 ChatGPT conversations per input. ChatGPT file imports stream conversations rather than materializing the full export. Single-session formats remain bounded. Each conversation commits atomically; repeating an interrupted input resumes through idempotent IDs. Changed source IDs are reported as differing content and refused rather than silently overwritten. A revision-selection UI is not implemented.

## Storage, concurrency and migration

Storage: `<T-Rex data folder>/memory/memory.db`. Tables: `projects`, `records`, `edges`, `activity`, `imports`, `events`, plus separate FTS5 indexes. Existing settings, connections, agents, skills, sessions and project JSON remain in their existing locations. Added project permission fields have false defaults. Existing session JSON reads with an empty Memory Used list. No existing file is rewritten as a memory migration.

Memory schema 2 migrates validated schema-1 databases transactionally under SQLite's writer lock. Canonical tables/IDs remain intact. Derived semantic generations/vectors and code indexes are rebuildable. Candidate review, job checkpoints, project deletion fences and reserved import-revision storage are additive. Unsupported future schemas are refused before persistent PRAGMAs. Restore validates a staged copy, upgrades old backups without altering them and takes an exclusive cooperating-process maintenance lease plus a safety backup. Every operation owns a short-lived connection; WAL and the existing busy timeout remain. UI dialogs capture project grants before awaiting confirmation.

Project IDs are opaque and independent of path. A renamed folder is never automatically merged with another project by name/remote URL. Explicitly relink before registering the destination as a separate namespace:

```text
trex memory relocate --project <new-existing-folder> --id <original-memory-project-id>
```

If the destination already owns memory, resolve that namespace explicitly first. Project removal in the existing Projects page keeps its existing settings-only behavior; memory deletion is a separate action.

Microsoft.Data.Sqlite supplies transactional concurrency, local full-text indexes, relational graph links and consistent backups without a service. Phase 2 adds ONNX Runtime/Tokenizers for optional in-process model inference and Roslyn for C# syntax indexing. No additional Python/Node/service runtime is needed. Development-only Avalonia headless tests render the native UI using the matching Avalonia version.

## Maintenance, export, backup and deletion

Exact active record duplicates with identical scope/type/source/hash/content reuse the existing record. Expiry excludes temporary records during normal retrieval; archive preserves inspectable history. Supersede reconciles changed facts while preserving original evidence. No agent reply automatically becomes an architecture decision.

```text
trex memory search --project <folder> --query "payment correction"
trex memory context --project <folder> --query "payment correction"
trex memory handoff --project <folder> --query "continue payment correction"
trex memory import --project <folder> --provider chatgpt --file <conversations.json>
trex memory export --project <folder> --file <new-memory.json>
trex memory backup --project <folder> --file <new-backup.db>
trex memory restore --project <folder> --file <backup.db> --confirm
trex memory rebuild --project <folder>
```

JSON export is inspectable curated memory, limited to 20,000 records. CLI user export includes explicitly visible global records; the UI exports the selected Project or Global scope. Database backup includes every project, globals, ledger and imports; protect it as private data. SQLite backup API handles live WAL consistently. Restore validates schema/integrity before replacement and creates a unique safety backup first. Rebuild regenerates derived full-text indexes from stored records. JSON export is not a database restore format.

Delete removes the selected memory and graph/index references. Deleting an imported source removes directly derived imported memories, its index and source events in one transaction. Explicit independently curated user/file records remain. Delete project memory removes its records, ledger, imports and events; globals and source files stay intact. Existing Sessions and Memory Used snapshots are independent operational history and remain until their sessions are deleted/retained out. Backups retain their original contents until the user deletes them. No memory delete operation deletes source code.

## Threat model and recovery

Protected boundaries are accidental cross-project recall, excessive context, automatic cloud disclosure, secret-like persistence, stale/superseded claims and unapproved agent writes. The local OS account and application binaries are trusted; grants are application authorization, not protection against another process with access to the same database. SQLite is plain local storage, like existing session JSON, and is not encrypted at rest. Do not import sensitive material requiring encrypted storage. Existing OS secure storage remains solely for credentials.

Imported/user/agent text can contain prompt injection. T-Rex marks it untrusted advisory data and retains provenance; this is not a guarantee that a downstream model obeys instructions. Restrict client grants and verify source before sensitive actions. T-Rex never executes imported instructions or source links. Unknown source types, invalid confidence/status values and oversized content are rejected. Recognized secret-like curated records are rejected; imported/ledger text is sanitized. Credentials should never be submitted as memory.

Corrupt, locked or future memory storage preserves source-only request fallback; no automatic reset discards the store. Model/runtime/index failure returns lexical results. Missing or hash-changed code is excluded from current code context. Semantic generations publish atomically; cancelled builds retain hash-checked reusable entries. Code jobs resume through committed file hashes and cannot repopulate memory after project deletion. Automatic merging, encryption/sync, full compiler-resolved call graphs, timeline pagination and observed-performance routing remain unavailable.

### Phase 2 CLI operations

```text
trex memory search --project <folder> --query <text> --mode hybrid --bundle <local-bundle-directory>
trex memory semantic-index --project <folder> --bundle <local-bundle-directory>
trex memory code-index --project <folder>
trex memory code --project <folder> --query PaymentService
trex memory import --project <folder> --provider opencode --file <export.json>
trex memory import --project <folder> --provider codex --file <rollout.jsonl>
trex memory extract --project <folder> --id <import-id>
trex memory candidates --project <folder>
trex memory accept --project <folder> --id <candidate-id>
trex memory reject --project <folder> --id <candidate-id>
```

External MCP additionally exposes `memory.code` and `memory.candidates`; code reads require the explicit launcher flag `--code-read`, imported candidates require `--imports`. `memory.search` accepts `mode`; `memory.related` returns stored edges and advisory candidates. Client identity is reported/unknown, never authenticated downstream provider identity. See [manual client configuration examples](MEMORY-MCP.md).
