# Trex effortless media implementation plan

The accepted user brief is attachment `0b6484ba-3d8c-4ed2-a606-8f2b282df20f/Pasted text.txt`. The user explicitly requests implementation without another proposal or routine questions. Existing production architecture, dirty source, installed application and previous isolated reviews must be preserved.

## Architecture and acceptance

The existing media broker continues to generate and verify artifacts through RequestEngine. A narrow managed-engine service owns discovery, resource preflight, verified model choice and starting only its own trusted portable engine. A media setup adapter reuses ArtifactDownloader and InstallJournal for explicit-consent, pinned, app-local setup. It does not install system Python/CUDA, alter PATH or download models without consent. Durable receipts and verified cached downloads support repair/retry. The installed receipt is not successful inference certification.

Ordinary Image UI exposes prompt, aspect ratio, references and Fast/Balanced/Best available. Technical configuration, hardware details and diagnostics live under Advanced Settings. One operation-specific status chooses one recovery action. The existing shot-based production editor, video tools, external audio, cancellation and restart recovery remain available.

- [x] Inspect the actual machine and current official portable/model distribution, hashes, license, download sizes and hardware constraints. Report absent versus stopped versus unreachable without trusting saved settings.
- [x] Add managed discovery/start/preflight and conservative compatible model selection, with network/process/write permission gates and typed states. Test missing/stopped/unreachable/missing-model/low-memory/ready/failure/restart transitions without claiming fixture inference.
- [x] Add guided pinned portable/model setup using existing secure installer primitives. Show sources, sizes, licenses and resource impact before explicit consent; preserve verified download progress; reject tampered/traversal/link archives and stale/revoked consent.
- [x] Replace ordinary technical forms with creative controls and a coherent setup/retry journey. Preserve prompts and attachments; hide raw socket exceptions and manual endpoints/checkpoints by default. Keep professional production features.
- [x] Exercise a beginner journey with no running service, consent denial, cancellation/retry and restored state. Generate real neural media only if a trusted installation and resources are actually available and authorized.
- [x] Complete independent security/UX reviews, full Core/Desktop suites, full-size rendered screenshot inspection, and a new isolated review build with exact launcher and delivery report.

Use `.tmp/trex-effortless-build`, `.tmp/trex-effortless-review/home`, `.tmp/trex-effortless-results` and `.tmp/trex-effortless-visuals`. Root schedules builds sequentially. No commits, pushes, release, installed-copy replacement, actual large download, global configuration changes or paid calls are authorized by this implementation task.

Stop when the real safe setup workflow and creative UI are usable and verified, including an honest missing-installation/low-memory boundary. Do not misrepresent fixtures or a saved configuration as an installed engine or successful neural inference.

Completion evidence: Core 827/827, Desktop 260/260, and launcher safety 26/26 passed. Independent UX and security reviews are recorded in `reports/trex-effortless-*-review.md`. The isolated executable was launched as PID 30920 and observed responding at its exact expected path. See `reports/trex-effortless-delivery.md` for evidence and launch command. Real official-package installation and neural inference remain outside the authorized acceptance boundary; available RAM was below the generation preflight and official metadata networking was restricted in this execution environment.
