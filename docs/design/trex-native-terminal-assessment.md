# Native terminal integration assessment

## Decision and authorization boundary

A compatible renderer exists. The concrete choice is
`Iciclecreek.Avalonia.Terminal` **4.1.1**, targeting .NET 10 and Avalonia 12.
The published package records source commit
`55678b5681b1eeeaca8c57d136df32c01cc2b945` and an MIT license.
The current app uses Avalonia 12.1.3, above the renderer's 12.0.4 minimum.
The public NuGet index and package manifest were read directly because the cached
gallery page still displayed the older 4.1.0 release.

The user explicitly approved this dependency integration on 2026-10-26. The
PackageReference is applied; the earlier additive patch is retained as proposal
history. Restore uses the repository-local `.tmp/trex-terminal-packages` cache
with existing global packages as a read-only fallback. No global NuGet or shell
configuration changed.

## Package graph

The exact 4.1.1 NuGet manifest declares these minimum versions:

| Dependency | Minimum | Current app |
| --- | --- | --- |
| Avalonia | 12.0.4 | 12.1.3 already present |
| Avalonia.Skia | 12.0.4 | 12.1.3 already present |
| SkiaSharp.HarfBuzz | 3.119.4 | New package; SkiaSharp 3.119.4 already present |
| Porta.Pty | 2.2.3 | New package |
| XTerm.NET | 3.0.0 | New package |
| Unicode.net | 2.0.0 | New package |
| Wcwidth | 4.0.1 | New package |

The inspected Porta.Pty 2.2.3 manifest adds
`Microsoft.Windows.Console.ConPTY >= 1.24.260710001`. This supplies native
`conpty.dll` and `OpenConsole.exe`. Porta.Pty also bundles native POSIX helpers.
Its source describes Windows Job Objects for child cleanup and an inbox-console
fallback. XTerm.NET 3.0.0 has no further package dependencies. Exact resolved
versions from the authorized restore match the minimums above, with Avalonia and
Avalonia.Skia retained at 12.1.3. Microsoft.Windows.Console.ConPTY resolved to
1.24.260710001. SkiaSharp.HarfBuzz brings HarfBuzzSharp 8.3.1.5 and its Windows/macOS
native assets (previously 8.3.1.3); Linux/WebAssembly native assets remain 8.3.1.3.
These are native code dependencies, not a sandbox. Restore reported no package
vulnerability warnings; that is not an exhaustive upstream security audit.

## Integration surface

Use the embedded `Iciclecreek.Terminal.TerminalControl`, not `TerminalWindow`.
Retain T-Rex's existing terminal tabs and minimal toolbar. Replace the pipe output
and bottom command editor with the renderer's input/selection/cursor surface.

The inspected tagged source exposes:

- `Process`, `ProcessArgs`, `StartingDirectory`, `EnvironmentVariables`, and `BufferSize`.
- `LaunchProcess`, `SendInputAsync`, `CopyAsync`, `PasteAsync`, and `Kill`.
- `AttachConnection(IPtyConnection)` and `DetachConnection()` for explicit ownership.
- `ShellReady`, `ProcessExited`, `OutputReceived`, and `InputSent` events.
- `CurrentDirectory`, reported through OSC 7, and per-session event identities.
- Explicit `Dispose()`; temporary visual detach must not kill a reparented tab.
- `BeginReparent()` / `EndReparent()` around visual-tree moves. Source detaches
  even an externally owned connection during ordinary cleanup, so preserve or
  reattach that connection deliberately on tab switching and pop-out.

Prefer a Trex-owned Porta.Pty connection attached after template application,
with `Process` empty to prevent the renderer's Loaded hook from launching a
second default shell. Pass the platform's existing child environment and selected
project directory. Keep ownership until the user closes the tab/window. PTY
startup failures should show an actionable error and offer the working pipe
fallback, without silently claiming PTY support.

The renderer handles terminal sizing, VT parsing, cursor movement, native text
input and selection. T-Rex must route terminal shortcuts before application-level
navigation, retain normal copy with selection, send a real interrupt for Ctrl+C,
and keep hard process termination as a separate explicit action. Shell initialization
may install a session-local OSC 7 prompt hook; it must never edit shell profiles.

## Trust and lifecycle checks

Terminal output is untrusted. The embedded control's `AllowWindowOps` defaults to
false and must remain false. Do not automatically open hyperlinks or forward
terminal-generated notifications. Disable terminal-requested clipboard reads and
writes and graphics protocols until explicitly reviewed. Source contains real OSC
clipboard handling, so these controls are necessary even though explicit user
Copy/Paste remains useful. Do not grant terminal output access to app navigation.

The inspected XTerm.NET 3.0.0 defaults clipboard writes to enabled and clipboard
reads to disabled. Set both `ClipboardWriteEnabled` and `ClipboardReadEnabled`
false explicitly, alongside `SixelEnabled`, `KittyGraphicsEnabled` and
`KittyNotificationsEnabled`. The renderer source contains diagnostic input tracing
inside `Debug.WriteLine`; use the published release assembly, avoid adding a
trace listener for terminal input, and confirm the package does not persist bytes.

Use lifecycle-only user-origin audit entries. Neither input/output events nor PTY
bytes belong in session memory, provider activity or persistent logs. Native shell
history needs a deliberate per-session policy; do not edit the user's global
PSReadLine configuration. Agent terminal observations remain read-only and never
attach to this user-owned connection.

Validate handle/process cleanup after startup failure, normal exit, tab close,
window close, restart and app recovery. Validate that switching tabs or popping
out preserves the process, cwd, cursor and input draft. Resize must update both
renderer and PTY grid. No raw ConPTY-only transport is acceptable without the renderer.

## Candidates considered

- **Iciclecreek 4.1.1:** selected for a released Avalonia 12/.NET 10 control,
  maintained XTerm.NET engine, Porta.Pty backend and inspectable lifecycle APIs.
- **RoyalTerminal:** viable managed/native engine alternatives, but a broader
  backend configuration and optional native Ghostty graph increase this integration's scope.
- **AvaloniaTerminal:** relevant XTerm.NET control and ConPTY sample; less direct
  fit than the released combined renderer/backend package selected above.
- **AvalonStudio.TerminalEmulator:** older submodule-based integration; not selected
  over the current Avalonia 12 package.

## Acceptance after authorized restore

The desktop must visibly focus the terminal when opened. Type `pwd`, `echo hello`,
and `cd ..` through real desktop input, then verify the new prompt directory.
Exercise native stdin, cursor editing, Ctrl+C, history, paste/selection, resize,
multiple tabs, pop-out/reparent, normal exit and restart. Run a bounded fullscreen
terminal program only after the basic keyboard and renderer tests pass. Backend-only
tests do not satisfy this acceptance.

## Primary evidence

- [Renderer release manifest](https://api.nuget.org/v3-flatcontainer/iciclecreek.avalonia.terminal/4.1.1/iciclecreek.avalonia.terminal.nuspec)
- [Tagged renderer source](https://github.com/tomlm/Iciclecreek.Avalonia.Terminal/tree/v4.1.1)
- [Renderer MIT license](https://github.com/tomlm/Iciclecreek.Avalonia.Terminal/blob/v4.1.1/LICENSE)
- [Porta.Pty manifest](https://api.nuget.org/v3-flatcontainer/porta.pty/2.2.3/porta.pty.nuspec)
- [Porta.Pty architecture](https://github.com/tomlm/Porta.Pty)
- [XTerm.NET manifest](https://api.nuget.org/v3-flatcontainer/xterm.net/3.0.0/xterm.net.nuspec)
- [Microsoft pseudoconsole hosting](https://learn.microsoft.com/en-us/windows/console/creating-a-pseudoconsole-session)
