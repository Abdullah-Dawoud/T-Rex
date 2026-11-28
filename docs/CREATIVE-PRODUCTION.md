# Creative and video production in T-Rex

T-Rex plans and runs advertising and video work through its normal engine: the leader plans, agents execute tasks in the project folder, every output is a registered artifact, and files are checked before a task can complete. Nothing in this feature is specific to one client or one medium.

## Teams

| Team | Role | Tools and projects (optional unless noted) |
|---|---|---|
| Advertising Creative Director | Brief, concept, technique per shot, review | none required |
| Research & Automation | Verified facts about the client and market | existing research tools |
| Copywriting & Marketing | Script with times, narration, headlines, call to action | none required |
| AI Images & Graphic Design | Storyboard frames, campaign graphics, image edits | GIMP, Inkscape, ComfyUI, ImageMagick |
| 3D Modeling & Animation | Scenes, models, renders (only when needed, see below) | Blender, Blender MCP |
| Video Production & Cinematography | Shots, assembly, titles, grade, export | FFmpeg, MoviePy, Remotion, Blender (optional) |
| Voice & Sound Production | Voice-over, music and effects, mix | Piper, FFmpeg |
| Production Quality Assurance & Editing | Probe the final file, inspect frames, fix, re-render | FFmpeg |

Every creative team carries the bundled `tirex-ad-video-workflow` skill (stage order, gates, handoff) and a handoff schema. Each schema ends with two fields, **Produced by (team and task id)** and **Input artifacts used (project-relative paths)**, so provenance travels with the work.

## How the plan is built

The leader writes the plan. For a request to make an ad, video, storyboard or voice-over, or when one of the creative teams is selected, `CreativeProduction` (`src/Trex.Core/Orchestration/CreativeProduction.cs`) adds rules to the leader prompt and checks the plan it returns:

* Plan only the teams the request needs, and say which teams were skipped and why.
* Typical order: director, copywriting, images, optional 3D, then video and voice in parallel, then quality assurance.
* Every task names the artifacts it reads and writes as project-relative paths.
* Never invent client facts; mark creative assumptions.

### When 3D is included

3D work is planned only if one of these is true:

1. The request asks for it: "3D", "three-dimensional", "Blender", "CGI", `.blend`, `.glb`, `.fbx`, or Arabic equivalents. "No 3D", "without 3D" and "2D only" turn it off again.
2. The leader writes a task whose objective starts with `3D-REQUIRED:` followed by a specific reason (at least 20 characters) why 2D cannot deliver an essential asset.

If a plan for a production request contains Blender or 3D work without either, the plan is rejected and the leader gets one repair attempt with the reason. Standard ads use 2D design, images, typography, motion graphics and stills with camera moves, assembled with FFmpeg.

## Tools hub

The projects below are in **Tools > Discover** (GitHub library) with source, license, stars, last push, requirements and concerns. Detection is real: a command on PATH, or the Python module imported by the python on this computer. A project that is not found shows **Available** with its setup steps.

| Domain | Project | License | Notes |
|---|---|---|---|
| Video | [remotion-dev/remotion](https://github.com/remotion-dev/remotion) | Remotion License (source-available) | 75k stars. Company license needed above a size. |
| Video | [Zulko/moviepy](https://github.com/Zulko/moviepy) | MIT | 15k stars. `pip install --user moviepy` |
| Video | [mifi/editly](https://github.com/mifi/editly) | MIT | 5.6k stars, last push May 2025. Needs OpenGL. |
| Video skills | [remotion-dev/skills](https://github.com/remotion-dev/skills) | none declared | 7.9k stars |
| Video MCP | [KyaniteLabs/kinocut](https://github.com/KyaniteLabs/kinocut) | Apache-2.0 | New project, 279 stars |
| Voice | [OHF-Voice/piper1-gpl](https://github.com/OHF-Voice/piper1-gpl) | GPL-3.0 | 6.4k stars. Arabic voices. `pip install --user piper-tts` |
| Voice | [espeak-ng/espeak-ng](https://github.com/espeak-ng/espeak-ng) | GPL-3.0 | 7k stars. Fallback voice. |
| Voice | [hexgrad/kokoro](https://github.com/hexgrad/kokoro) | Apache-2.0 | 10k stars. English; large PyTorch download. |
| Images | [Comfy-Org/ComfyUI](https://github.com/Comfy-Org/ComfyUI) | GPL-3.0 | 148k stars. Models are large. |
| Images MCP | [joenorton/comfyui-mcp-server](https://github.com/joenorton/comfyui-mcp-server) | Apache-2.0 | 412 stars |
| Images | [ImageMagick/ImageMagick](https://github.com/ImageMagick/ImageMagick) | ImageMagick License | 18k stars. `winget install ImageMagick.ImageMagick` |
| 3D MCP | [ahujasid/mcp-for-blender](https://github.com/ahujasid/mcp-for-blender) | MIT | 35.5k stars (formerly blender-mcp) |
| 3D skill | [RobLe3/cc-blender-skill](https://github.com/RobLe3/cc-blender-skill) | MIT | 183 stars |

Existing production programs (Blender, FFmpeg, GIMP, Inkscape, OpenSCAD, FreeCAD) stay under **Programs**. Facts were read from the GitHub API on 2026-11-24 and will drift.

## Artifact checks

Files an agent claims are checked structurally before the task completes (`ArtifactVerifier`): MP4/MOV/M4A (box structure, movie index, tracks, duration; a render killed before it was finalized is rejected), WAV (header, data, silence), JPEG, PNG, STL, OBJ, GLB and BLEND. These checks prove a file is well formed. They do not prove that the picture or the sound is good; the quality assurance team inspects frames and reports what was and was not verified.

## Before the first run

* FFmpeg and ffprobe on PATH (already a Production program).
* Python 3.9+ and `pip install --user piper-tts`, then download a voice, for example `ar_JO-kareem-medium`, from the rhasspy/piper-voices repository. Arabic narration works best with diacritics.
* Optional: MoviePy, ImageMagick, ComfyUI (needs a GPU and several GB of models), Blender (only for 3D requests).
* At least one enabled agent that can edit files and run commands.

## Managed tools (one-click install)

T-Rex keeps its own tool folders under `<data root>\runtimes` (default `%LOCALAPPDATA%\Trex\runtimes`):

* `python-venv` is a Python virtual environment (created with `--system-site-packages`, so packages you installed by hand stay visible). Python tools such as MoviePy, Piper and Kinocut are installed here with `pip`, and probed here first, then in the system Python.
* `tools\npm` is an npm prefix for Node tools such as Editly and the Remotion CLI. Their commands live in `tools\npm\node_modules\.bin`.
* Skills (for example the Remotion and Blender skills) are downloaded from their GitHub repository and registered in T-Rex's skills folder.
* Programs with a package-manager route (ImageMagick, eSpeak NG, FFmpeg) are installed with `winget`, then verified.

The managed folders are put first on the PATH of every agent run, so an agent that runs `python` or `editly` uses exactly what Install put there and what Re-check probed.

After every install job T-Rex runs the same probe as Re-check. A job that cannot find the tool ends as **Failed** with the real reason (what was searched, or what Python said when it tried to import the module). "Installed" is never shown on a card while the probe says "Not installed". "I installed it" counts only for projects that T-Rex cannot check.

Only heavy desktop apps and GPU engines (ComfyUI, VoiceStudio, Blender itself, Kokoro with PyTorch) keep an "Install guide".

## Auto (Smart Multi-Team) and Full Access

* The Team picker starts on **Auto (Smart Multi-Team)**. For each request T-Rex combines the teams it needs: for an ad with 3D, an Arabic voice-over and a video edit it uses Creative Director, 3D, Video, Voice & Sound and Quality Assurance. 3D is added only when the request asks for it. The choice is rule-based and free of cost, and the leader's brief lists the chosen and the skipped teams. Picking a team by hand turns Auto off.
* **Full Access** reaches every executor task of the plan, for every provider (`ExecutionAccess`). For Antigravity it selects the sandboxed workspace mode (`--sandbox --mode auto`) even when skills are supplied and even for a verification task that lists no output file but runs ffprobe. Planning calls, reviews and direct answers stay read-only. A request to make an ad, video, voice-over or storyboard is classified as work to do, never as a read-only question.
