# Installing T-Rex

T-Rex installs for your user only. It needs no administrator rights, no .NET, Python, Node or other developer tools: everything it needs is inside the package.

## Requirements

| System | Supported |
| --- | --- |
| Windows | Windows 10 (1809 or newer) or Windows 11, x64 or ARM64 |
| macOS | macOS 14 Sonoma or newer, Apple Silicon or Intel |
| Linux | x64 or ARM64 with a desktop (X11 or Wayland); Ubuntu 22.04+, Debian 12+, Fedora 42+ are .NET 10's supported list |

T-Rex coordinates agents you install separately (Codex CLI, Antigravity CLI, Claude Code, Gemini CLI or Ollama). It works without any of them, but it cannot do work until at least one is installed and signed in.

## One-command install

> The command downloads the installer script from the `main` branch; the script then picks the newest GitHub release (pre-releases included), the package for your system and processor, and its checksum. To download a package yourself instead, see [Download and install](../README.md#download-and-install) in the README or [Manual install](#manual-install) below.

Windows (PowerShell):

```powershell
irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.ps1 -OutFile "$env:TEMP\trex-install.ps1"; powershell -ExecutionPolicy Bypass -File "$env:TEMP\trex-install.ps1"
```

macOS and Linux (Terminal):

```sh
curl -fsSL https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.sh | sh
```

The installer:

1. Detects your system and processor and picks the matching package.
2. Downloads it, `SHA256SUMS.txt` and `SHA256SUMS.txt.sig` from the GitHub release.
3. Checks the signature of `SHA256SUMS.txt` with the T-Rex release key built into the installer (the same key the in-app updater uses), then the package's SHA-256. If either check fails, nothing is extracted or installed. On macOS and Linux the signature check needs `openssl`.
4. Installs T-Rex:
   - Windows: `%LOCALAPPDATA%\Programs\T-Rex`, adds `trex` to your user PATH and an **T-Rex** Start Menu shortcut.
   - macOS: `~/Applications/T-Rex.app`, links `trex` into `~/.local/bin`.
   - Linux: `~/.local/share/trex/app`, links `trex` into `~/.local/bin` and adds T-Rex to your applications menu.
5. Starts T-Rex.

If `~/.local/bin` is not on your PATH (macOS/Linux), the installer prints the one line to add.

## Manual install

Download from [Releases](https://github.com/Abdullah-Dawoud/T-rex/releases):

- the package for your system (`trex-<version>-win-x64.zip`, `...-osx-arm64.zip` or `.dmg`, `...-linux-x64.tar.gz`, …),
- `SHA256SUMS.txt` and `SHA256SUMS.txt.sig` (keep both in the package's folder),
- `trex-install.ps1` or `trex-install.sh`.

The release public key (ECDSA P-256) is:

```text
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE0HGwIt5P09Hj/A4lKB0lE22kcBnk
YQCYv1eYcF65np+mOzlDTxbs/d1qT9VmsIoo5NJ7GfEpvMWW022/HxbkGw==
-----END PUBLIC KEY-----
```

An offline install checks the signature of `SHA256SUMS.txt` before it trusts any checksum. Without the signature, pass the package's SHA-256 yourself (`-ExpectedSha256` / `--sha256`) only when you obtained it from a source you trust.

Then install that file offline from the folder you downloaded it to. Keep only one package for your system in that folder; the commands find it whatever its version.

```powershell
powershell -ExecutionPolicy Bypass -File .\trex-install.ps1 -Package (Get-Item .\trex-*-win-x64.zip).FullName
```

```sh
sh trex-install.sh --package ./trex-*-osx-arm64.zip
```

Use the name of your package in place of `win-x64` or `osx-arm64` (for example `win-arm64`, `osx-x64`, or `linux-x64.tar.gz` on Linux).

On macOS you can also open the `.dmg` and drag **T-Rex** to Applications.

## macOS: first launch

T-Rex's macOS builds are unsigned. There is no Apple Developer ID and none is planned, so Gatekeeper cannot verify them. The one-command install downloads the package with curl, which does not set macOS's quarantine flag, so a build installed that way starts without a block. A package downloaded by hand in a browser is quarantined, and macOS then says it "cannot check T-Rex for malicious software". To open a hand-downloaded build once:

1. In Finder, open **Applications** (or `~/Applications`).
2. Right-click (or Control-click) **T-Rex** and choose **Open**, then **Open** again.

macOS remembers the choice. Only do this for a package whose checksum the installer verified.

## Windows: SmartScreen

T-Rex's Windows builds are unsigned. There is no code-signing certificate and none is planned, so the first launch of a build can show "Windows protected your PC". Choose **More info** → **Run anyway**. The one-command install is the route that avoids this most often, because the package is fetched by the install script rather than by a browser.

## Updating

- In the app: **Settings → Updates → Check now**, then **Download and install**. T-Rex checks at most once a day when the automatic check is on.
- In a terminal: `trex update` (or `trex update --check`).

Updates come from the GitHub release. The package must match `SHA256SUMS.txt`, and the checksum file's signature must match the key built into T-Rex; an unsigned release is never installed. T-Rex then closes, replaces only its own files and starts again. Settings, sessions and skills are kept.

### Updating from AGEX

On Windows and Linux an AGEX install updates itself to T-Rex: each release publishes an `agex-<version>-<rid>` compatibility package that the AGEX updater can install, and T-Rex then moves itself to its own folder on first start. On macOS no such package exists, because the AGEX installer expects an `AGEX.app` bundle and the signed `T-Rex.app` cannot be renamed. No `agex-<version>-osx-*` asset is published, so the AGEX updater on a Mac finds no update. Install T-Rex on a Mac with the one-command install or the `.dmg` above instead.

## Uninstalling

```sh
trex uninstall            # keeps your settings, sessions and skills
trex uninstall --purge    # also removes them
```

This removes T-Rex, the `trex` command, the shortcut or menu entry and the start-at-login entry. It never touches your agents or projects.

## Where T-Rex keeps data

| | Windows | macOS | Linux |
| --- | --- | --- | --- |
| Settings, projects, sessions, skills | `%LOCALAPPDATA%\T-Rex` | `~/Library/Application Support/T-Rex` | `~/.local/share/trex` |
| Logs | `%LOCALAPPDATA%\T-Rex\logs` | `~/Library/Logs/T-Rex` | `~/.local/state/trex/logs` |
| Cache | `%LOCALAPPDATA%\T-Rex\cache` | `~/Library/Caches/T-Rex` | `~/.cache/trex` |

Set `TREX_HOME` to keep everything in one other folder (portable use, testing).

## Upgrading from T-Rex 1.x (Windows)

T-Rex 2 replaces the Windows-only 1.x app. The installer replaces the old files in the same folder and moves the PATH entry. On first start T-Rex 2 migrates your 1.x settings (leader, models, efforts, workload shares, recent projects, project list) to the new format, after saving a copy under `backups\<date>-before-migration`. Codex stays read-only if it was read-only in 1.x (Agents → Codex → Options → Can change files).
