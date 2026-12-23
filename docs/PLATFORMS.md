# Platforms

What "supported" means for each system, and how it was checked.

| System | T-Rex | Spino | Checked how |
| --- | --- | --- | --- |
| Windows 10 and 11, x64 | Yes | Yes | Used by hand on Windows 10 Pro. Build, tests, install and first start on CI. |
| Windows 11, ARM64 | Yes | Yes, in Windows' x64 emulation | Install and first start on CI. |
| macOS 14 or newer, Apple Silicon | Yes | Not yet | Build, tests, install and first start on CI. |
| macOS 14 or newer, Intel | Yes | Not yet | Build, tests, install and first start on CI. |
| Linux, x64 | Yes | Not yet | Build, tests, install and first start on CI (Ubuntu 24.04). |
| Linux, ARM64 | Yes | Not yet | Install and first start on CI (Ubuntu 24.04). |

CI runs on hosted machines and with simulated agents. It does not click through the app on a real screen, sign in to a real account, or use a microphone. If you use T-Rex on a system that was only checked by CI, [tell us how it went](https://github.com/Abdullah-Dawoud/T-Rex/discussions).

| | Windows | macOS | Linux |
| --- | --- | --- | --- |
| Keys and tokens are kept in | DPAPI | Keychain | Secret Service |
| Embedded pages use | WebView2 | WebKit | WebKitGTK |
| Builds are | not signed by a publisher | not notarized | |

Every package is still covered by T-Rex's own signature, which the installer and the updater check. See [INSTALL.md](INSTALL.md).

Trying T-Rex on a real desktop: [Linux](LINUX_TEST.md), [Mac](MAC_TEST.md).
