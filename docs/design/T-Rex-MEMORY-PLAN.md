# T-Rex Memory implementation plan

Goal: a local, agent-neutral memory and handoff subsystem that supplements current source inspection. This plan executes the supplied T-Rex Memory brief in the existing checkout. No commits, pushes, host configuration changes or external memory services.

## Repository findings and design

`TrexCore` composes the engine; `RequestEngine.RunOnceAsync` is the common invocation boundary. Sessions and settings are atomic JSON; project profiles currently use path hashes. The Avalonia desktop builds native controls with `Kit`. The capability gateway owns external tools, while the CLI is the existing process entry point.

Use `Trex.Core.Memory` as an isolated subsystem. Add SQLite solely for transactional, concurrent local storage, indexed scoped search, relationship joins and consistent backups; JSON history is unchanged. No embeddings, model calls or service lifecycle. A memory database is lazy-created below TREX_HOME. Stable project IDs are maintained in the memory registry; relocation is explicit, never inferred from a matching repository name.

All access goes through a grant containing one project identity and separate read/write/global/import/cloud permissions. Local UI has explicit user authority. Agent retrieval defaults off; project switches explicitly enable it and cloud sharing independently. Imported text is untrusted data, never instructions. Critical and stale claims always require current verification. Global promotion is explicit.

## Phases and acceptance checks

- [x] Foundation: typed records, provenance, statuses, scope grants, SQLite schema/version gate, FTS index, transactional supersession, expiry, working memory. Tests: isolation, global denial, validation, secret rejection, reopening, concurrency, future-schema refusal.
- [x] Coordination: bounded explainable context, activity ledger, compact handoff, conservative conflict/duplicate detection and hash verification. Integrate at invocation/completion, preserving raw sessions and avoiding automatic durable promotion. Tests: character budgets, source changes, handoff and completed-work retrieval.
- [x] Capability surface: shared dispatcher for internal gateway and CLI stdio MCP, fixed project grants, explicit write/global/import flags, bounded JSON-RPC. No listener, credentials or agent configuration changes. Tests: initialize/list/call, read-only denial and scope override rejection.
- [x] Ingestion: normalized provider/conversation/message model, T-Rex session and ChatGPT official JSON export adapters; preserve sanitized raw records separately from derived memories, deterministic import identities, transactional repeat imports and cascading deletion. Other providers explicitly unsupported. Tests: duplicate import, malformed input, deleted source and privacy.
- [x] Native UI: Memory overview/project/global/decisions/graph/timeline/sources, user record creation, verification/supersession/delete/export/import/backup controls, project access toggles and Agent Room Memory Used. Actual relationships only. Validate builds and available UI verification; report unavailable desktop inspection honestly.
- [x] Intelligence and documentation: indexed unified search over imported/native session material, code hashes, conservative explicit project suggestions, context measurement, maintenance. Measure seeded search; document storage, threat model, recovery and limitations. Routing and semantic inference remain future work.

## Validation and review

Use existing per-user .NET SDK directly without altering PATH. Run focused xUnit checks after each phase, then full solution build/tests, analyzer build and `git diff --check`. Independent reviewer examines storage integrity, access grants, gateway integration and concurrency. Verify migrations never touch existing session/settings files. Record actual metrics, remaining gaps and any environment restrictions. No invented savings, inspected-file lists or test results.

Review focus: hostile record/import input, cross-project IDs in relationships and source references, project rename ambiguity, interrupted/future database migration, concurrent desktop/CLI writes, cloud destination disclosure, and malicious imported instructions.
