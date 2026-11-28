# T-Rex terminal workspace

Windows user terminals use real ConPTY through Porta.Pty and the
Iciclecreek.Avalonia.Terminal VT renderer. Type directly into the viewport:
PowerShell owns cursor editing, completion, in-memory history and native stdin.
Each tab owns a separate shell and process tree. Agent command tabs remain
read-only observations and cannot send commands to these user sessions.

The renderer negotiates terminal size, streams VT output and preserves its buffer
and process across tab switches and pop-out. Ctrl+C interrupts the foreground
program; Copy with selection preserves normal terminal behavior. Explicit Stop
terminates the shell tree, while Restart asks before terminating an active shell.
The session-only prompt reports its real working directory through OSC 7; this
shell-controlled display value is never authorization evidence. External-open
uses that folder. No shell profile is changed. PSReadLine disk history saving is
disabled for the session; its interactive in-memory history is visible to the user.

T-Rex owns the Porta connection explicitly, suppresses renderer cleanup during
transient visual detach, and kills/disposes the connection on explicit tab/window
close. Generation checks reject late startup results after stop/restart/close.
The renderer's automatic shell launch is disabled to avoid duplicate processes.
Startup failure shows an actionable compatibility-shell recovery option.
Renderer styles are ensured per Avalonia application rather than trusting the
package's process-static style flag. Template readiness is explicit: a missing
terminal template produces a startup error, and the output reader remains safe
before the template is ready. Tests simulate a fresh application after the
package's style flag has already been set.

Terminal output is untrusted. OSC clipboard reads/writes, window operations,
Kitty notifications, Kitty graphics and Sixel are disabled. User-initiated
Copy/Paste remains available. T-Rex does not subscribe terminal links to app
navigation or auto-open them. This is a user shell running with the user's normal
OS authority, not an agent approval bypass or execution sandbox. Native terminal
text is displayed as real terminal content and is not redacted in the viewport;
T-Rex never logs input, output or terminal byte streams. Lifecycle audit records
contain user origin, process ID and transport only. The published renderer binary
was checked for its source's conditional debug input trace; that trace is absent.

The explicit **Read terminal output** action opens a selectable, read-only text
snapshot in the local dialog host for accessibility and copying. It reads at most
2,000 retained lines, redacts before bounding to 200,000 characters, and never
logs, persists or transmits the snapshot. The snapshot does not continuously track
new output; taking another snapshot is an explicit user action.

## Compatibility shell

The options menu explicitly offers the existing pipe shell. Other platforms retain
this fallback. It preserves variables and cwd, streams stdout/stderr, accepts
line-oriented stdin, and provides a bottom command editor. Enter executes,
Shift+Enter inserts a newline, and optional bounded history starts disabled.
Ctrl+C kills the whole shell tree; Restart starts a fresh shell. Ctrl+L clears
bounded scrollback. Detected secrets are excluded from history; disabling history
forgets prior commands. Pipe output is redacted before display and never logged.

This fallback is not a PTY or VT emulator: fullscreen applications, cursor
addressing, terminal size negotiation, native key input, shell completion and
mouse protocols require the native or external terminal. It removes common ANSI
formatting rather than executing escape sequences. A process detached after its
parent exits is outside the fallback tree-cleanup guarantee.

## Dependency and acceptance evidence

The user approved Iciclecreek.Avalonia.Terminal 4.1.1 and its dependencies. Exact
versions, primary sources, native binary implications and license notes are in
[the assessment](design/trex-native-terminal-assessment.md) and
[third-party notices](../THIRD_PARTY_NOTICES.md). Restore uses the ignored local
package cache; no global configuration changes were made.

Routed headless UI tests launch real child processes and send text/key events
through an Avalonia window. These validate the renderer/PTY path, not OS-level
focus, scaling or physical desktop input. Desktop acceptance must be reported
separately; synthetic output is never evidence of a real terminal journey.
