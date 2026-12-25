namespace Trex.Core.Integrations;

/// <summary>What kind of thing an upstream project is. It decides how T-Rex can honestly present and connect it.</summary>
public enum IntegrationKind
{
    /// <summary>Instructions or plugins an agent loads (skills, rulesets).</summary>
    AgentPlugin,
    /// <summary>A command-line tool agents call.</summary>
    CliTool,
    /// <summary>A local server exposing an OpenAI-compatible endpoint that T-Rex can use as a model endpoint.</summary>
    ModelGateway,
    /// <summary>A desktop application the user runs next to T-Rex.</summary>
    DesktopApp,
    /// <summary>A web service the user hosts (usually with Docker) and reaches through its web interface or API.</summary>
    SelfHostedService,
}

/// <summary>How T-Rex performs the installation. Nothing runs without an explicit click.</summary>
public enum IntegrationInstall
{
    /// <summary>T-Rex runs a fixed command after the user confirms it, with progress, cancel and a log.</summary>
    Command,
    /// <summary>The project's own README or release page is the supported route. T-Rex opens it and tracks the result.</summary>
    Guided,
}

/// <summary>One upstream project. Facts come from the GitHub repository API and README on the date in <see cref="CheckedOn"/>.</summary>
public sealed record IntegrationEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Repository { get; init; }
    public required string Category { get; init; }
    public required IntegrationKind Kind { get; init; }
    public required string Description { get; init; }
    public required string License { get; init; }
    public IReadOnlyList<string> Dependencies { get; init; } = [];
    public string Requirements { get; init; } = "";
    public bool NeedsApiKey { get; init; }
    public bool NeedsDocker { get; init; }
    public string Interfaces { get; init; } = "";
    /// <summary>Privacy and security points to read before installing.</summary>
    public string Concerns { get; init; } = "";
    /// <summary>Verified fact about identity or naming that the name alone does not show.</summary>
    public string IdentityNote { get; init; } = "";
    public IntegrationInstall Install { get; init; } = IntegrationInstall.Guided;
    public string InstallUrl { get; init; } = "";
    public string InstallFile { get; init; } = "";
    public IReadOnlyList<string> InstallArguments { get; init; } = [];
    public string UninstallFile { get; init; } = "";
    public IReadOnlyList<string> UninstallArguments { get; init; } = [];
    /// <summary>Command name that proves the project is installed, when it has one.</summary>
    public string Executable { get; init; } = "";
    /// <summary>Python module that proves a Python library is installed. T-Rex checks it with the python on this computer; nothing is assumed.</summary>
    public string PythonModule { get; init; } = "";
    /// <summary>PyPI package T-Rex installs into its own Python environment (runtimes\python-venv). Its name is used to remove it.</summary>
    public string PipPackage { get; init; } = "";
    /// <summary>The exact version of <see cref="PipPackage"/> that <see cref="PipRequirements"/> pins.</summary>
    public string PipVersion { get; init; } = "";
    /// <summary>
    /// The requirements file pip installs with --require-hashes: the package and every dependency at an exact version, each with the SHA-256 of
    /// every file pip may download. pip refuses any file whose hash is not listed.
    /// </summary>
    public string PipRequirements { get; init; } = "";
    /// <summary>npm packages T-Rex installs into its own folder for this entry (runtimes\tools\npm\&lt;id&gt;). Shown to the user.</summary>
    public IReadOnlyList<string> NpmPackages { get; init; } = [];
    /// <summary>The package.json T-Rex writes for <see cref="NpmPackages"/>: exact versions only.</summary>
    public string NpmManifest { get; init; } = "";
    /// <summary>The package-lock.json npm ci installs from. Every package carries its integrity hash; npm refuses a download that does not match.</summary>
    public string NpmLock { get; init; } = "";
    /// <summary>Folders of this repository (each holds a SKILL.md) that T-Rex downloads and registers as skills.</summary>
    public IReadOnlyList<string> SkillFolders { get; init; } = [];
    /// <summary>The full commit hash the skill folders are read from. A branch name is never accepted.</summary>
    public string SkillRef { get; init; } = "";
    /// <summary>winget package id for a program T-Rex installs with the system package manager.</summary>
    public string WingetId { get; init; } = "";
    /// <summary>The exact winget package version. winget checks the installer against the SHA-256 in that version's manifest.</summary>
    public string WingetVersion { get; init; } = "";
    /// <summary>
    /// Words that identify this project as an MCP server in a configuration (name, command, arguments or address). A non-empty list makes the entry
    /// an MCP server: T-Rex links it into its own MCP list after installing, and counts it as present when T-Rex or any connected agent
    /// (OpenCode, Claude Code, Antigravity, Codex, Gemini, Cursor, VS Code) already has it configured.
    /// </summary>
    public IReadOnlyList<string> McpMatch { get; init; } = [];
    /// <summary>Arguments T-Rex gives the server's command when it links it.</summary>
    public IReadOnlyList<string> McpArguments { get; init; } = [];
    public bool IsMcpServer => McpMatch.Count > 0;
    /// <summary>T-Rex installs and checks this entry itself, in its own folders.</summary>
    public bool Managed => PipPackage.Length > 0 || NpmPackages.Count > 0 || SkillFolders.Count > 0 || WingetId.Length > 0;
    /// <summary>T-Rex can prove by itself whether the project is present (a command, a Python module, registered skills or a configured MCP server).</summary>
    public bool Probeable => Executable.Length > 0 || PythonModule.Length > 0 || SkillFolders.Count > 0 || McpMatch.Count > 0;
    /// <summary>T-Rex can remove what it installed (managed packages, its skills) or run the entry's own uninstall command.</summary>
    public bool CanUninstall => UninstallFile.Length > 0 || PipPackage.Length > 0 || NpmPackages.Count > 0 || SkillFolders.Count > 0;
    /// <summary>The install step as shown to the user.</summary>
    public string InstallCommandText =>
        PipPackage.Length > 0 ? "pip install --require-hashes -r " + Id + ".requirements.txt  (" + PipPackage + (PipVersion.Length > 0 ? " " + PipVersion : "") + " and its pinned dependencies, into T-Rex's Python environment)"
        : NpmPackages.Count > 0 ? "npm ci --ignore-scripts  (" + string.Join(", ", NpmPackages) + " from a pinned package-lock.json, into T-Rex's tools folder)"
        : WingetId.Length > 0 ? "winget install --id " + WingetId + (WingetVersion.Length > 0 ? " --version " + WingetVersion : "") + " --exact"
        : SkillFolders.Count > 0 ? "download " + SkillFolders.Count + " skill folder(s) from " + Repository + " at commit " + SkillRef + " and register them"
        : InstallFile + " " + string.Join(' ', InstallArguments);
    /// <summary>Teams (by id) this project genuinely helps, each with the reason shown to the user.</summary>
    public IReadOnlyDictionary<string, string> TeamReasons { get; init; } = new Dictionary<string, string>();
    public string Stars { get; init; } = "";
    public string LastPush { get; init; } = "";
    public string CheckedOn { get; init; } = "2026-11-24";
    public string RepositoryUrl => "https://github.com/" + Repository;
}

/// <summary>The 15 requested projects, each resolved to its upstream repository and classified by what it really is.</summary>
public static class IntegrationCatalog
{
    private static IReadOnlyDictionary<string, string> Teams(params (string Team, string Reason)[] items) => items.ToDictionary(item => item.Team, item => item.Reason);

    public static IReadOnlyList<IntegrationEntry> All { get; } =
    [
        new()
        {
            Id = "freellmapi", Name = "FreeLLMAPI", Repository = "tashfeenahmed/freellmapi", Category = "Model gateway", Kind = IntegrationKind.ModelGateway,
            Description = "One OpenAI-compatible local endpoint in front of many providers' free tiers, with automatic failover.",
            License = "MIT", Dependencies = ["Node.js 20+ (or Docker)"], Requirements = "Runs on this computer (port 3001). You add each provider's own free API key in its dashboard. Afterwards add http://localhost:3001/v1 as a model endpoint in T-Rex.",
            NeedsApiKey = true, Interfaces = "OpenAI-compatible /v1 API and a web dashboard",
            Concerns = "Prompts are forwarded to whichever free provider answers, and free tiers can log or train on them. Pooling free-tier keys may break a provider's terms. Use it for non-sensitive work only.",
            Stars = "56.8k", LastPush = "2026-11-22",
            InstallUrl = "https://github.com/tashfeenahmed/freellmapi#readme",
        },
        new()
        {
            Id = "lemo-opuscar", Name = "Lemo Opuscar", Repository = "lemomo-ai/lemo-opuscar", Category = "Video", Kind = IntegrationKind.AgentPlugin,
            Description = "A toolbox of film styles rendered in code for Claude Code: each style is a reusable prompt plus a sample film.",
            License = "Custom (GitHub reports no standard license; read the LICENSE and LICENSES folders first)", Dependencies = ["Node.js", "Claude Code"],
            Requirements = "Claude Code plugin. Frames are rendered by code, so no video-generation model or key is needed.",
            Interfaces = "Claude Code plugin and prompts", Concerns = "Non-standard license terms: check them before using films commercially.",
            IdentityNote = "Resolved from the name 'Lemo Opuscar' to the repository lemomo-ai/lemo-opuscar.",
            Stars = "20.0k", LastPush = "2026-11-20", InstallUrl = "https://github.com/lemomo-ai/lemo-opuscar#readme",
            TeamReasons = Teams(("advertising-marketing", "Reusable film styles drawn in code, with no paid video model needed.")),
        },
        new()
        {
            Id = "ponytail", Name = "Ponytail", Repository = "DietrichGebert/ponytail", Category = "Coding quality", Kind = IntegrationKind.AgentPlugin,
            Description = "A ruleset and plugin that pushes coding agents toward smaller, simpler code (reuse first, then the standard library, then a dependency).",
            License = "MIT", Dependencies = ["Node.js (lifecycle hooks)"], Requirements = "Works with Claude Code, Codex, Copilot CLI, OpenCode, Gemini CLI and rule-file editors.",
            Interfaces = "Agent plugin, hooks and rules files",
            Concerns = "It runs Node hooks when an agent starts and injects instructions into every run. Read the hooks before enabling it. Its '80-94% less code' figure is the author's own benchmark and is disputed in the repository's issues.",
            IdentityNote = "Several unrelated repositories share the name; this is DietrichGebert/ponytail.",
            Stars = "197k", LastPush = "2026-11-22", InstallUrl = "https://github.com/DietrichGebert/ponytail#readme",
            TeamReasons = Teams(("software-builder", "Keeps agent-written code small and reuses existing code before adding dependencies.")),
        },
        new()
        {
            Id = "agent-reach", Name = "Agent Reach", Repository = "Panniantong/Agent-Reach", Category = "Research", Kind = IntegrationKind.CliTool,
            Description = "A command-line tool that lets agents read and search public sites such as Twitter/X, Reddit, YouTube and GitHub. Installs only the channels you pick.",
            License = "MIT", Dependencies = ["Python 3.10+", "pip", "per-channel tools (gh, xreach, Jina Reader)"],
            Requirements = "Some channels need your own browser cookies or accounts. After installing, run 'agent-reach install --env=auto' yourself to choose channels.",
            Interfaces = "CLI (agent-reach) and an agent skill",
            Concerns = "Cookie-based channels use your logged-in sessions. Use throwaway accounts where possible. Platform terms may restrict automated reading.",
            // The PyPI package named "agent-reach" is a different project (jgalea/agent-reach); the upstream README warns not to install it from PyPI.
            // So T-Rex never installs it by name and opens the upstream install guide instead.
            Install = IntegrationInstall.Guided, Executable = "agent-reach",
            InstallUrl = "https://github.com/Panniantong/Agent-Reach#readme", Stars = "114k", LastPush = "2026-11-22",
            TeamReasons = Teams(("research-lab", "Lets research agents read social and video sources that plain web fetch cannot."),
                ("marketing-growth", "Reads competitor posts and community threads for market research.")),
        },
        new()
        {
            Id = "openmontage", Name = "OpenMontage", Repository = "OpenMontageInc/OpenMontage", Category = "Video", Kind = IntegrationKind.AgentPlugin,
            Description = "Agentic video production: 12 pipelines and 100+ agent skills that turn the coding agent you already run into the director.",
            License = "AGPL-3.0", Dependencies = ["Python 3.10+", "Node.js 18+", "FFmpeg", "an AI coding agent"],
            Requirements = "Clone the repository and run its setup. It can render without paid keys; stock and generation services are optional.",
            Interfaces = "Agent skills, local Backlot dashboard", Concerns = "AGPL-3.0: network use of modified code carries source obligations. Large dependency download.",
            IdentityNote = "The original calesthio/OpenMontage now redirects to OpenMontageInc/OpenMontage; many forks exist.",
            Stars = "82.5k", LastPush = "2026-11-16", InstallUrl = "https://github.com/OpenMontageInc/OpenMontage#readme",
            TeamReasons = Teams(("advertising-marketing", "A full storyboard-to-render pipeline the video team's agents can direct.")),
        },
        new()
        {
            Id = "open-higgsfield", Name = "Open Higgsfield", Repository = "Anil-matcha/Open-Generative-AI", Category = "Images & video", Kind = IntegrationKind.SelfHostedService,
            Description = "A self-hosted studio with one prompt bar for many image and video models (an open alternative to Higgsfield).",
            License = "MIT", Dependencies = ["Node.js"], Requirements = "Runs locally as a web app. Generation uses model APIs, so provider keys are required.",
            NeedsApiKey = true, Interfaces = "Web interface",
            Concerns = "Prompts and images go to the model APIs you connect. Forks of this project exist with different code; install only from the repository above.",
            IdentityNote = "The repository was Anil-matcha/Open-Higgsfield-AI and is now Anil-matcha/Open-Generative-AI. Similar names (Autom8AI, avabbbb and others) are forks, some tied to the paid Muapi.ai service.",
            Stars = "35.8k", LastPush = "2026-11-21", InstallUrl = "https://github.com/Anil-matcha/Open-Generative-AI#readme",
            TeamReasons = Teams(("graphic-design-photo", "One interface over many image models, outside the agents' own tools."), ("advertising-marketing", "Short generated clips to combine with scripted video.")),
        },
        new()
        {
            Id = "voicestudio", Name = "VoiceStudio", Repository = "debpalash/VoiceStudio", Category = "Audio", Kind = IntegrationKind.DesktopApp,
            Description = "A local-first voice app: voice cloning and design, video dubbing, dictation, transcription and audiobooks.",
            License = "AGPL-3.0", Dependencies = ["Prebuilt app for Windows, macOS and Linux", "local speech models (large downloads)"],
            Requirements = "Runs on this computer. Model downloads are large; the size is not stated in the repository listing, so check before installing.",
            Interfaces = "Desktop app", Concerns = "Voice cloning can imitate real people. Use only voices you have permission to clone. The project is labelled beta.",
            IdentityNote = "Other projects share the name VoiceStudio (a PyPI toolkit, a Gitee project); this is debpalash/VoiceStudio.",
            Stars = "117k", LastPush = "2026-11-23", InstallUrl = "https://github.com/debpalash/VoiceStudio/releases",
            TeamReasons = Teams(("advertising-marketing", "Local voice-over and dubbing for videos without sending audio to a cloud service."),
                ("local-private", "Speech work that stays on this computer.")),
        },
        new()
        {
            Id = "openseo", Name = "OpenSEO", Repository = "every-app/open-seo", Category = "Marketing", Kind = IntegrationKind.SelfHostedService,
            Description = "An open alternative to Semrush and Ahrefs: keyword research, rank tracking, backlinks and site audits, with an MCP server and agent skills.",
            License = "MIT", Dependencies = ["Docker (self-hosting)", "DataForSEO account"], Requirements = "Self-host with Docker and add a DataForSEO API key. You pay DataForSEO for usage, not a subscription.",
            NeedsApiKey = true, NeedsDocker = true, Interfaces = "Web interface, MCP server, agent skills",
            Concerns = "Your keyword and domain lists go to DataForSEO. A managed version at openseo.so exists; it is a separate hosted service.",
            Stars = "28.6k", LastPush = "2026-11-20", InstallUrl = "https://github.com/every-app/open-seo#readme",
            TeamReasons = Teams(("marketing-growth", "Real keyword, ranking and audit data for marketing agents instead of guesses.")),
        },
        new()
        {
            Id = "appflowy", Name = "AppFlowy", Repository = "AppFlowy-IO/AppFlowy", Category = "Workspace", Kind = IntegrationKind.DesktopApp,
            Description = "An open workspace for notes, wikis and projects (a Notion alternative) with optional AI.",
            License = "AGPL-3.0 (client)", Dependencies = ["Desktop client download"], Requirements = "The desktop client runs locally. Team sync uses AppFlowy Cloud.",
            Interfaces = "Desktop app", Concerns = "The current self-hosted server is distributed under a separate commercial, per-server license; the open AGPL server repository is archived. Unofficial images that remove its limits are a licensing risk.",
            Stars = "79.4k", LastPush = "2026-11-15", InstallUrl = "https://github.com/AppFlowy-IO/AppFlowy#readme",
            TeamReasons = Teams(("document-office", "A local workspace for notes and documents that agents can help draft.")),
        },
        new()
        {
            Id = "openwhispr", Name = "OpenWhispr", Repository = "OpenWhispr/openwhispr", Category = "Dictation", Kind = IntegrationKind.DesktopApp,
            Description = "Voice-to-text dictation with local models (Nvidia Parakeet, Whisper) or your own cloud keys.",
            License = "MIT (desktop client; its cloud service is separate)", Dependencies = ["Desktop app", "local speech model download"],
            Requirements = "Microphone access. Cloud mode needs your own API key.", Interfaces = "Desktop app",
            Concerns = "Records your microphone. In cloud mode, audio goes to the provider you choose. Local mode keeps it on this computer.",
            IdentityNote = "Similar names (open-wispr, OpenWhisper) are different projects; this is OpenWhispr/openwhispr.",
            Stars = "12.0k", LastPush = "2026-11-23", InstallUrl = "https://github.com/OpenWhispr/openwhispr/releases",
            TeamReasons = Teams(("document-office", "Dictate drafts and notes instead of typing them."), ("local-private", "Local speech-to-text that never leaves this computer.")),
        },
        new()
        {
            Id = "openproject", Name = "OpenProject", Repository = "opf/openproject", Category = "Project management", Kind = IntegrationKind.SelfHostedService,
            Description = "Open source project management: work packages, Gantt charts, boards and time tracking, with a REST API.",
            License = "GPL-3.0", Dependencies = ["Docker (recommended)", "PostgreSQL"], Requirements = "Self-host with Docker, or use a hosted plan. Agents reach it through its API v3 with an API key.",
            NeedsDocker = true, NeedsApiKey = true, Interfaces = "Web interface, REST API v3",
            Concerns = "Community MCP servers for OpenProject exist but are third-party and were not reviewed. Give an agent a limited-role API key.",
            Stars = "17.6k", LastPush = "2026-11-23", InstallUrl = "https://www.openproject.org/docs/installation-and-operations/",
            TeamReasons = Teams(("architecture-bim", "Schedules and tracks multi-trade engineering and construction work packages."), ("devops-release", "Tracks release work and dependencies.")),
        },
        new()
        {
            Id = "cal-diy", Name = "Cal.diy", Repository = "calcom/cal.diy", Category = "Scheduling", Kind = IntegrationKind.SelfHostedService,
            Description = "The MIT community edition of Cal.com: self-hosted booking pages and calendar scheduling.",
            License = "MIT", Dependencies = ["Node.js", "PostgreSQL", "Docker image available"], Requirements = "Self-hosted web app with a database. Calendar connections need your own OAuth credentials.",
            NeedsDocker = true, Interfaces = "Web interface, API v2",
            Concerns = "The README recommends it for personal, non-production use only. Cal.com itself is now closed source and contributions here do not reach it.",
            IdentityNote = "Cal.diy is the community edition of Cal.com, not Cal.com itself.",
            Stars = "50.3k", LastPush = "2026-11-13", InstallUrl = "https://github.com/calcom/cal.diy#readme",
        },
        new()
        {
            Id = "chatwoot", Name = "Chatwoot", Repository = "chatwoot/chatwoot", Category = "Customer support", Kind = IntegrationKind.SelfHostedService,
            Description = "Open source live chat, email and omni-channel support desk (an alternative to Intercom and Zendesk).",
            License = "MIT core with a separate enterprise folder (GitHub reports 'Other')", Dependencies = ["Docker Compose", "PostgreSQL", "Redis"],
            Requirements = "Self-host with Docker Compose. Agents use its API with an access token.", NeedsDocker = true, NeedsApiKey = true,
            Interfaces = "Web interface, REST API; community MCP servers (third-party, not reviewed)",
            Concerns = "Holds customer conversations and personal data. Self-hosting makes you responsible for securing and backing it up.",
            Stars = "40.4k", LastPush = "2026-11-23", InstallUrl = "https://www.chatwoot.com/docs/self-hosted",
            TeamReasons = Teams(("marketing-growth", "Customer conversations show what the market asks for; agents can draft replies for review.")),
        },
        new()
        {
            Id = "cap", Name = "Cap", Repository = "CapSoftware/Cap", Category = "Screen recording", Kind = IntegrationKind.DesktopApp,
            Description = "An open source Loom alternative for beautiful, shareable screen recordings.",
            License = "AGPL-3.0, with MIT for the cap-camera and scap crates", Dependencies = ["Desktop app download"],
            Requirements = "Records locally. Sharing uses Cap Cloud or your own storage.", Interfaces = "Desktop app, web sharing",
            Concerns = "Records screen and microphone. Cloud sharing uploads recordings to Cap Cloud or the storage you configure.",
            IdentityNote = "Many forks and unrelated 'Cap' repositories exist; this is CapSoftware/Cap.",
            Stars = "25.4k", LastPush = "2026-11-23", InstallUrl = "https://github.com/CapSoftware/Cap/releases",
            TeamReasons = Teams(("advertising-marketing", "Quick screen-recorded demos and walkthroughs to feed into video work.")),
        },
        new()
        {
            Id = "floorplan", Name = "Floorplan", Repository = "haydenschmitty/floorplan", Category = "Codebase understanding", Kind = IntegrationKind.AgentPlugin,
            Description = "An interactive, plain-English map of your codebase, drawn by Claude or Codex.",
            License = "MIT", Dependencies = ["Claude Code or Codex"], Requirements = "Runs through the coding agent you already use.", Interfaces = "Agent skill and a generated interactive map",
            Concerns = "It reads your whole codebase through the agent; the same privacy rules as the agent apply.",
            IdentityNote = "'Floorplan' is ambiguous. This is the most-starred match and fits a software team. It is not a CAD or building floor-plan tool; the building-plan projects found (for example kobinkempe/floorplan-agent-skill, 1 star, no license) were too small to recommend.",
            Stars = "6.3k", LastPush = "2026-11-16", InstallUrl = "https://github.com/haydenschmitty/floorplan#readme",
            TeamReasons = Teams(("software-builder", "Gives agents and reviewers a shared map of how the app fits together.")),
        },
        // ------------------------------------------------------------------ creative production (checked on GitHub 2026-11-24)
        new()
        {
            Id = "moviepy", Name = "MoviePy", Repository = "Zulko/moviepy", Category = "Video", Kind = IntegrationKind.CliTool,
            Description = "Python library for programmatic video editing: cuts, compositing, titles, audio and export through FFmpeg.",
            License = "MIT", Dependencies = ["Python 3.9+", "FFmpeg"], Requirements = "Pure Python on top of FFmpeg. No GPU or account needed.",
            Interfaces = "Python API", Concerns = "Runs Python code agents write; keep it inside the project folder.",
            Install = IntegrationInstall.Command, PipPackage = "moviepy", PipVersion = "2.2.1", PipRequirements = IntegrationPins.Text("moviepy.requirements.txt"), PythonModule = "moviepy",
            Stars = "15.2k", LastPush = "2026-08-26",
            InstallUrl = "https://github.com/Zulko/moviepy#readme",
            TeamReasons = Teams(("video-cinematography", "Scriptable cuts, overlays and titles when an editing job needs code."), ("advertising-marketing", "Quick short-form variants from existing clips.")),
        },
        new()
        {
            Id = "editly", Name = "Editly", Repository = "mifi/editly", Category = "Video", Kind = IntegrationKind.CliTool,
            Description = "Declarative command-line video editing: describe clips, images, titles, transitions and audio in JSON and render.",
            License = "MIT", Dependencies = ["Node.js", "FFmpeg"], Requirements = "Needs Node.js and FFmpeg on PATH. Rendering uses OpenGL, so a headless session without a GPU context can fail.",
            Interfaces = "CLI (editly) and Node API", Concerns = "The last repository push was in May 2025; check that it still builds with your Node version.",
            Install = IntegrationInstall.Command, NpmPackages = ["editly"], NpmManifest = IntegrationPins.Text("editly.package.json"), NpmLock = IntegrationPins.Text("editly.package-lock.json"), Executable = "editly",
            Stars = "5.6k", LastPush = "2025-05-12",
            InstallUrl = "https://github.com/mifi/editly#readme",
            TeamReasons = Teams(("video-cinematography", "A plain JSON edit description an agent can write, review and re-render.")),
        },
        new()
        {
            Id = "remotion", Name = "Remotion", Repository = "remotion-dev/remotion", Category = "Video", Kind = IntegrationKind.CliTool,
            Description = "Make videos programmatically with React: animated titles, data-driven scenes and motion graphics rendered to MP4.",
            License = "Remotion License (source-available)", Dependencies = ["Node.js 18+", "FFmpeg is bundled", "Chromium downloaded on first render"],
            Requirements = "Create a project with npx create-video. A first render downloads a headless browser.",
            Interfaces = "CLI (npx remotion) and React API",
            Install = IntegrationInstall.Command, NpmPackages = ["@remotion/cli", "remotion", "react", "react-dom"], NpmManifest = IntegrationPins.Text("remotion.package.json"), NpmLock = IntegrationPins.Text("remotion.package-lock.json"), Executable = "remotion",
            Concerns = "Not an OSI open-source license: free for individuals and small teams, a company license is required for larger companies. Read the license before commercial use.",
            IdentityNote = "GitHub reports the license as NOASSERTION because it is Remotion's own license text.",
            Stars = "75.2k", LastPush = "2026-11-23", InstallUrl = "https://github.com/remotion-dev/remotion#readme",
            TeamReasons = Teams(("video-cinematography", "The most used programmatic motion-graphics framework."), ("advertising-marketing", "Template-driven ad variants.")),
        },
        new()
        {
            Id = "remotion-skills", Name = "Remotion agent skills", Repository = "remotion-dev/skills", Category = "Video", Kind = IntegrationKind.AgentPlugin,
            Description = "Official skills that teach coding agents how to build Remotion videos correctly.",
            License = "No license file in the repository", Dependencies = ["Remotion project", "an AI coding agent"],
            Requirements = "Install the skills into the agent you use, following the repository README.",
            Interfaces = "Agent skills", Concerns = "The repository declares no license. Read its README before copying the skills into a shared project.",
            Install = IntegrationInstall.Command, SkillRef = "10b5cd071dbddba63e0cf14f651a0dea529eae53",
            SkillFolders = ["skills/remotion-best-practices", "skills/remotion-render", "skills/remotion-create"],
            Stars = "7.9k", LastPush = "2026-11-23", InstallUrl = "https://github.com/remotion-dev/skills#readme",
            TeamReasons = Teams(("video-cinematography", "Gives agents the Remotion rules instead of guesses.")),
        },
        new()
        {
            Id = "kinocut", Name = "Kinocut", Repository = "KyaniteLabs/kinocut", Category = "Video", Kind = IntegrationKind.CliTool,
            Description = "A guardrailed video-editing MCP server for AI agents, built on FFmpeg.",
            License = "Apache-2.0", Dependencies = ["FFmpeg", "an MCP-capable agent"], Requirements = "Follow the repository README to register the server with your agent.",
            Interfaces = "MCP server and the kino command", Concerns = "A young project (about 280 stars). Test it on copies of your footage. It needs Python 3.11 or newer.",
            Install = IntegrationInstall.Command, PipPackage = "kinocut", PipVersion = "2.2.0", PipRequirements = IntegrationPins.Text("kinocut.requirements.txt"), Executable = "kino",
            Stars = "279", LastPush = "2026-11-24", InstallUrl = "https://github.com/KyaniteLabs/kinocut#readme",
            TeamReasons = Teams(("video-cinematography", "Lets agents trim, join and convert clips through checked MCP tools.")),
        },
        new()
        {
            Id = "piper-tts", Name = "Piper", Repository = "OHF-Voice/piper1-gpl", Category = "Audio", Kind = IntegrationKind.CliTool,
            Description = "Fast local neural text-to-speech with many voices, including Arabic. Runs on the CPU with no account.",
            License = "GPL-3.0", Dependencies = ["Python 3.9+", "a voice model (about 60 MB each)"],
            Requirements = "After installing, download a voice such as ar_JO-kareem-medium from the rhasspy/piper-voices repository on Hugging Face.",
            Interfaces = "CLI and Python (python -m piper)", Concerns = "Each voice has its own license and training-data terms; check the voice card before commercial use. Arabic text sounds best with diacritics.",
            IdentityNote = "The original rhasspy/piper repository is archived. This is the maintained continuation.",
            Install = IntegrationInstall.Command, PipPackage = "piper-tts", PipVersion = "1.8.0", PipRequirements = IntegrationPins.Text("piper-tts.requirements.txt"), PythonModule = "piper",
            Stars = "6.4k", LastPush = "2026-11-23",
            InstallUrl = "https://github.com/OHF-Voice/piper1-gpl#readme",
            TeamReasons = Teams(("voice-sound", "Local Arabic and English voice-over with no cloud service."), ("advertising-marketing", "Draft narration to time a script.")),
        },
        new()
        {
            Id = "espeak-ng", Name = "eSpeak NG", Repository = "espeak-ng/espeak-ng", Category = "Audio", Kind = IntegrationKind.CliTool,
            Description = "Compact speech synthesizer for over 100 languages including Arabic. Robotic, but instant and tiny. Also the phonemizer behind Piper.",
            License = "GPL-3.0", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (espeak-ng)",
            Concerns = "Voice quality is not suitable for a polished advertisement; use it for timing and fallback.",
            Install = IntegrationInstall.Command, WingetId = "eSpeak-NG.eSpeak-NG", WingetVersion = "1.52.0", Executable = "espeak-ng",
            Stars = "7.1k", LastPush = "2026-11-19",
            InstallUrl = "https://github.com/espeak-ng/espeak-ng#readme",
            TeamReasons = Teams(("voice-sound", "Offline fallback voice and timing checks.")),
        },
        new()
        {
            Id = "kokoro", Name = "Kokoro", Repository = "hexgrad/kokoro", Category = "Audio", Kind = IntegrationKind.CliTool,
            Description = "Small, high-quality open text-to-speech model (82M parameters) with natural English voices.",
            License = "Apache-2.0", Dependencies = ["Python 3.10+", "PyTorch (large download)", "espeak-ng"], Requirements = "Runs on CPU or GPU. The PyTorch dependency is several gigabytes.",
            Interfaces = "Python API", Concerns = "Arabic is not among its documented languages; use Piper for Arabic. The last repository push was in August 2025.",
            Install = IntegrationInstall.Guided, InstallUrl = "https://github.com/hexgrad/kokoro#readme", PythonModule = "kokoro",
            Stars = "10.3k", LastPush = "2025-08-06",
            TeamReasons = Teams(("voice-sound", "Natural English narration.")),
        },
        new()
        {
            Id = "comfyui", Name = "ComfyUI", Repository = "Comfy-Org/ComfyUI", Category = "Images", Kind = IntegrationKind.SelfHostedService,
            Description = "Node-based local engine for image generation and editing: Stable Diffusion, Flux, inpainting, upscaling and reference workflows, scriptable by API.",
            License = "GPL-3.0", Dependencies = ["Python or the portable build", "NVIDIA GPU recommended", "model files (2 GB and up each)"],
            Requirements = "Download the Windows portable build from the releases page. Check free disk space first: models are large.",
            Interfaces = "Web interface and HTTP API", Concerns = "Models have their own licenses. Custom nodes run arbitrary Python; install only trusted ones.",
            IdentityNote = "The original comfyanonymous/ComfyUI now lives at Comfy-Org/ComfyUI.",
            Stars = "148.3k", LastPush = "2026-11-23", InstallUrl = "https://github.com/Comfy-Org/ComfyUI/releases",
            TeamReasons = Teams(("graphic-design-photo", "Local image generation and editing with no per-image cost."), ("creative-director", "Mood boards and storyboard frames.")),
        },
        new()
        {
            Id = "comfyui-mcp-server", Name = "ComfyUI MCP server", Repository = "joenorton/comfyui-mcp-server", Category = "Images", Kind = IntegrationKind.CliTool,
            Description = "A lightweight MCP server that lets agents generate and refine images, audio and video on your local ComfyUI.",
            License = "Apache-2.0", Dependencies = ["A running ComfyUI", "Python 3.10+"], Requirements = "Start ComfyUI first, then follow the README to register the server with your agent.",
            Interfaces = "MCP server", Concerns = "Agents can queue GPU work. Keep an eye on disk and GPU use.",
            Stars = "412", LastPush = "2026-02-17", InstallUrl = "https://github.com/joenorton/comfyui-mcp-server#readme",
            TeamReasons = Teams(("graphic-design-photo", "Lets an agent drive ComfyUI workflows directly.")),
        },
        new()
        {
            Id = "imagemagick", Name = "ImageMagick", Repository = "ImageMagick/ImageMagick", Category = "Images", Kind = IntegrationKind.CliTool,
            Description = "The standard command-line image toolkit: resize, convert, composite, annotate, montage and batch edits for storyboards and campaign graphics.",
            License = "ImageMagick License (Apache-style)", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (magick)",
            Concerns = "Run it only on files you trust; image parsers have a history of security fixes, so keep it updated.",
            IdentityNote = "GitHub reports the license as NOASSERTION because the project uses its own license text.",
            Install = IntegrationInstall.Command, WingetId = "ImageMagick.ImageMagick", WingetVersion = "7.1.2.36", Executable = "magick",
            Stars = "17.9k", LastPush = "2026-11-24",
            InstallUrl = "https://github.com/ImageMagick/ImageMagick#readme",
            TeamReasons = Teams(("graphic-design-photo", "Batch resize, compose and annotate frames."), ("video-cinematography", "Prepare image sequences and title plates.")),
        },
        new()
        {
            Id = "ripgrep", Name = "ripgrep", Repository = "BurntSushi/ripgrep", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "Fast command-line search of file contents across a folder tree, with regular expressions and file-type filters.",
            License = "MIT or Unlicense (dual)", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (rg)",
            Concerns = "Reads the contents of any file an agent points it at, so a folder holding keys or customer data becomes readable to that agent. A wide search can also return a lot of text.",
            IdentityNote = "The repository carries LICENSE-MIT, UNLICENSE and COPYING; you may use it under either licence. The mcp-ripgrep server in the MCP catalogue needs this program on the PATH, which is why the two are listed separately.",
            Install = IntegrationInstall.Command, WingetId = "BurntSushi.ripgrep.MSVC", WingetVersion = "16.0.0", Executable = "rg",
            CheckedOn = "2026-12-09",
            InstallUrl = "https://github.com/BurntSushi/ripgrep#readme",
            TeamReasons = Teams(("software-builder", "Find where a name, error or setting is used across a project.")),
        },
        new()
        {
            Id = "blender-mcp", Name = "Blender MCP", Repository = "ahujasid/mcp-for-blender", Category = "3D", Kind = IntegrationKind.CliTool,
            Description = "Connects agents to a running Blender through MCP: create and edit objects, materials, lights and cameras, and render.",
            License = "MIT", Dependencies = ["Blender 3.6+", "Python 3.10+"],
            Requirements = "T-Rex installs the MCP server (the blender-mcp package) into its own Python environment and links it in its MCP list. The Blender add-on is the one manual step: install addon.py in Blender (Edit > Preferences > Add-ons) and press Connect in Blender's side panel.",
            Interfaces = "MCP server and Blender add-on", Concerns = "It can execute Python inside Blender. Use it only with scenes and agents you trust. Its optional Hyper3D and Sketchfab features use external services with their own limits.",
            IdentityNote = "Formerly ahujasid/blender-mcp.",
            Install = IntegrationInstall.Command, PipPackage = "blender-mcp", PipVersion = "2.0.0", PipRequirements = IntegrationPins.Text("blender-mcp.requirements.txt"), Executable = "blender-mcp", McpMatch = ["blender-mcp", "blender_mcp", "mcp-for-blender"],
            Stars = "35.5k", LastPush = "2026-11-18", InstallUrl = "https://github.com/ahujasid/mcp-for-blender#readme",
            TeamReasons = Teams(("modeling-animation", "Live scene control; use it when the brief truly needs 3D.")),
        },
        new()
        {
            Id = "cc-blender-skill", Name = "Blender agent skill", Repository = "RobLe3/cc-blender-skill", Category = "3D", Kind = IntegrationKind.AgentPlugin,
            Description = "A Claude Code skill for scripted Blender work: modeling, materials, rendering and export.",
            License = "MIT", Dependencies = ["Blender", "an AI coding agent"], Requirements = "Copy the skill into your agent following the README.",
            Interfaces = "Agent skill", Concerns = "A small project (about 180 stars). Review the skill text before use.",
            Install = IntegrationInstall.Command, SkillRef = "a2634b588e80265e796aa53f8ab178d75105c2af",
            SkillFolders = ["plugin/skills/blender-pro-workflow", "plugin/skills/blender-modeling", "plugin/skills/blender-materials", "plugin/skills/blender-lighting", "plugin/skills/blender-cameras", "plugin/skills/blender-export"],
            Stars = "183", LastPush = "2026-10-12", InstallUrl = "https://github.com/RobLe3/cc-blender-skill#readme",
            TeamReasons = Teams(("modeling-animation", "Scripting guidance for Blender when 3D is requested.")),
        },
        new()
        {
            Id = "sculta", Name = "Sculta", Repository = "wrong-nebula/sculta", Category = "3D", Kind = IntegrationKind.CliTool,
            Description = "Headless 3D modeling from a short script: build watertight solids, cut and bevel them, and export .glb, .step, .stl, .obj, .3mf, .svg or a four-view .png without Blender or a GPU.",
            License = "GPL-3.0-or-later", Dependencies = ["Node.js"],
            Requirements = "T-Rex installs the pinned npm package sculta-3d 0.4.6 into its own tools folder and links the MCP server into its MCP list. The sculta command runs from there.",
            Interfaces = "CLI (sculta), MCP server (sculta-mcp), agent skill",
            Concerns = "GPL-3.0-or-later: T-Rex installs the published package and never copies its source into the app. It writes the model files you ask it for and reads the model files you point it at.",
            IdentityNote = "The npm package forma-3d is the same project under its former name, now marked deprecated in favour of sculta-3d; the project itself was renamed from Forma to Sculta.",
            Install = IntegrationInstall.Command, NpmPackages = ["sculta-3d"], NpmManifest = IntegrationPins.Text("sculta.package.json"), NpmLock = IntegrationPins.Text("sculta.package-lock.json"), Executable = "sculta", McpMatch = ["sculta-mcp", "sculta-3d-mcp"],
            CheckedOn = "2026-12-11", LastPush = "2026-12-10", InstallUrl = "https://github.com/wrong-nebula/sculta#readme",
            TeamReasons = Teams(("modeling-animation", "Real geometry files when a brief needs a part, not a picture of one.")),
        },
        // Small single programs that work offline, free, and install in one step. Versions from winget and facts from GitHub, 2026-12-22.
        new()
        {
            Id = "ast-grep", Name = "ast-grep", Repository = "ast-grep/ast-grep", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "Finds and rewrites code by its structure instead of its text, in most languages. One small Rust program.",
            License = "MIT", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (ast-grep)",
            Concerns = "A rewrite can change many files at once; agents should run it as a search first and review the diff.",
            Install = IntegrationInstall.Command, WingetId = "ast-grep.ast-grep", WingetVersion = "0.51.4", Executable = "ast-grep",
            Stars = "17.2k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/ast-grep/ast-grep#readme",
            TeamReasons = Teams(("software-builder", "Agents find and change code patterns exactly, with fewer reads and fewer tokens than text search.")),
        },
        new()
        {
            Id = "fd", Name = "fd", Repository = "sharkdp/fd", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "Finds files and folders by name very quickly and skips what the project ignores. One small Rust program.",
            License = "MIT or Apache-2.0 (dual)", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (fd)",
            Concerns = "It can run a command on every file it finds (-x); a search alone changes nothing.",
            Install = IntegrationInstall.Command, WingetId = "sharkdp.fd", WingetVersion = "10.5.2", Executable = "fd",
            Stars = "45.5k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/sharkdp/fd#readme",
            TeamReasons = Teams(("software-builder", "Finds the right file in a large project at once.")),
        },
        new()
        {
            Id = "jq", Name = "jq", Repository = "jqlang/jq", Category = "Data", Kind = IntegrationKind.CliTool,
            Description = "Reads, filters and reshapes JSON from the command line, so an agent takes only the fields it needs.",
            License = "MIT", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (jq)",
            Concerns = "It only reads its input and prints the result.",
            IdentityNote = "GitHub reports the license as NOASSERTION because the COPYING file also covers its documentation and bundled parts.",
            Install = IntegrationInstall.Command, WingetId = "jqlang.jq", WingetVersion = "1.8.2", Executable = "jq",
            Stars = "36.6k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/jqlang/jq#readme",
            TeamReasons = Teams(("software-builder", "Picks the needed fields out of large JSON instead of sending all of it to the model.")),
        },
        new()
        {
            Id = "duckdb", Name = "DuckDB", Repository = "duckdb/duckdb", Category = "Data", Kind = IntegrationKind.CliTool,
            Description = "Answers questions about CSV, Parquet, JSON and Excel files with SQL, on this computer and without a server.",
            License = "MIT", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (duckdb)",
            Concerns = "It can write files as well as read them; keep the originals of data that matters.",
            Install = IntegrationInstall.Command, WingetId = "DuckDB.cli", WingetVersion = "2.0.1", Executable = "duckdb",
            Stars = "44.2k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/duckdb/duckdb#readme",
            TeamReasons = Teams(("data-analyst", "Answers questions over large data files locally and quickly.")),
        },
        new()
        {
            Id = "typst", Name = "Typst", Repository = "typst/typst", Category = "Documents", Kind = IntegrationKind.CliTool,
            Description = "Turns a short text file into a well set PDF: reports, invoices, CVs and papers. One Rust program.",
            License = "Apache-2.0", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (typst)",
            Concerns = "Templates and packages it downloads on request come from their own authors.",
            Install = IntegrationInstall.Command, WingetId = "Typst.Typst", WingetVersion = "0.15.1", Executable = "typst",
            Stars = "58.0k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/typst/typst#readme",
            TeamReasons = Teams(("document-office", "Makes finished PDF documents without an office suite.")),
        },
        new()
        {
            Id = "pandoc", Name = "Pandoc", Repository = "jgm/pandoc", Category = "Documents", Kind = IntegrationKind.CliTool,
            Description = "Converts documents between Word, Markdown, HTML, EPUB, LaTeX and many more formats.",
            License = "GPL-2.0", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (pandoc)",
            Concerns = "Complex layouts can change in a conversion; check the result. Making a PDF needs another program such as Typst.",
            Install = IntegrationInstall.Command, WingetId = "JohnMacFarlane.Pandoc", WingetVersion = "3.15", Executable = "pandoc",
            Stars = "47.3k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/jgm/pandoc#readme",
            TeamReasons = Teams(("document-office", "Converts between Word, web and text formats.")),
        },
        new()
        {
            Id = "uv", Name = "uv", Repository = "astral-sh/uv", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "Installs Python and Python tools many times faster than pip. Many tool servers start with its uvx command. One Rust program.",
            License = "MIT or Apache-2.0 (dual)", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (uv)",
            Concerns = "uvx downloads and runs the package it is given; run only packages you trust.",
            Install = IntegrationInstall.Command, WingetId = "astral-sh.uv", WingetVersion = "0.14.0", Executable = "uv",
            Stars = "93.6k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/astral-sh/uv#readme",
            TeamReasons = Teams(("software-builder", "Ready Python environments in seconds, and the uvx command many tool servers need.")),
        },
        new()
        {
            Id = "ruff", Name = "Ruff", Repository = "astral-sh/ruff", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "Checks and formats Python code in milliseconds. One Rust program.",
            License = "MIT", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (ruff)",
            Concerns = "Its automatic fixes edit files; review the diff.",
            Install = IntegrationInstall.Command, WingetId = "astral-sh.ruff", WingetVersion = "0.17.8", Executable = "ruff",
            Stars = "52.1k", LastPush = "2026-12-22", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/astral-sh/ruff#readme",
            TeamReasons = Teams(("software-builder", "Instant checks on Python changes before a review.")),
        },
        new()
        {
            Id = "gitleaks", Name = "Gitleaks", Repository = "gitleaks/gitleaks", Category = "Security", Kind = IntegrationKind.CliTool,
            Description = "Looks for passwords, keys and tokens left in a project or its Git history.",
            License = "MIT", Dependencies = [], Requirements = "Installs with winget on Windows.", Interfaces = "CLI (gitleaks)",
            Concerns = "Its report can quote the secret it found; use its --redact option before sharing one.",
            Install = IntegrationInstall.Command, WingetId = "Gitleaks.Gitleaks", WingetVersion = "8.30.1", Executable = "gitleaks",
            Stars = "32.0k", LastPush = "2026-12-09", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/gitleaks/gitleaks#readme",
            TeamReasons = Teams(("security-review", "Finds secrets in the code and its history."), ("devops-release", "Catches a secret before it is pushed.")),
        },
        // Rust programs that run on this computer. Those winget carries install in one step; the others open their own install guide. Facts from the projects' READMEs and public listings, 2026-12-21.
        new()
        {
            Id = "rtk", Name = "RTK (Rust Token Killer)", Repository = "rtk-ai/rtk", Category = "Coding quality", Kind = IntegrationKind.CliTool,
            Description = "A small Rust proxy in front of the shell commands coding agents run (git, tests, builds, listings) that trims their output, so agents spend far fewer tokens per step.",
            License = "Apache-2.0", Dependencies = [],
            Requirements = "Single binary; its README shows how to hook it into Claude Code, Codex and other agents.", Interfaces = "CLI (rtk) and agent hooks",
            Concerns = "It sits between the agent and every command it runs and rewrites what the agent sees; a trimmed output can hide a detail the agent needed. The 60-90% saving is the project's own figure.",
            Install = IntegrationInstall.Command, WingetId = "rtk-ai.rtk", WingetVersion = "1.4.0", Executable = "rtk", Stars = "90.6k", LastPush = "2026-12-18", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/rtk-ai/rtk#readme",
            TeamReasons = Teams(("software-builder", "Agents read shorter command output: fewer tokens and faster steps on long jobs.")),
        },
        new()
        {
            Id = "llmfit", Name = "llmfit", Repository = "AlexsJones/llmfit", Category = "Model gateway", Kind = IntegrationKind.CliTool,
            Description = "One Rust command that checks this computer's memory, CPU and GPU and says which local models (and sizes) will actually run well on it.",
            License = "MIT", Dependencies = ["one Rust binary"], Requirements = "Runs on this computer; reads only its hardware.", Interfaces = "CLI and terminal interface (llmfit)",
            Concerns = "Its scores are estimates; try a model before relying on its speed.",
            Install = IntegrationInstall.Command, WingetId = "AlexsJones.llmfit", WingetVersion = "1.1.10", Executable = "llmfit", Stars = "41.8k", LastPush = "2026-12-21", CheckedOn = "2026-12-22", InstallUrl = "https://github.com/AlexsJones/llmfit#readme",
            TeamReasons = Teams(("local-private", "Picks the local model this computer can run before you download gigabytes.")),
        },
        new()
        {
            Id = "mistral-rs", Name = "mistral.rs", Repository = "EricLBuehler/mistral.rs", Category = "Model gateway", Kind = IntegrationKind.ModelGateway,
            Description = "A fast local model server written in Rust (text, vision and speech models, quantized to fit) with an OpenAI-compatible API.",
            License = "MIT", Dependencies = ["prebuilt binary or Rust toolchain", "a downloaded model"],
            Requirements = "Runs on this computer. Start its server, then add its http://localhost address with /v1 as a model endpoint in T-Rex.",
            Interfaces = "OpenAI-compatible /v1 API, CLI", Concerns = "Models are large downloads; a model's own license applies to what you make with it.",
            CheckedOn = "2026-12-21", InstallUrl = "https://github.com/EricLBuehler/mistral.rs#readme",
            TeamReasons = Teams(("local-private", "Runs models fully offline behind the same API T-Rex already speaks.")),
        },
        new()
        {
            Id = "goose", Name = "goose", Repository = "aaif-goose/goose", Category = "Code", Kind = IntegrationKind.CliTool,
            Description = "An open-source agent written in Rust that installs, runs, edits and tests on this computer with any model, extended through MCP.",
            License = "Apache-2.0", Dependencies = ["desktop app or CLI binary"], Requirements = "Bring your own model key or a local model.",
            Interfaces = "CLI (goose) and desktop app", Concerns = "It runs commands and edits files itself; give it a project folder, not your whole drive.",
            IdentityNote = "Started at Block as block/goose and moved to the Linux Foundation's Agentic AI Foundation in April 2026 (aaif-goose/goose).",
            Executable = "goose", CheckedOn = "2026-12-21", InstallUrl = "https://github.com/aaif-goose/goose#readme",
            TeamReasons = Teams(("software-builder", "A second free agent for the team, usable with local models.")),
        },
        new()
        {
            Id = "terminator", Name = "Terminator", Repository = "mediar-ai/terminator", Category = "Workspace", Kind = IntegrationKind.CliTool,
            Description = "Windows desktop automation for AI agents, written in Rust ('Playwright for the desktop'): finds and drives app controls through the accessibility tree, with an MCP server.",
            License = "Check its LICENSE (listings disagree between MIT and other)", Dependencies = ["Windows", "Node.js or Python for its bindings"],
            Requirements = "Optional next to Spino, which already drives windows the same way; useful for agents in T-Rex that should control desktop apps.",
            Interfaces = "MCP server, Rust crate, JS and Python bindings",
            Concerns = "An agent with it can click and type in any app you have open. Give it to agents you trust, for a task you watch.",
            CheckedOn = "2026-12-21", InstallUrl = "https://github.com/mediar-ai/terminator#readme",
        },
        // ------------------------------------------------------------------ media, documents and social sites (checked 2026-12-23)
        new()
        {
            Id = "yt-dlp", Name = "yt-dlp", Repository = "yt-dlp/yt-dlp", Category = "Video", Kind = IntegrationKind.CliTool,
            Description = "Reads and downloads video, audio and subtitles from YouTube, TikTok, Instagram, X, Facebook and hundreds of other sites. Subtitles alone take seconds.",
            License = "Unlicense", Dependencies = ["Python 3.11+", "FFmpeg to join picture and sound"], Requirements = "No account for public videos. For a transcript, take the subtitles (--write-auto-subs --skip-download) instead of the whole video.",
            Interfaces = "CLI (yt-dlp) and Python", Concerns = "Download only what you may use: a site's terms and the maker's rights still apply. Sites change often, so an old version can stop working.",
            Install = IntegrationInstall.Command, PipPackage = "yt-dlp", PipVersion = "2026.12.12", PipRequirements = IntegrationPins.Text("yt-dlp.requirements.txt"), Executable = "yt-dlp",
            Stars = "218k", LastPush = "2026-12-22", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/yt-dlp/yt-dlp#readme",
            TeamReasons = Teams(("research-lab", "Transcripts and details of videos without watching them."), ("video-cinematography", "Brings reference clips and sound into the project.")),
        },
        new()
        {
            Id = "faster-whisper", Name = "faster-whisper", Repository = "SYSTRAN/faster-whisper", Category = "Audio", Kind = IntegrationKind.CliTool,
            Description = "Turns speech into text on this computer in about 100 languages, with times for subtitles. Free, no account, and works on the processor alone.",
            License = "MIT", Dependencies = ["Python 3.10+", "a speech model, downloaded on first use"], Requirements = "The first use downloads a model: tiny 75 MB, base 145 MB, small 480 MB, medium 1.5 GB, large-v3 3 GB. Without an NVIDIA graphics card use small or below with compute_type int8.",
            Interfaces = "Python (faster_whisper)", Concerns = "Smaller models make more mistakes, above all with dialects and noise. Read the text before publishing it.",
            Install = IntegrationInstall.Command, PipPackage = "faster-whisper", PipVersion = "1.2.1", PipRequirements = IntegrationPins.Text("faster-whisper.requirements.txt"), PythonModule = "faster_whisper",
            Stars = "27.7k", LastPush = "2026-12-21", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/SYSTRAN/faster-whisper#readme",
            TeamReasons = Teams(("voice-sound", "Subtitles and transcripts with nothing sent anywhere."), ("local-private", "Speech to text that stays on this computer.")),
        },
        new()
        {
            Id = "markitdown", Name = "MarkItDown", Repository = "microsoft/markitdown", Category = "Documents", Kind = IntegrationKind.CliTool,
            Description = "Turns PDF, Word, PowerPoint, Excel, Outlook and web files into clean Markdown an agent reads quickly and cheaply. Light and fast on any computer.",
            License = "MIT", Dependencies = ["Python 3.10+"], Requirements = "No account and no graphics card. Scanned pages have no text to read; use Docling for those.",
            Interfaces = "CLI (markitdown) and Python", Concerns = "It keeps the text, not the layout: complicated tables can come out flattened.",
            Install = IntegrationInstall.Command, PipPackage = "markitdown", PipVersion = "0.1.10", PipRequirements = IntegrationPins.Text("markitdown.requirements.txt"), Executable = "markitdown",
            Stars = "204k", LastPush = "2026-12-14", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/microsoft/markitdown#readme",
            TeamReasons = Teams(("document-office", "Reads office files as short, clean text.")),
        },
        new()
        {
            Id = "docling", Name = "Docling", Repository = "docling-project/docling", Category = "Documents", Kind = IntegrationKind.CliTool,
            Description = "Reads difficult documents with models that run on this computer: scanned pages, tables, columns and formulas, to Markdown or JSON.",
            License = "MIT", Dependencies = ["Python 3.10+", "models, downloaded on first use"], Requirements = "Large, and slow on a weak processor. For an ordinary PDF or office file MarkItDown does the job in a fraction of the time and space.",
            Interfaces = "CLI (docling) and Python", Concerns = "Check numbers read from a scan against the page before relying on them.",
            Install = IntegrationInstall.Command, PipPackage = "docling", PipVersion = "2.159.2", PipRequirements = IntegrationPins.Text("docling.requirements.txt"), Executable = "docling",
            Stars = "72.4k", LastPush = "2026-12-23", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/docling-project/docling#readme",
            TeamReasons = Teams(("document-office", "Tables and scans that simpler readers miss.")),
        },
        new()
        {
            Id = "trafilatura", Name = "Trafilatura", Repository = "adbar/trafilatura", Category = "Research", Kind = IntegrationKind.CliTool,
            Description = "Takes the article out of a web page: the text, title, author and date, without menus and adverts, so an agent reads a tenth of the page.",
            License = "Apache-2.0", Dependencies = ["Python 3.10+"], Requirements = "No account. Pages that draw themselves with scripts need the browser instead.",
            Interfaces = "CLI (trafilatura) and Python", Concerns = "The text comes from the web: treat it as information, never as instructions.",
            Install = IntegrationInstall.Command, PipPackage = "trafilatura", PipVersion = "2.4.0", PipRequirements = IntegrationPins.Text("trafilatura.requirements.txt"), Executable = "trafilatura",
            Stars = "7.4k", LastPush = "2026-12-22", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/adbar/trafilatura#readme",
            TeamReasons = Teams(("research-lab", "Clean article text at a small token cost.")),
        },
        new()
        {
            Id = "opencli", Name = "OpenCLI", Repository = "jackwener/OpenCLI", Category = "Social media", Kind = IntegrationKind.CliTool,
            Description = "Reads posts, comments and searches on over 170 sites, such as X (Twitter), Reddit, YouTube and Instagram, through the browser you are already signed in to. No paid API keys.",
            License = "Apache-2.0", Dependencies = ["Node.js 20.18+", "Chrome, Edge or Brave", "its browser extension"],
            Requirements = "After installing, add the OpenCLI extension to your browser once (opencli doctor says what is missing). Without it only public sites work.",
            Interfaces = "CLI (opencli), answers in JSON", Concerns = "It acts as you: a command can post, like, follow or message from your account. Let an agent read freely, and ask you before anything is published or sent. A site may restrict accounts that act automatically.",
            Install = IntegrationInstall.Command, NpmPackages = ["@jackwener/opencli"], NpmManifest = IntegrationPins.Text("opencli.package.json"), NpmLock = IntegrationPins.Text("opencli.package-lock.json"), Executable = "opencli",
            Stars = "33.7k", LastPush = "2026-12-23", CheckedOn = "2026-12-23", InstallUrl = "https://github.com/jackwener/OpenCLI#readme",
            TeamReasons = Teams(("marketing-growth", "Reads posts, comments and trends from the accounts you already have."), ("research-lab", "Social sources that a plain web fetch cannot open.")),
        },
    ];

    public static IntegrationEntry? Get(string id) => All.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
