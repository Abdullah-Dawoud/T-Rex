# Third-party notices

This inventory records third-party components referenced by the current T-Rex/Trex checkout. It does not prove that every listed component appears in a T-Rex release package. Verify each produced package and include its applicable notices before distribution. Each component remains under its own licence; source projects are linked below.

| Component | Version | Licence | Source |
| --- | --- | --- | --- |
| .NET runtime and base class libraries | 10.0 | MIT | https://github.com/dotnet/runtime |
| Avalonia (Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Win32, Avalonia.Native, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.Remote.Protocol) | 12.1.3 | MIT | https://github.com/AvaloniaUI/Avalonia |
| Avalonia.Angle.Windows.Natives (ANGLE) | as referenced by Avalonia 12.1.3 | BSD-3-Clause | https://github.com/AvaloniaUI/angle, https://chromium.googlesource.com/angle/angle |
| SkiaSharp and native assets (Skia) | as referenced by Avalonia 12.1.3 | MIT (SkiaSharp), BSD-3-Clause (Skia) | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp and native assets (HarfBuzz) | as referenced by Avalonia 12.1.3 | MIT (HarfBuzzSharp), Old MIT (HarfBuzz) | https://github.com/mono/SkiaSharp, https://github.com/harfbuzz/harfbuzz |
| MicroCom.Runtime | as referenced by Avalonia 12.1.3 | MIT | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol | as referenced by Avalonia 12.1.3 | MIT | https://github.com/tmds/Tmds.DBus |
| Inter font (Avalonia.Fonts.Inter) | 12.1.3 | SIL Open Font License 1.1 | https://github.com/rsms/inter |
| Avalonia.Controls.WebView (uses the system web engine: WebView2, WKWebView or WebKitGTK; none is shipped with T-Rex) | 12.1.0 | MIT | https://avaloniaui.net/ |

Used only to build and test T-Rex, not shipped: xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT), Avalonia.BuildServices (build-time only; T-Rex's scripts opt out of its telemetry).

## Bundled 3D viewer

`src/Trex.Desktop/Assets/mesh-viewer/` carries a page and the scripts it loads. The page is served from this computer by the app's own loopback server and drawn by the system web view. Nothing is fetched from a network or a CDN at run time, and every file below is free and open source with no paid tier.

| Component | Version | Licence | Source | Licence text in the checkout |
| --- | --- | --- | --- | --- |
| three.js, and the example loaders it is used with (GLTFLoader, DRACOLoader, STLLoader, OBJLoader, PLYLoader, FBXLoader, OrbitControls, RoomEnvironment, BufferGeometryUtils, SkeletonUtils, NURBSCurve, NURBSUtils) | r187 (npm 0.187.0) | MIT | https://github.com/mrdoob/three.js | `Assets/mesh-viewer/LICENSE-three.txt` |
| fflate (bundled inside three.js examples; reads compressed FBX) | as shipped with r187 | MIT | https://github.com/101arrowz/fflate | `Assets/mesh-viewer/LICENSE-fflate.txt` |
| Draco decoder (`draco_decoder.wasm`, `draco_wasm_wrapper.js`), used for Draco-compressed glTF | as shipped with r187 examples | Apache-2.0 | https://github.com/google/draco | `Assets/mesh-viewer/LICENSE-draco.txt` |

The scripts were copied unmodified except for their import paths, which are relative to this folder instead of the bare `three` package name, because the page has no bundler or import map. Removing `Assets/mesh-viewer/vendor/draco/` leaves the viewer working for every format except Draco-compressed glTF, which then reports that it is compressed.

## Skills

Phase 2 runtime additions: Microsoft.ML.OnnxRuntime/Managed 1.31.0 (MIT, [source and bundled notices](https://github.com/microsoft/onnxruntime)); Microsoft.ML.Tokenizers 2.0.1 (MIT, [source](https://github.com/dotnet/machinelearning)); Microsoft.CodeAnalysis.CSharp/Common 5.9.0 (MIT, [source](https://github.com/dotnet/roslyn)). Tokenizer dependencies include Google.Protobuf (BSD-3-Clause). Preserve the packages' upstream notices when distributing native binaries.

Model artifacts downloaded only into ignored local evaluation folders are not included in tracked source or automatically distributed. The evaluated multilingual MiniLM model has an Apache-2.0 model license; multilingual E5-small has an MIT model license. Any future model bundle distribution must include its pinned model/tokenizer notices and upstream license text.

T-Rex ships a catalog (`src/Trex.Core/Skills/skills-catalog.json`) that describes third-party skills; it does not contain their files. Skills are downloaded from their original repositories only when the user installs them, and remain under their own licences, shown on each skill card: obra/superpowers (MIT), openai/skills (Apache-2.0), anthropics/skills (Apache-2.0 for the skills listed), Microsoft Playwright MCP (Apache-2.0), Chrome DevTools MCP (Apache-2.0), Upstash Context7 MCP (MIT), Model Context Protocol reference servers (MIT), GitHub MCP Server (MIT).

## External programs

The Windows user terminal adds the following MIT-licensed packages (explicitly
approved for this local review build). Preserve their package notices and native
binary licenses when distributing:

| Component | Restored version | Source |
| --- | --- | --- |
| Iciclecreek.Avalonia.Terminal | 4.1.1 | https://github.com/tomlm/Iciclecreek.Avalonia.Terminal |
| Porta.Pty | 2.2.3 | https://github.com/tomlm/Porta.Pty |
| XTerm.NET | 3.0.0 | https://github.com/tomlm/XTerm.NET |
| Microsoft.Windows.Console.ConPTY (`conpty.dll`, `OpenConsole.exe`) | 1.24.260710001 | https://github.com/microsoft/terminal |
| SkiaSharp.HarfBuzz | 3.119.4 | https://github.com/mono/SkiaSharp |
| Unicode.net | 2.0.0 | https://github.com/neosmart/unicode.net |
| Wcwidth | 4.0.1 | https://github.com/spectreconsole/wcwidth |

The resulting graph uses HarfBuzzSharp managed and Windows/macOS native assets
8.3.1.5; Linux/WebAssembly assets remain 8.3.1.3. HarfBuzzSharp uses MIT and
underlying HarfBuzz uses Old MIT, as listed above. SkiaSharp remains 3.119.4;
Avalonia remains 12.1.3. The local package cache is ignored and is not source code.

T-Rex starts, but does not include, programs the user installed: the agent CLIs (Codex, Antigravity, Claude Code, Gemini CLI), Ollama, Git, and on macOS/Linux the system tools `security`, `osascript`, `open`, `secret-tool`, `notify-send` and `xdg-open`.

## Code from other projects

The reviewed Caveman General skill is bundled from Microsoft HVE Core at commit `854593cab3f35b3c57035c88794b705b4b64e6a0` under the MIT License. Its unmodified skill text and complete upstream license are retained in `src/Trex.Core/Skills/Reviewed/caveman-hve/`. Copyright (c) Microsoft Corporation. Source: https://github.com/microsoft/hve-core/tree/854593cab3f35b3c57035c88794b705b4b64e6a0/.github/skills/experimental/caveman. This is a separate publisher and version from other Caveman skills. Installing the bundled reviewed version remains an explicit user action.

Competitor projects reviewed for [reports/competitive-analysis.md](reports/competitive-analysis.md) were studied for features only.

The T-Rex brand images originate from user-supplied JPEGs. The active transparent PNG is a background-extraction edit of the replacement supplied on 2026-11-03; see `src/Trex.Desktop/Assets/TREX-IDENTITY.md` for provenance. Creator and public redistribution rights remain unverified. This notice is not a license grant. See [the T-Rex release-readiness report](reports/trex-product-recovery-release-readiness.md).

## Bundled Spec Kit files

`src/Trex.Core/Skills/Reviewed/spec-kit/` carries GitHub's Spec Kit command texts and document templates, copied unmodified from
`github/spec-kit` at commit 80556f5d4e9c12ae1d0ea99118ce8d28495245b3 (2026-12-08), under the MIT licence reproduced in `LICENSE`. The
`SKILL.md` in that folder is T-Rex's own entry point that says where those files are and in what order the steps run; it is not GitHub's
text. Every vendored file is pinned by size and SHA-256 in `package.json` beside them, and a copy that does not match is refused before it is
installed. Component: Spec Kit, MIT, https://github.com/github/spec-kit.

## T-Rex (Spino)

| Component | Version | Licence | Source |
| --- | --- | --- | --- |
| Silero VAD model (`silero_vad_16k_op15.onnx`, embedded in Trex.Core) | 6.3 | MIT (`src/Trex.Core/Spino/Models/SILERO-LICENSE.txt`) | https://github.com/snakers4/silero-vad |
| NAudio.WinMM, NAudio.Core | 2.2.1 | MIT | https://github.com/naudio/NAudio |
| Vosk (wake word, optional) and its small English model | 0.3.45 / 0.15 | Apache-2.0 | https://github.com/alphacep/vosk-api |
| uiautomation (Python, Windows control) | 2.x | Apache-2.0 | https://github.com/yinkaisheng/Python-UIAutomation-for-Windows |
| Pillow (Python, screen grabs) | 10+ | MIT-CMU | https://github.com/python-pillow/Pillow |
| pypdf (Python, text of PDF files) | 7.x | BSD-3-Clause | https://github.com/py-pdf/pypdf |
| resvg-py (Python, paints SVG pictures; contains resvg) | 0.5 | MIT (resvg: Apache-2.0 or MIT) | https://github.com/baseplate-admin/resvg-py |
| Python embeddable build (T-Rex package) | 3.12 | PSF License | https://www.python.org |
| Model Context Protocol Python SDK (`mcp`) | 1.x | MIT | https://github.com/modelcontextprotocol/python-sdk |

spino-tools started from parts of amrokld/Agent-System (MIT); see `spino-tools/NOTICE.md`.
