# T-Rex

T-Rex brings your projects, AI team, tools and knowledge into one desktop workspace. Open a project, describe the work, choose an AI and review the result. File changes and sensitive actions retain their existing approval boundaries.

T-Rex is a desktop app that runs a team of agents on your computer. It runs on Windows, macOS and Linux and keeps its data on your machine.

## Download and install

Download the archive for your system from the [latest release](https://github.com/Abdullah-Dawoud/T-rex/releases/latest). No .NET SDK is needed.

| System | File |
| --- | --- |
| Windows 10 or later (64-bit) | `T-Rex-win-x64.zip` |
| macOS on Apple silicon (M1 and later) | `T-Rex-macos-arm64.tar.gz` |
| macOS on Intel | `T-Rex-macos-x64.tar.gz` |
| Linux (64-bit) | `T-Rex-linux-x64.tar.gz` |

**Windows.** Extract the zip to a folder you own, for example `C:\Apps\T-Rex`, and run `T-Rex.exe`. If SmartScreen warns about an unsigned app, choose *More info*, then *Run anyway*.

**macOS.** Extract the archive (`tar -xzf T-Rex-macos-arm64.tar.gz`), drag `T-Rex.app` to *Applications* and open it. For an unsigned build, right-click the app, choose *Open*, and confirm once.

**Linux.** Extract the archive and start the app:

```bash
tar -xzf T-Rex-linux-x64.tar.gz
./trex/T-Rex
```

Verify a download against `SHA256SUMS.txt`, which is attached to each release, and check that file's signature (`SHA256SUMS.txt.sig`): `openssl dgst -sha256 -verify release-key.pem -signature SHA256SUMS.txt.sig SHA256SUMS.txt`, with the public key from [docs/INSTALL.md](docs/INSTALL.md). A checksum file alone does not prove who published the package. The one-command installers do both checks for you.

**Dictation.** The microphone button uses a local speech model (English and Arabic). The first time you use it, T-Rex downloads the multilingual `ggml-base.bin` model (about 142 MB) once into its data folder (`runtimes/whisper`). Audio never leaves your computer. On macOS and Linux, dictation records through [FFmpeg](https://ffmpeg.org) (`brew install ffmpeg`, or your package manager).

This checkout is T-Rex 2.6.13.

## Try the isolated review

If you have the portable RC package, open `Trex.exe`. No .NET SDK or PowerShell installation is required. Data is kept in the sibling `T-Rex Data` folder. The optional lifecycle scripts require a PowerShell host whose existing execution policy permits local scripts; T-Rex does not change that policy.

To build from this checkout using the existing developer SDK, run from PowerShell:

```powershell
& '.\scripts\package-trex-rc.ps1'
& '.\.tmp\trex-rc\package\Trex-Install-RC.ps1' `
  -InstallRoot "$PWD\.tmp\trex-rc\installed" `
  -ProfileRoot "$PWD\.tmp\trex-rc\profile"
& '.\.tmp\trex-rc\installed\Trex-Launch-RC.ps1'
```

The package is self-contained for Windows x64. It uses an existing .NET SDK to build and never installs an SDK. The portable installation scripts verify every payload file, preserve the separate profile on upgrade and uninstall, and do not change registry, PATH, shortcuts or installed applications. This is a portable package, not a registered Windows installer. No model, voice dataset or agent CLI is bundled.

After copying the package elsewhere, run `Trex.exe` to use a sibling `T-Rex Data` folder, or install it with explicit separate application and profile folders. `TREX_PORTABLE_HOME` is the only profile override accepted by portable builds; inherited installed-app profile variables are ignored. Run `Trex-Uninstall-RC.ps1` with the same two folders to remove the verified application payload while retaining user data.

## Find your work

- **Home:** open a project, attach files and ask T-Rex. Auto mode remains the default.
- **Projects:** see recent work and important knowledge, then continue. Project settings are collapsed.
- **AI Team:** connect supported agents and manage team workflows. Routing and custom services are under Advanced.
- **Memory:** search project knowledge, inspect sources, review recent work and suggestions. Optional retrieval models, code indexing, the graph and backups remain available under Advanced.
- **Tools:** browse the existing versioned catalog, review access and connect. Local tools have no T-Rex usage credits; external services keep their own quotas.
- **Activity:** review previous tasks and results. Live work includes messages, task progress and Memory Used.
- **Settings:** appearance, privacy, approvals, diagnostics and setup.

## AI and tools

Existing adapters remain: Codex, Antigravity, Claude Code, Gemini CLI, OpenCode and Ollama. Availability depends on installed software, sign-in and adapter capabilities. T-Rex opens each tool's own setup or login after approval; it does not silently change global AI configurations.

The Tools catalog reuses the existing 21 MCP entries and secure installation flow. Initial suggestions prioritize Playwright, Repomix and public AWS documentation. Source, license, runtime, permissions, account requirements and external limits are visible before connection. A GitHub repository is not automatic trust. Package dependencies are not represented as exhaustively audited.

## Memory and privacy

Supported history formats are ChatGPT conversations.json, the verified Codex rollout subset, OpenCode session exports and Trex/T-Rex project sessions. Select or drop one export, inspect the preview, then confirm its destination. Uncertain project matches stay unassigned; bulk assignment requires an explicit choice. Claude and Gemini formats remain unsupported.

Current source and tests outrank remembered or imported claims. Semantic retrieval is optional and falls back to lexical retrieval. No private AI history or authenticated browser session is silently imported.

See [usage](docs/USAGE.md), [memory](docs/MEMORY.md), [security](docs/SECURITY.md), and [the T-Rex delivery report](reports/tirex-product-delivery.md).

This checkout is an unreleased local review. Public release readiness blockers are tracked in [the recovery report](reports/trex-product-recovery-release-readiness.md).

## Development and existing installations

Build the existing `Trex.slnx` solution with the existing .NET SDK. Namespaces remain `T-Rex.*`. Nonportable builds accept `TREX_HOME`, then `TIREX_HOME`, then `TREX_HOME`; the established data folder remains the default for compatibility. Portable RC builds use the isolation policy described above.

The repository is `Abdullah-Dawoud/T-rex` (renamed from `Agex`; old links redirect). Settings > Updates checks GitHub Releases, verifies the release signature, and offers "Restart to update": T-Rex closes, the release's own installer replaces it, and the new version starts. If the update fails, the previous version is put back and started, and T-Rex shows which step failed and where the log is (see docs/SECURITY.md, Updates). Releases are published only when a `v*` tag is pushed: `.github/workflows/release.yml` then builds, smoke-tests and publishes the archives.
