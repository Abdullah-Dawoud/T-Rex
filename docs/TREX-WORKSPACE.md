# T-Rex workspace presentation

The runtime event ledger remains the evidence boundary. The workspace never rewrites source events to make a cleaner story. `ActivityProjection` creates lossless groups over the bounded retained snapshot. Home presents those groups; individual events remain accessible through the raw-events toolbar action and group details.

Adjacent file reads, changes, memory selections, workflow context and provider status entries may group only when session, run, task, actor, provider, model, parent and provenance agree. File counts count distinct reported paths; pathless reads are described as inspection events. Workflow context is described as supplied, not proof of execution. Command and test lifecycle events require an explicit matching operation ID. Errors, retries, approvals and review findings retain individual visibility. No regex converts an output sentence into a verified pass count.

Status, usage and team metadata do not occupy ordinary Home activity rows. Their original events remain in raw mode; Usage and Agents provide focused views. Search filters existing groups instead of joining events that were separated by an unrelated operation. A group retains all its evidence when one member matches.

Selection uses the original runtime event ID throughout Home, utility Activity and Graph. Selecting an evidence member updates the same workspace selection. Structured details render only populated fields. Technical identifiers live under a closed Source metadata expander. Large groups use a bounded virtualized evidence list; sparse events use a small card without blank fields. A filter that excludes the selected event hides its details rather than leaving stale content on screen.

Home defaults to Simple: conversation, current action and at most six major progress groups. Detailed exposes grouped evidence and search; Diagnostic retains raw source events and provenance. The disclosure selector keeps troubleshooting available without making it the default conversation.

The utility panel offers direct Terminal, Changes, Files and Activity buttons: two columns when narrow, four when wider. Ctrl+Shift+1 through 4 select these utilities; Ctrl+grave opens and focuses Terminal. The selected utility and width persist in existing settings. A current-surface selector exposes specialist utilities. Its menu groups work, intelligence and resource surfaces. Runtime views hide their internal navigation when hosted there, avoiding two competing tab rows. Existing resize, pop-out, collapse, terminal sessions, browser and file/change surfaces remain available.

Graph opens with a task overview: current goal, reported agents, major phases and their retained evidence. Workflow map drills into horizontal semantic phases and actor lanes. Semantic placement is not a claim of dependency or chronology. Edges represent reported parent relationships only. Graph selection maps back to retained event IDs. Zoom, pan and the detail preference survive live refreshes. The graph remains bounded, with exact display limits and omitted evidence counts visible in the interface.

The event ledger is still limited to 2,000 events. UI updates remain debounced and details are built only for selection. This is an operational workspace, not a full trace archive. Source provenance, unavailable usage and synthetic fixture labels remain visible where they matter.

## Artifact previews

Preview uses stable observations of declared outputs during a request. Capture runs off the UI thread and checks the recorded file size and timestamp before publishing an immutable copy. An incomplete replacement leaves the last validated checkpoint available. The artifact timeline keeps up to eight versions per file in a local cache bounded to 256 MB. Use Save Copy to export a selected checkpoint under its original filename.

Settings → General → Automatically preview completed artifacts is on by default. The preview opens a single supported result or a file explicitly named in the request. If several files could be primary, or a Side Panel utility is active, the panel offers the result buttons. Other completed outputs remain available beside the selected result and in Files.

- Raster images open as static previews with pan, zoom and comparison. SVG rendering accepts a restricted static subset.
- PDF, DOCX, PPTX and XLSX show bounded text or spreadsheet values. Use Open Native App for layout, drawings and interactive document features.
- STL, OBJ, GLB and glTF (including Draco-compressed files and glTF that keeps its buffers in a separate .bin), FBX 7 and newer, and PLY open in the 3D viewer, textured and animated, with drag to orbit, middle-drag to pan, wheel to zoom and double-click to reset. It is drawn by the system web view, which T-Rex already needs for HTML and PDF previews; on a computer with no web view a built-in renderer still draws STL, OBJ and glTF, without textures or animation. A BLEND file cannot be read directly: it can be converted to a geometry preview by an installed Blender after confirmation, and a converted preview omits materials and animation. STEP, IGES and 3MF open in native tools.
- Supported media uses the installed system decoder. Container validation and playback support vary by format. Unsupported codecs and containers can open in a native player. Large final media can use the local original directly when validation permits.
- Source and HTML files open as read-only text. Open a trusted local application through the Browser utility to interact with it.

See [the terminal architecture](TREX-TERMINAL.md), [runtime security decisions](TREX-RUNTIME.md) and [the identity source](../src/Trex.Desktop/Assets/TREX-IDENTITY.md).

