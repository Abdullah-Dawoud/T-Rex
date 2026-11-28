# Local review storage

Review builds use two reusable repository-local output slots:

- `.tmp/trex-reliability-build`: the current application review.
- `.tmp/trex-ownership-build`: shared regression output, with separate intermediates per project.

`Directory.Build.targets` reserves 1 GiB before repository builds on Windows. For review builds it also checks the complete output path and rejects accidental new output roots. A deliberate isolated experiment requires `-p:TrexAllowAdditionalReviewOutput=true`; review its artifacts for cleanup afterward. On the Windows x64 SDK, local review output copies only Windows x64 runtime assets and omits native PDBs. Normal release builds and other host/RID combinations retain their existing asset selection. Existing outputs are reused rather than copied into a new phase directory.

The current launcher blocks rebuilding an output that is running or cannot be verified idle. It does not close applications. Existing stale files in a retained output are not silently removed by the runtime filter.

## Audit and approve

From the repository, using Windows PowerShell 5.1 or PowerShell 7:

```powershell
& ./scripts/Manage-TrexStorage.ps1 -DryRun -HashDuplicates
```

The default is also a dry run. It writes an inventory, process snapshot and precise proposed-deletion manifest under `reports/`; it deletes no artifacts. It reuses the existing bundled Python runtime and installs nothing. Process inspection must succeed before cleanup; restricted agent sandboxes may require separately authorized access to read process/module metadata.

Inspect `reports/trex-storage-inventory.deletions.json`, including every selected root, its reason, byte counts, recoverability and exact file fingerprints. Only after approving those removals:

```powershell
$manifest = './reports/trex-storage-inventory.deletions.json'
$approvedHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
& ./scripts/Manage-TrexStorage.ps1 -Cleanup -Manifest $manifest -ApprovedManifestSha256 $approvedHash
```

The hash binds the operation to the reviewed manifest. Computing a hash is not a substitute for reviewing its scope. Cleanup refreshes process/module usage, rescans eligibility, rejects changed or newly added files, and obtains exclusive handles before deleting a selected root's files. An in-use or unverifiable root is retained. There is no recursive whole-`.tmp` removal and no force option that overrides data protection.

`-KeepBuilds` defaults to 2 and accepts 2 through 10. Current/test slots, active process references and aliases of loaded file identities are always protected. Source, profiles, projects, databases, credentials, user logs, model data, screenshots and unclassified content are not automatically expired. Retained ambiguous folders require a separate review of specific binary subfolders; approving a manifest cannot bypass these classification rules.

No scheduler or background cleanup service is installed. The build guard prevents ordinary phase-by-phase output growth; explicit cleanup remains a reviewed operation. Keep summaries, logs and screenshots instead of retaining complete obsolete binary trees.

## Allocation semantics

The tool requires NTFS. It reads volume/file identities, link counts and allocation through Windows handles. Compressed and sparse files use compression information. Logical size counts each path; referenced allocation counts each physical identity once within that directory. Directory figures overlap when hard links cross directories and must not be added together.

Proposed reclaim counts data only when every hard link to an identity is selected. During deletion, released allocation is credited only on the last link. Directory/MFT metadata is excluded. The before/after volume-free measurement also includes filesystem metadata and concurrent disk activity, so it is reported separately from file allocation.

Large duplicate-file discovery hashes separate identities of equal length at least 1 MiB; database and model data are excluded. This diagnostic is not an exhaustive comparison of small files. Equal contents alone never authorize deletion.

## Runtime persistence reserve

T-Rex checks history and project storage before preparing a desktop request and again before provider dispatch. At least 256 MiB must be available. Unknown storage availability blocks dispatch with repair guidance. An initial history-save failure also blocks provider work while preserving the request in memory.

JSON state uses unique temporary names, bounded in-process write locks, flushed same-directory writes and atomic replacement. Failed writes preserve the previous file and remove partial temporary files where possible. Session-save failures remain visible and retryable; a free-space preflight cannot guarantee that space remains available throughout a task.

Runtime changes take effect after an ordinary rebuild/restart. A running review is deliberately preserved. Close it normally as its owner before rebuilding; do not terminate it through cleanup tooling.

## Regression checks

```powershell
& ./scripts/Test-TrexStorage.ps1
& ./scripts/Test-TrexReviewTarget.ps1 -ReviewName Reliability
& "$env:USERPROFILE/.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe" ./scripts/tests/test_trex_storage.py
& "$env:USERPROFILE/.dotnet/dotnet.exe" test ./tests/Trex.Tests/Trex.Tests.csproj --no-restore "-p:TirexReviewArtifacts=$PWD/.tmp/trex-ownership-build" --filter FullyQualifiedName~TrexStorageReliabilityTests
```

`Test-TrexStorage.ps1 -CheckRunningReview` additionally verifies that an already running current review blocks rebuilding, using read-only process inspection. It starts no application or build.
