# Testing T-Rex on a Linux desktop

A short checklist for the first real-device test. Report results (distribution and version, desktop environment, X11 or Wayland, processor) as a GitHub issue; attach the output of `trex doctor`.

Package: `trex-<version>-linux-x64.tar.gz` (Intel/AMD) or `trex-<version>-linux-arm64.tar.gz` (ARM, `uname -m` shows `aarch64`).

1. **Install.** Run the one-command install from the README, or manually: `sh trex-install.sh --package ./trex-<version>-linux-x64.tar.gz`. Check that it reports "Checksum verified" and installs to `~/.local/share/trex/app` with `trex` in `~/.local/bin`.
2. **Desktop launch.** Start T-Rex from the applications menu and with `trex` in a terminal. Note any missing library errors (for example `libICE`, `libSM`, `libfontconfig`).
3. **CLI.** `trex version`, `trex doctor`, `trex agents`.
4. **Agent detection.** An installed Codex CLI or Antigravity CLI shows **Ready**; Ollama shows Ready when its server runs.
5. **Project.** Open a small test folder that is a Git repository.
6. **Session.** Run "Create hello.txt containing Hello", allow the change, check the Agent Room and the file.
7. **Cancel.** Start a longer request ("Write a short README for this folder") and press **Cancel**. The agent processes must stop (`ps aux | grep -E 'codex|agy'`).
8. **History.** Restart T-Rex; both requests are listed under Sessions; **Undo changes** removes hello.txt.
9. **Secrets.** Add the GitHub skill with a token: it needs a Secret Service (GNOME Keyring or KWallet with `secret-tool`). Without one, T-Rex stores it in a file readable only by you, NOT encrypted, and Diagnostics must say so ("Private file (not encrypted: no system keyring found)").
10. **Uninstall.** `trex uninstall` removes the app, the `trex` link and the menu entry; `--purge` also removes `~/.local/share/trex`.

Also note: dark mode following the desktop theme, notifications (`notify-send`), and whether Orca reads the main buttons.
