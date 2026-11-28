# AGEX Memory Phase 2 Implementation Plan

> **For agentic workers:** Execute with superpowers:executing-plans. User explicitly authorizes direct execution without another review gate. Use focused helpers only for independent bounded files and final security review. Do not commit.

**Goal:** Deliver optional local semantic retrieval, code evidence, improved ingestion and explainable shared context without replacing Phase 1.

**Architecture:** Extend the existing SQLite store with schema 2 and rebuildable indexes. Keep grants and source-first verification authoritative. Local inference is optional and isolated behind a provider contract.

**Tech Stack:** .NET 10, SQLite, optional ONNX Runtime, Roslyn, native Avalonia.

**Spec:** ../specs/2026-10-20-agex-memory-phase2-design.md

## Global Constraints

- Preserve all pre-existing uncommitted work and existing IDs, sources and data.
- No commit, push, publish, release, global configuration/credential changes or extra runtime stacks.
- Apply project/global/import/code authorization before candidate scoring.
- Keep FTS fallback, current source authority, cancellation and bounded work.
- Model, importer and benchmark claims require actual evidence.
- Use existing checkout: copying only committed state to a worktree would omit Phase 1.

## Review Focus

- Migration/restore racing an ordinary writer must not replace current data without coordination.
- Deleted/superseded source vectors must not survive canonical access checks.
- Equal timestamps with changed source bytes must invalidate code metadata.
- Imported instructions/metadata must never acquire write/global authority.
- Missing model, native loader failure and corrupt vectors must preserve ordinary requests.

## Task 1: Schema 2 and lifecycle

Files: MemoryStore.cs, MemoryCoordination.cs, new MemorySchema.cs; MemoryPhase2Tests.cs.

- [ ] Write migration preservation/future version/failed restore tests; run and observe failures.
- [ ] Add schema-1 validation and transactional migration to schema 2. Tables: semantic_vectors, semantic_generations, code_index, knowledge_candidates, memory_jobs, import_revisions.
- [ ] Integrate invalidation/deletion/rebuild and validated schema-1 restore staging. Coordinate maintenance and writers.
- [ ] Run focused migration and Phase 1 storage/backup tests.

## Task 2: Optional local inference and evaluation

Files: new MemoryEmbeddings.cs, OnnxMemoryEmbedding.cs; project references; fixtures and evaluation command.

Interfaces: ILocalEmbeddingProvider exposes Profile, readiness and EmbedAsync(text, query, token). MemoryStore.EmbeddingProvider is optional. Model bundle manifest versions all artifacts/preprocessing.

- [ ] Test vector validation/model mismatch/missing bundle/cancellation; observe failures.
- [ ] Implement local tokenizer/runtime, manifest integrity, bounded inference and disposal, without network calls in product inference.
- [ ] Evaluate both approved model candidates on frozen 96-query corpus with 32 tuning/64 held-out queries; compare reference tokenizer outputs, quality, memory and size.
- [ ] Choose only a passing measured candidate; retain honest gaps for unavailable platforms.

## Task 3: Retrieval and advisory intelligence

Files: new MemorySemantic.cs, MemoryIntelligence.cs; MemoryStore.cs; tests.

Interfaces: SearchAdvancedAsync(grant, query, mode, limit, token) returns requested/effective mode, hits, fallback and coverage. RebuildSemanticAsync accepts grant/progress/token.

- [ ] Test project/global/import isolation with fake vectors, supersession, normalization and fallback; observe failures.
- [ ] Add hash/profile-checked vectors, resumable generation rebuild, bounded scoped cosine ranking and rank fusion (constant 60).
- [ ] Add advisory duplicate/conflict candidates and conservative classification with explicit scope/evidence/abstention.
- [ ] Run focused retrieval tests and actual multilingual evaluation.

## Task 4: Code evidence

Files: new MemoryCodeIndex.cs and MemoryCodeIndexTests.cs; Roslyn dependency; grants/models.

Interfaces: MemoryCodeIndex.IndexAsync(grant, root, ignores, progress, token), Search(grant, root, query, limit). code_index stores project/path/hash/body with composite primary key.

- [ ] Test incremental reuse, hash changes, ignores/links, cancellation, isolation and stale search; observe failures.
- [ ] Parse C# syntax without MSBuild/source execution. Store exact declarations/ranges and syntax-derived relationships. Use registered project root and explicit ReadCode grant.
- [ ] Run focused tests; integrate targeted code metadata into context and graph.

## Task 5: Reliable imports and candidate review

Files: MemoryIngestion.cs; new MemoryHistoryImporters.cs; importer/candidate tests.

- [ ] Verify provider formats against primary sources; test representative exported fixtures and malformed/repeated inputs.
- [ ] Implement only bounded reliable formats. Add asynchronous streaming path, cancellation/progress and revision reporting.
- [ ] Implement source-linked heuristic candidates and explicit accept/reject review; accepted candidates remain unverified/import-restricted.
- [ ] Test deletion, prompt injection, branch metadata and interrupted resume.

## Task 6: Context and MCP

Files: MemoryModels.cs, MemoryCoordination.cs, MemoryTools.cs, MemoryMcpServer.cs, RequestEngine.Memory.cs, MemoryCommand.cs, settings.

- [ ] Test exact budgets (500/2800/900/1100/700), old JSON compatibility, fallback and fixed grants.
- [ ] Add intent-aware context, category manifest, actual-submission distinction and nullable measured ledger fields.
- [ ] Extend existing MCP/CLI with modes, code and candidates under explicit grants; retain unknown/client-reported identity labels.
- [ ] Run subprocess/integration/isolation tests. Validate manual client configuration examples against current documentation.

## Task 7: Native UI

Files: MemoryPage.cs, RoomPage.cs; desktop tests.

- [ ] Add modes/fallback, code indexing/progress, candidate review, source support labels, evidence sections and graph filters.
- [ ] Preserve captured project grants during asynchronous operations and bounded results.
- [ ] Render/test narrow/wide themes and Arabic content; visually inspect changed screens.

## Task 8: Benchmarks, review and local review build

Files: benchmark/evaluation runner and fixtures; reports; scripts/launch-memory-phase2.ps1; docs/MEMORY.md.

- [ ] Measure 10k/50k/100k lexical/vector/hybrid retrieval, inference separately, indexing/database/memory, fixed seed and correctness.
- [ ] Run paired actual-agent rediscovery when environment allows; otherwise deliver reproducible harness and document unproven savings.
- [ ] Independently review migration/isolation/import/MCP/concurrency; fix consequential issues with regression tests.
- [ ] Run full build/analyzers/tests/audit/whitespace checks. Preserve exact evidence and remaining gaps.
- [ ] Build isolated runnable local desktop/CLI with separate AGEX_HOME, demo fixture and exact manual acceptance instructions; never replace installed AGEX.
- [ ] Produce final delivery report and suggested manual commit message only.

## Execution ledger

- Plan self-review: all spec slices map to tasks; no additional approval gate. User's direct execution and no-commit instructions override skill defaults.
- Baseline from previous stage: 322 tests passed, build/analyzers/audit clean. Repeat after implementation.
- Storage, provider abstraction, hybrid retrieval, C# indexing, Context V2, MCP and native UI paths are implemented and integrated. See `reports/agex-memory-phase2-delivery.md` for delivered versus partial scope; unchecked roadmap items above must not be interpreted as completed claims.
- Real model evaluation completed for both pinned candidates. MiniLM is the experimental review choice. Equal fusion exposed keyword domination; a red regression and tuning-only rank replay led to fixed lexical .05 / semantic 1 weights. Final real inference/scale measurements are in `reports/agex-model-minilm.json`. Reused held-out results remain diagnostic, not fresh independent acceptance evidence.
- Independent review findings drove red/green fixes for stale lexical replay, imported-provenance laundering, revised-import silence, deletion/index races, backup canonical validation, native-error fallback and current Git privacy policy.
- Ruling: explicitly reject changed re-imports instead of implementing full revision/branch management now. This preserves canonical evidence and reports the gap, without silently inventing integration completeness.
- Ruling: keep encryption and routing unchanged after evaluation; cross-platform native crypto packaging and meaningful routing evidence are not proven.
- Ruling: use the existing checkout and an isolated ignored `AGEX_HOME` for review. A clean Git worktree would omit Phase 1; copying production data would risk accidental schema upgrade. Desktop activation pipes now respect the same test-profile boundary.
- Rediscovery: one real read-only CLI probe could not inspect source because child execution policy blocked reads. Six paired task rubrics and a bounded runnable harness are delivered; no savings are claimed and no policy is weakened.
- Remaining specification gaps: native macOS/Linux packaging/runtime checks, independent tokenizer parity, long-text semantic chunks, semantic import/code vectors, revision-selection UX, complete search/classification/budget controls, advanced progressive graph, live grant-revocation scheduling and valid paired rediscovery evidence. These are reported as partial rather than hidden.
- No commit, push, publish, release, installed-binary replacement, credential/global configuration change or new runtime stack was performed.
- Final proof: 407 core + 3 desktop = 410 tests passed; zero analyzer/build warnings/errors; dependency audit and tracked/untracked whitespace checks clean. Isolated launcher and harness prompt preparation executed. Native screenshots inspected. Partial scope remains explicit in the delivery report.
