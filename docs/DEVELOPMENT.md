# Development

## Build and test

| Requirement | Why |
| --- | --- |
| .NET 10 SDK | `global.json` holds the SDK pin, with roll-forward to a later feature band, and every project targets .NET 10. |
| Windows 10 (1809 or newer) or Windows 11, x64 or ARM64 | The desktop app is built for both, and the manifest declares Windows 10 and 11. |
| About 1 GB of free space on the build drive | The Windows build stops before compiling if less is free. |
| Internet access for the first restore | NuGet packages are restored from nuget.org. |
| No administrator rights | The app runs as the signed-in user (`asInvoker`), and installs nothing machine-wide. |

Git is not required to build. When it is present, the build stamps the commit into the assembly so two builds of the same version can be told apart.

```sh
export DOTNET_CLI_TELEMETRY_OPTOUT=1 AVALONIA_TELEMETRY_OPTOUT=1   # PowerShell: $env:... = '1'
dotnet build Trex.slnx
dotnet test tests/Trex.Tests
dotnet test tests/Trex.Desktop.Tests
dotnet run --project src/Trex.Desktop          # the app
dotnet run --project src/Trex.Cli -- help      # the trex command
```

Use `TREX_HOME=<some folder>` to run with isolated data. The tests always do this and use `tests/Trex.FakeAgent`, a program that speaks the Codex, Antigravity, Claude Code and Gemini CLI protocols (plus a small fake Ollama HTTP server in the tests), so no account or real agent is needed.

`TREX_ONLINE_TESTS=1 dotnet test tests/Trex.Tests --filter Online` downloads every curated instruction skill from GitHub and checks every file hash.

The pictures in the README come from the app itself, with made-up data. [images/README.md](images/README.md) says how to make them again.

To run T-Rex with Spino's tools on Windows, use `.\start-trex.ps1`: it sets the tools up (Python 3.11 or newer), builds T-Rex and starts it.

## Release packages

```sh
pwsh tools/build-release.ps1                                   # this OS
pwsh tools/build-release.ps1 -Runtime osx-arm64,osx-x64         # macOS
```

Use the target OS to build its packages. Output includes Windows portable ZIP, Linux tar.gz, and macOS application ZIP and DMG. The SDK selected by `global.json` packages the .NET runtime, so users can run the desktop without installing .NET. Public archive names, apphost names, installer filenames and bundle ID retain compatibility with existing installations. The product name and icon are T-Rex.

Run `pwsh tools/Test-TrexPackageInstall.ps1 -Package <archive>` on the target OS. The check installs to a temporary directory, rejects a bad-checksum upgrade, verifies reinstall, opens the installed desktop, closes it normally, and verifies profile preservation on uninstall. Linux acceptance runs under Xvfb. On macOS the check verifies the installed code signature. The installer writes its ownership marker beside the signed app bundle.

### Releases

Pushing a tag matching `VERSION` builds, signs and publishes the release; a manual Release workflow run on that tag publishes only with `publish` selected. Pushes to `main`, and a manual run with `unsigned` selected, build unsigned review packages that are never published. Required gates cover every published package: Windows x64 and ARM64, Linux x64 and ARM64 (native ARM64 runners), and both macOS architectures. A failed smoke job on any of them stops the release. CI also audits transitive NuGet dependencies for high and critical advisories. The desktop's in-app update path remains disabled in this build.

Windows hosted CI uses Windows Server. Verify Windows 10 and 11 x64 separately for customer release. A Linux Xvfb startup tests the X11 path. WebView2, WebKit, Wayland, freedesktop notifications, terminal discovery, and OS keyrings still depend on native packages and desktop session configuration. Desktop startup does not exercise those integrations.

### Signing

Every version-tag build requires platform signing, macOS notarization credentials, and a checksum-signing key: a missing secret fails the build and nothing is published. `tools/sign-windows.ps1` and `tools/sign-macos.sh` fail and name the missing variable; only `tools/build-release.ps1 -Unsigned` builds without them, and its output says UNSIGNED (unsigned on Windows, ad-hoc signed on macOS). Never publish those packages.

After a signed build, `tools/Test-PackageSignature.ps1` checks the packages themselves: on Windows `T-Rex.exe` and `trex.exe` must have a Valid Authenticode signature with a named signer; on macOS `T-Rex.app` must carry a Developer ID Application signature with the `APPLE_TEAM_ID` Team ID, and the DMG must be accepted by `spctl -t install` with a stapled notarization ticket. A package that fails stops the build. The signer, certificate thumbprint or Team ID, and notarization state go into the release notes under "Signatures".

| Secret | Purpose | How to get it |
| --- | --- | --- |
| `WINDOWS_CERT_PFX_BASE64`, `WINDOWS_CERT_PASSWORD` | Authenticode signing of `T-Rex.exe` and `trex.exe` (`tools/sign-windows.ps1`) | A code-signing certificate from a CA (OV/EV), exported as PFX, base64-encoded. |
| `MACOS_CERT_P12_BASE64`, `MACOS_CERT_PASSWORD`, `MACOS_SIGN_IDENTITY` | Developer ID signing with hardened runtime (`tools/sign-macos.sh`, entitlements in `tools/macos-entitlements.plist`) | Apple Developer Program membership; "Developer ID Application" certificate exported as .p12; identity string such as `Developer ID Application: Name (TEAMID)`. |
| `APPLE_ID`, `APPLE_TEAM_ID`, `APPLE_APP_PASSWORD` | Notarization and stapling of the DMG | Apple ID with an app-specific password. |
| `TREX_RELEASE_SIGNING_KEY` | ECDSA P-256 signature of `SHA256SUMS.txt` (`SHA256SUMS.txt.sig`) | `dotnet run tools/sign-release.cs -- new-key private.pem`; store the private key as the secret, delete the file, and paste the printed public key into `UpdateService.ReleasePublicKeyPem`. From then on T-Rex refuses unsigned updates. |

## Portable review package

`scripts/package-trex-rc.ps1` builds a portable Windows x64 package for a local review. It uses the .NET SDK already on the machine to build and never installs one. Data is kept in the sibling `T-Rex Data` folder. The optional lifecycle scripts need a PowerShell host whose existing execution policy permits local scripts; T-Rex does not change that policy.

Run from PowerShell:

```powershell
& '.\scripts\package-trex-rc.ps1'
& '.\.tmp\trex-rc\package\Trex-Install-RC.ps1' `
  -InstallRoot "$PWD\.tmp\trex-rc\installed" `
  -ProfileRoot "$PWD\.tmp\trex-rc\profile"
& '.\.tmp\trex-rc\installed\Trex-Launch-RC.ps1'
```

The package is self-contained for Windows x64. The portable installation scripts verify every payload file, keep the separate profile on upgrade and uninstall, and do not change the registry, PATH, shortcuts or installed applications. This is a portable package, not a registered Windows installer. No model, voice dataset or agent CLI is bundled.

The review package's entry point is `T-Rex.exe`, the same apphost the published Windows build ships. After copying the package elsewhere, run it to use a sibling `T-Rex Data` folder, or install it with explicit separate application and profile folders. `TREX_PORTABLE_HOME` is the only profile override accepted by portable builds; inherited installed-app profile variables are ignored. Run `Trex-Uninstall-RC.ps1` with the same two folders to remove the verified application payload while retaining user data.

## Skill catalog

`src/Trex.Core/Skills/skills-catalog.json` is embedded in T-Rex. Regenerate it with `tools/update-skill-catalog.ps1` (clones the sources, pins commits, hashes files) and review the diff. The online test verifies every hash against GitHub. Criteria for what belongs in the catalog: [internal/SKILLS-RESEARCH.md](internal/SKILLS-RESEARCH.md).

## Adding an agent adapter

1. Check the agent has a documented non-interactive mode that takes the prompt on stdin or through an API and returns a final result reliably. No stable interface, no adapter.
2. Derive from `CliAgentAdapter` (command-line agents) or implement `IAgentAdapter` (APIs; see `OllamaAdapter`):
   - identity, provider, description, `Capabilities`, `CanWriteFiles`, `SupportedPlatforms`, `MaxConcurrentRuns`, `PrivacyFor(model)`, `DataDestination(model)`;
   - `CommandNames` (and `KnownToolLocations` entries in the platform services);
   - `RunAsync`: build a fixed argument list, pass the prompt through `ProcessRunner` on stdin, map read-only / write / no-commands to the agent's own switches, turn its structured events into `AgentActivity` (tool steps only — never reasoning), return the final text and any usage it reports, and set `FallbackEligible` only when the agent failed before doing meaningful work.
3. Register it in `AgentRegistry.CreateDefault` and add a default to `TrexSettings.AgentOptions`.
4. Add its protocol to `tests/Trex.FakeAgent` and an engine test (the Unicode test runs every protocol).
5. Mark it `Beta` until it has run against the real agent; document it in [AGENTS.md](AGENTS.md).

## Creating a skill

A skill for T-Rex is a standard Agent Skills folder:

```text
my-skill/
  SKILL.md          front matter (name, description) + instructions
  references/...    optional
  scripts/...       optional; agents may run them, T-Rex never does
```

Share it as a GitHub folder link or a `.zip`. To propose it for the curated catalog, open an issue with: what it does, licence (open source), maintenance, permissions it needs, which agents it works with, and evidence it is useful. Catalog entries use this schema (see the existing file for complete examples):

```json
{
  "id": "my-skill", "name": "My Skill", "kind": "instructions", "description": "...",
  "author": "...", "version": "abc1234", "license": "MIT", "homepage": "https://...",
  "categories": ["Developer"], "recommended": false, "trust": "curated",
  "permissions": ["read_files"], "supported_agents": ["codex", "claude-code", "antigravity", "gemini-cli"],
  "supported_platforms": ["windows", "macos", "linux"], "required_tools": [],
  "min_trex_version": "2.0.0", "tested_trex_version": "",
  "source": { "repository": "owner/repo", "commit": "<40-char sha>", "base_path": "skills/my-skill",
              "files": [{ "path": "SKILL.md", "sha256": "<64 hex>", "size": 1234 }], "extra_files": [] }
}
```

MCP skills use `"kind": "mcp"` and an `"mcp"` object: `transport` (`stdio` or `http`), `command` + `args` with a pinned version, or `url` (https) + `bearer_secret` and `secret_headers` (header name to secret name, for example `{"X-API-Key": "MCP_HEADER_X_API_KEY"}`), and `secret_env` (names only).

Compatibility fields are enforced: an entry whose `min_trex_version` is newer than the running T-Rex, or whose `supported_platforms` excludes this OS, cannot be installed and says why; `tested_trex_version` produces a warning.

## Settings migrations

`TrexSettings.CurrentSchema` is the settings version. When a field changes meaning, increase it and add one step in `Settings/Migrations.cs` (`if (schema < N) { … }`). Never edit an old step. Load backs up the file before migrating. A file written by a newer T-Rex is read as far as possible and not rewritten until the user changes a setting (Diagnostics shows a notice).

## Code guidelines

- Core stays platform-independent: put OS differences behind `IPlatformService`.
- Start programs only through `ProcessRunner`; never through a shell.
- Never show or store model reasoning; never invent agent messages.
- User-visible text is plain language; technical detail belongs in Diagnostics.
