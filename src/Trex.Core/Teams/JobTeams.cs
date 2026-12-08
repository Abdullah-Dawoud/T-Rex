using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Skills;

namespace Trex.Core.Teams;

/// <summary>What agents may do when a team works. Teams recommend a level; the user decides.</summary>
public enum ApprovalLevel { ReadOnly, ProjectWrite, BrowserActions, ComputerControl, ExternalCommunication, Sensitive }

public enum RequirementKind { Skill, Program, Integration, LocalModel, EditingAgent, Agent }

public enum RequirementLevel { Required, Recommended, Optional }

public enum RequirementState { Ready, Missing, NeedsAccount, NeedsDependency, NotOnThisSystem, NotInstalled, Disabled, NeedsPermission, NeedsConfiguration, NeedsCheck, Unavailable }

public sealed record TeamRequirement(RequirementKind Kind, string Id, string Label, RequirementLevel Level, string Why, string FreeAlternative = "", string PaidOption = "")
{
    /// <summary>The catalog skill "use the free option" installs, when the free option is a skill. Never guessed from the text.</summary>
    public string FreeSkillId { get; init; } = "";
}

/// <summary>A job-based team: what it accomplishes and what it needs. Agents are chosen automatically.</summary>
public sealed record JobTeam
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? AdditionalData { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Summary { get; init; }
    public int Revision { get; init; } = 1;
    public string OriginId { get; init; } = "";
    public int OriginRevision { get; init; }
    public IReadOnlyList<string> ComponentTeamIds { get; init; } = [];
    public IReadOnlyList<DepartmentRole> Roles { get; init; } = [];
    public IReadOnlyList<DepartmentGate> QualityGates { get; init; } = [];
    public DepartmentMemoryProfile MemoryProfile { get; init; } = new("general", []);
    public IReadOnlyList<string> WorkflowStages { get; init; } = [];
    public IReadOnlyList<string> HandoffFields { get; init; } = [];
    public IReadOnlyList<string> FallbackRules { get; init; } = [];
    public IReadOnlyList<string> TypicalTasks { get; init; } = [];
    public IReadOnlyList<string> Outputs { get; init; } = [];
    /// <summary>Files people in this role usually start from (from O*NET task and tool data; see reports/team-research.md).</summary>
    public IReadOnlyList<string> InputFiles { get; init; } = [];
    /// <summary>Actions that always need the user's confirmation for this kind of work.</summary>
    public IReadOnlyList<string> SensitiveActions { get; init; } = [];
    /// <summary>Paid tools professionals use that T-Rex does not replace; listed so users know where they fit.</summary>
    public IReadOnlyList<string> PremiumAlternatives { get; init; } = [];
    public IReadOnlyList<TeamRequirement> Requirements { get; init; } = [];
    public ApprovalLevel Approval { get; init; } = ApprovalLevel.ProjectWrite;
    public EfficiencyHint Efficiency { get; init; } = EfficiencyHint.None;
    /// <summary>Extra rules for agents, added to every prompt while the team is in use.</summary>
    public string Workflow { get; init; } = "";
    public int? MaximumInvocations { get; init; }
}

public enum EfficiencyHint { None, LocalFirst }

public sealed record RequirementStatus(TeamRequirement Requirement, RequirementState State, string Detail, string? ActionUrl)
{
    /// <summary>The needed program is installed and only has to be turned on in Agents.</summary>
    public bool TurnOnInAgents { get; init; }
}

public sealed record ProgramInfo(string Id, string Name, string DownloadUrl, string? Path);

/// <summary>Finds desktop programs a team can use (by known install locations only; nothing is started).</summary>
public sealed class ProgramDetector(IPlatformService platform, ProductionTools? productionTools = null)
{
    public ProgramInfo Find(string id)
    {
        var (name, url) = Describe(id);
        return new ProgramInfo(id, name, url, productionTools is not null && ProductionTools.FindDefinition(id) is { } tool
            ? productionTools.Inspect(tool).Executable : Locate(id));
    }

    public static (string Name, string Url) Describe(string id) => ProductionTools.FindDefinition(id) is { } production
        ? (production.Name, production.Source) : id switch
    {
        "revit" => ("Autodesk Revit", "https://www.autodesk.com/products/revit/"),
        "autocad" => ("Autodesk AutoCAD", "https://www.autodesk.com/products/autocad/"),
        "excel" => ("Microsoft Excel", "https://www.microsoft.com/microsoft-365/excel"),
        "word" => ("Microsoft Word", "https://www.microsoft.com/microsoft-365/word"),
        "powerpoint" => ("Microsoft PowerPoint", "https://www.microsoft.com/microsoft-365/powerpoint"),
        "libreoffice" => ("LibreOffice (free)", "https://www.libreoffice.org/download/"),
        "chrome" => ("Google Chrome", "https://www.google.com/chrome/"),
        "figma" => ("Figma desktop", "https://www.figma.com/"),
        "blender" => ("Blender", "https://www.blender.org/download/"),
        "navisworks" => ("Autodesk Navisworks", "https://www.autodesk.com/products/navisworks/"),
        "bluebeam" => ("Bluebeam Revu", "https://www.bluebeam.com/"),
        "sketchup" => ("Trimble SketchUp", "https://www.sketchup.com/"),
        "edge" => ("Microsoft Edge", "https://www.microsoft.com/edge/download"),
        "obsidian" => ("Obsidian", "https://obsidian.md/download"),
        "docker" => ("Docker", "https://docs.docker.com/get-started/get-docker/"),
        "gh" => ("GitHub CLI", "https://cli.github.com/"),
        "uv" => ("uv (Python tools)", "https://docs.astral.sh/uv/getting-started/installation/"),
        "python" => ("Python", "https://www.python.org/downloads/"),
        "node" => ("Node.js", "https://nodejs.org/en/download"),
        "git" => ("Git", "https://git-scm.com/downloads"),
        "ffmpeg" => ("ffmpeg (video frames)", "https://ffmpeg.org/download.html"),
        "semgrep" => ("Semgrep", "https://semgrep.dev/docs/getting-started/quickstart"),
        _ => (id, ""),
    };

    private string? Locate(string id)
    {
        switch (id)
        {
            case "python": return platform.FindExecutable(platform.Os == OsKind.Windows ? "python" : "python3");
            case "node": return platform.FindExecutable("node");
            case "git" or "ffmpeg" or "semgrep" or "docker" or "gh" or "uv": return platform.FindExecutable(id);
        }
        return platform.Os switch
        {
            OsKind.Windows => LocateWindows(id),
            OsKind.MacOS => id switch
            {
                "excel" => Existing("/Applications/Microsoft Excel.app"),
                "word" => Existing("/Applications/Microsoft Word.app"),
                "powerpoint" => Existing("/Applications/Microsoft PowerPoint.app"),
                "libreoffice" => Existing("/Applications/LibreOffice.app"),
                "chrome" => Existing("/Applications/Google Chrome.app"),
                "figma" => Existing("/Applications/Figma.app"),
                "edge" => Existing("/Applications/Microsoft Edge.app"),
                "obsidian" => Existing("/Applications/Obsidian.app"),
                "blender" => Existing("/Applications/Blender.app"),
                "autocad" => Directory.Exists("/Applications") ? Directory.GetDirectories("/Applications", "Autodesk*").SelectMany(dir => Directory.GetDirectories(dir, "AutoCAD*")).FirstOrDefault() : null,
                _ => null,
            },
            _ => id switch
            {
                "chrome" => platform.FindExecutable("google-chrome") ?? platform.FindExecutable("chromium"),
                "libreoffice" => platform.FindExecutable("libreoffice") ?? platform.FindExecutable("soffice"),
                "edge" => platform.FindExecutable("microsoft-edge"),
                "obsidian" => platform.FindExecutable("obsidian"),
                "blender" => platform.FindExecutable("blender"),
                _ => null,
            },
        };
    }

    private static string? Existing(string path) => Directory.Exists(path) || File.Exists(path) ? path : null;

    private static string? LocateWindows(string id)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? Versioned(string folderPattern, string exe)
        {
            var autodesk = Path.Combine(programFiles, "Autodesk");
            return Directory.Exists(autodesk)
                ? Directory.GetDirectories(autodesk, folderPattern).OrderByDescending(dir => dir, StringComparer.Ordinal).Select(dir => Path.Combine(dir, exe)).FirstOrDefault(File.Exists)
                : null;
        }
        return id switch
        {
            "revit" => Versioned("Revit 20*", "Revit.exe"),
            "autocad" => Versioned("AutoCAD 20*", "acad.exe"),
            "navisworks" => Versioned("Navisworks Manage 20*", "Roamer.exe") ?? Versioned("Navisworks Simulate 20*", "Roamer.exe"),
            "bluebeam" => Directory.Exists(Path.Combine(programFiles, "Bluebeam Software", "Bluebeam Revu"))
                ? Directory.GetFiles(Path.Combine(programFiles, "Bluebeam Software", "Bluebeam Revu"), "Revu.exe", SearchOption.AllDirectories).FirstOrDefault()
                : null,
            "sketchup" => Directory.Exists(Path.Combine(programFiles, "SketchUp"))
                ? Directory.GetDirectories(Path.Combine(programFiles, "SketchUp"), "SketchUp 20*").OrderByDescending(dir => dir, StringComparer.Ordinal).Select(dir => Path.Combine(dir, "SketchUp.exe")).FirstOrDefault(File.Exists)
                : null,
            "excel" => AppPath("excel.exe"),
            "word" => AppPath("winword.exe"),
            "powerpoint" => AppPath("powerpnt.exe"),
            "libreoffice" => Existing(Path.Combine(programFiles, "LibreOffice", "program", "soffice.exe")),
            "chrome" => AppPath("chrome.exe") ?? Existing(Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe")) ?? Existing(Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe")),
            "figma" => Existing(Path.Combine(local, "Figma", "Figma.exe")),
            "edge" => AppPath("msedge.exe") ?? Existing(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe")),
            "obsidian" => Existing(Path.Combine(local, "Programs", "Obsidian", "Obsidian.exe")),
            "blender" => Directory.Exists(Path.Combine(programFiles, "Blender Foundation"))
                ? Directory.GetDirectories(Path.Combine(programFiles, "Blender Foundation"), "Blender*").OrderByDescending(dir => dir, StringComparer.Ordinal).Select(dir => Path.Combine(dir, "blender.exe")).FirstOrDefault(File.Exists)
                : null,
            _ => null,
        };
    }

    /// <summary>Windows "App Paths" registration, which Office and Chrome use.</summary>
    private static string? AppPath(string exe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }
}

/// <summary>
/// The Autodesk AI Bridge (a separate project by the same author): a local MCP
/// server that talks to Revit and AutoCAD plug-ins over authenticated named
/// pipes. T-Rex only uses it when its Host is installed.
/// </summary>
public static class AutodeskBridge
{
    public const string SkillId = "autodesk-ai-bridge";

    public static string? HostPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutodeskAIBridge", "Host", "AutodeskAIBridge.Host.exe");
        return File.Exists(path) ? path : null;
    }
}

public static class JobTeamCatalog
{
    private static TeamRequirement Skill(string id, string label, RequirementLevel level, string why, string free = "", string paid = "") => new(RequirementKind.Skill, id, label, level, why, free, paid);
    private static TeamRequirement Program(string id, RequirementLevel level, string why, string free = "") => new(RequirementKind.Program, id, ProgramDetector.Describe(id).Name, level, why, free);

    private static IReadOnlyList<JobTeam> Templates { get; } =
    [
        new()
        {
            Id = "software-builder", Name = "Software Engineering",
            Summary = "Plans, builds, tests and reviews software in your project, with undo for every change.",
            TypicalTasks = ["Add a feature", "Fix a bug with a test", "Review a change", "Explain unfamiliar code"],
            Outputs = ["Code changes with tests", "Review notes", "Pull request text"],
            InputFiles = ["Source code", "Issues and bug reports", "Logs and stack traces", "Screenshots of the bug"],
            SensitiveActions = ["Pushing to a shared branch", "Publishing a release", "Deleting files outside the change"],
            PremiumAlternatives = ["GitHub Copilot", "JetBrains IDEs"],
            Requirements =
            [
                new(RequirementKind.EditingAgent, "editing-agent", "An agent that can edit files", RequirementLevel.Required, "Code changes need an agent with write access (Codex, Antigravity, Claude Code, Gemini CLI or OpenCode).", "OpenCode with its free models"),
                Program("git", RequirementLevel.Required, "Snapshots and undo for every change."),
                Skill("writing-plans", "Writing Plans", RequirementLevel.Recommended, "Turns requests into step-by-step plans."),
                Skill("test-driven-development", "Test-Driven Development", RequirementLevel.Recommended, "Proves changes with tests."),
                Skill("systematic-debugging", "Systematic Debugging", RequirementLevel.Recommended, "Finds root causes before fixing."),
                Skill("requesting-code-review", "Code Review", RequirementLevel.Recommended, "Structured review of finished work."),
                Skill("context7", "Library Docs (Context7)", RequirementLevel.Optional, "Current library documentation."),
                Skill("github-mcp", "Git & GitHub", RequirementLevel.Optional, "Issues and pull requests.", "Free GitHub account"),
                Skill("repomix", "Repository Packer (Repomix)", RequirementLevel.Optional, "Compact repository summaries to save tokens on big projects."),
            ],
            Workflow = "Plan first, keep changes small, add or update tests, and check your work before saying it is done.",
        },
        new()
        {
            Id = "research-lab", Name = "Research Lab",
            Summary = "Researches a question on the web and in documents, and writes a sourced report.",
            TypicalTasks = ["Compare options", "Summarise documents", "Find current documentation", "Market or technology scan"],
            Outputs = ["Report with sources (Markdown)", "Comparison table (CSV)"],
            InputFiles = ["PDF papers and reports", "Web pages", "Spreadsheets of figures"],
            SensitiveActions = ["Submitting forms on websites", "Signing up for accounts"],
            PremiumAlternatives = ["Paid research databases", "Tavily or Brave Search paid plans"],
            Approval = ApprovalLevel.ProjectWrite,
            Requirements =
            [
                Skill("web-fetch", "Web Research (Fetch)", RequirementLevel.Recommended, "Reads web pages when the task needs current sources.", "Free"),
                Skill("exa-search", "Web Search (Exa)", RequirementLevel.Recommended, "Searches the web without an account.", "Free (rate-limited)", "Tavily or Brave Search with an API key"),
                Skill("pdf-documents", "PDF Documents", RequirementLevel.Recommended, "Reads and writes PDFs."),
                Skill("deepwiki", "Repository Wiki (DeepWiki)", RequirementLevel.Optional, "Questions about public GitHub projects."),
                Skill("microsoft-learn", "Microsoft Learn Docs", RequirementLevel.Optional, "Official Microsoft documentation."),
            ],
            Workflow = "Cite a source for every factual claim. Say clearly when something could not be verified. Write the report into a file in the project.",
        },
        new()
        {
            Id = "architecture-bim", Name = "Architecture & BIM",
            Summary = "Architectural research, drawing and model reviews, quantities, schedules and project reports, with Revit and AutoCAD when connected.",
            TypicalTasks = ["Analyse a floor plan image or PDF", "BIM model QA checklist", "Quantity and area schedules", "Regulation and code research", "Project report", "AutoLISP or script for a repetitive AutoCAD task"],
            Outputs = ["Reports (Markdown/PDF)", "Schedules (CSV/Excel)", "Review issue lists", "AutoCAD scripts", "Revit/AutoCAD edits through the bridge (after you confirm)"],
            InputFiles = ["PDF drawing sets", "Revit models (.rvt)", "AutoCAD drawings (.dwg)", "IFC exports", "Room and door schedules (.xlsx/.csv)", "Site photos"],
            SensitiveActions = ["Changing a Revit or AutoCAD model", "Issuing drawings or sheets", "Sending documents to clients or contractors"],
            PremiumAlternatives = ["Autodesk Navisworks (clash detection)", "Bluebeam Revu (PDF markup)", "Solibri (model checking)", "Trimble SketchUp Pro"],
            Approval = ApprovalLevel.ProjectWrite,
            Requirements =
            [
                Skill("pdf-documents", "PDF Documents", RequirementLevel.Recommended, "Reads drawing sets and writes reports when PDFs are involved."),
                Skill("web-fetch", "Web Research (Fetch)", RequirementLevel.Recommended, "Reads regulations and product data."),
                Skill("exa-search", "Web Search (Exa)", RequirementLevel.Recommended, "Finds codes, standards and references.", "Free (rate-limited)"),
                Program("autocad", RequirementLevel.Optional, "Drawings and scripts."),
                Program("revit", RequirementLevel.Optional, "BIM models."),
                new(RequirementKind.Integration, AutodeskBridge.SkillId, "Autodesk AI Bridge (Revit/AutoCAD connection)", RequirementLevel.Optional, "Lets agents read and edit Revit and AutoCAD models through named tools, after you confirm each edit."),
            ],
            Workflow = "Work on copies of drawings and models. Never change a Revit or AutoCAD model without asking the user first. State units and assumptions in every quantity or area result.",
        },
        new()
        {
            Id = "marketing-growth", Name = "Marketing & Growth",
            Summary = "Competitor research, campaign plans, ad and social copy, SEO reviews and content calendars.",
            TypicalTasks = ["Competitor overview", "Campaign plan", "Ad copy variations", "Social posts for a month", "SEO review of a landing page", "Keyword ideas"],
            Outputs = ["Campaign plan (Markdown)", "Content calendar (CSV)", "Ad and social copy", "SEO audit"],
            InputFiles = ["Competitor websites", "Analytics exports (CSV)", "Brand guidelines (PDF)", "Past campaign reports"],
            SensitiveActions = ["Publishing posts or ads", "Spending ad budget", "Sending emails to customers"],
            PremiumAlternatives = ["HubSpot", "Semrush or Ahrefs", "Google Ads", "Canva Pro"],
            Approval = ApprovalLevel.BrowserActions,
            Requirements =
            [
                Skill("web-fetch", "Web Research (Fetch)", RequirementLevel.Recommended, "Reads competitor and landing pages.", "Free"),
                Skill("exa-search", "Web Search (Exa)", RequirementLevel.Recommended, "Finds competitors and trends.", "Free (rate-limited)", "Tavily or Brave Search"),
                Skill("playwright-mcp", "Browser (Playwright MCP)", RequirementLevel.Recommended, "Checks landing pages in a real browser."),
                Skill("firecrawl", "Web Scraping (Firecrawl)", RequirementLevel.Optional, "Extracts whole sites into clean text.", "", "Firecrawl API key (free credits)"),
                Skill("frontend-design", "Frontend Design", RequirementLevel.Optional, "Landing-page design guidance."),
                Skill("notion-mcp", "Notion", RequirementLevel.Optional, "Publishes plans to Notion.", "Free Notion plan") with { FreeSkillId = "notion-mcp" },
            ],
            Workflow = "Never publish, post or send anything; prepare it for the user to review. Mark every number that is an estimate.",
        },
        new()
        {
            Id = "computer-operator", Name = "Computer Operator",
            Summary = "Does multi-step browser work for you: collecting information, filling forms and downloading files, stopping before anything risky.",
            TypicalTasks = ["Collect data from several websites", "Fill a web form (you confirm before submit)", "Download and organise files", "Repeat a browser workflow"],
            Outputs = ["Collected data (CSV)", "Filled forms waiting for your confirmation", "Organised files"],
            InputFiles = ["Forms to fill (PDF or web)", "Lists of records (CSV/Excel)", "Folders of files to organise"],
            SensitiveActions = ["Submitting a form", "Uploading or sending files", "Paying or buying anything", "Deleting files", "Changing account settings"],
            PremiumAlternatives = ["UiPath or Power Automate (RPA)"],
            Approval = ApprovalLevel.Sensitive,
            Requirements =
            [
                Skill("playwright-mcp", "Browser (Playwright MCP)", RequirementLevel.Required, "Controls a real browser for the agent."),
                Skill("chrome-devtools-mcp", "Chrome DevTools", RequirementLevel.Optional, "Inspects pages when something goes wrong."),
                Skill("windows-mcp", "Windows Computer Use (Windows-MCP)", RequirementLevel.Optional, "Operates Windows programs (clicks, typing, screenshots) when the browser is not enough. Every use asks you first."),
                Program("chrome", RequirementLevel.Optional, "Useful only when you choose Chrome DevTools instead of Playwright's browser."),
            ],
            Workflow = "Before any action that submits a form, sends a message, makes a payment, deletes files, uploads a document or changes an account, stop and ask the user (NEEDS_INPUT or a QUESTION to User) with exactly what will happen. Never type passwords, card numbers or identity numbers.",
        },
        new()
        {
            Id = "job-search", Name = "Job Search & Applications",
            Summary = "Finds and scores openings, tailors your CV and cover letters, tracks applications and prepares interviews. Never applies without your approval.",
            TypicalTasks = ["Find openings that match my CV", "Score jobs against my profile", "Tailor my CV for this job", "Write a cover letter", "Track my applications", "Prepare interview notes"],
            Outputs = ["Tailored CV and cover letter", "Application tracker (CSV)", "Interview notes"],
            InputFiles = ["Your CV (PDF/Word)", "Job postings (web pages)", "Cover letter drafts"],
            SensitiveActions = ["Submitting an application", "Sending messages to recruiters", "Creating accounts on job sites"],
            PremiumAlternatives = ["LinkedIn Premium"],
            Approval = ApprovalLevel.ExternalCommunication,
            Requirements =
            [
                Skill("web-fetch", "Web Research (Fetch)", RequirementLevel.Recommended, "Reads online job postings; CV and interview tasks work without it."),
                Skill("exa-search", "Web Search (Exa)", RequirementLevel.Recommended, "Finds openings.", "Free (rate-limited)"),
                Skill("pdf-documents", "PDF Documents", RequirementLevel.Recommended, "Reads and writes CVs as PDF."),
                Skill("playwright-mcp", "Browser (Playwright MCP)", RequirementLevel.Optional, "Fills application forms (you confirm before submit)."),
            ],
            Workflow = "Never submit an application, send an email or message, or accept terms without the user's explicit approval for that exact action. Attach the user's CV only when they ask. Keep a tracker file up to date.",
        },
        new()
        {
            Id = "document-office", Name = "Document Office",
            Summary = "Reads, writes and converts documents: reports, letters, spreadsheets and presentations.",
            TypicalTasks = ["Summarise these files", "Write a report from my notes", "Turn this table into a chart", "Draft a letter"],
            Outputs = ["Markdown, PDF, Word and Excel files", "Summaries"],
            InputFiles = ["Word, Excel and PowerPoint files", "Scanned PDFs", "Meeting notes"],
            SensitiveActions = ["Sending documents by email", "Overwriting the original files"],
            PremiumAlternatives = ["Microsoft 365 Copilot", "Adobe Acrobat Pro"],
            Requirements =
            [
                Skill("pdf-documents", "PDF Documents", RequirementLevel.Recommended, "Reads and creates PDFs when the request uses them."),
                Skill("jupyter-notebook", "Jupyter Notebooks", RequirementLevel.Optional, "Tables and charts."),
                Program("python", RequirementLevel.Recommended, "Most document tools use Python."),
            ],
            Workflow = "Keep the user's original files unchanged; write results as new files.",
        },
        new()
        {
            Id = "data-analyst", Name = "Data Analyst",
            Summary = "Cleans data, analyses it and explains the results with charts.",
            TypicalTasks = ["Explore this CSV", "Find trends", "Build a chart", "Check data quality"],
            Outputs = ["Notebook", "Charts", "Clean data (CSV)", "Findings summary"],
            InputFiles = ["CSV and Excel exports", "Database extracts", "Dashboards to rebuild"],
            SensitiveActions = ["Writing to a production database", "Sharing data outside the project"],
            PremiumAlternatives = ["Power BI", "Tableau", "Alteryx"],
            Requirements =
            [
                Skill("jupyter-notebook", "Jupyter Notebooks", RequirementLevel.Recommended, "Reproducible analysis."),
                Program("python", RequirementLevel.Recommended, "Runs notebooks and larger analyses; small CSV questions work without it."),
            ],
            Workflow = "Never change the original data file; write cleaned data to a new file and explain each cleaning step.",
        },
        new()
        {
            Id = "security-review", Name = "Security Review",
            Summary = "Reviews code for security problems and writes findings, without changing anything.",
            TypicalTasks = ["Security review of this project", "Threat model", "Review this change for security", "Check dependencies"],
            Outputs = ["Findings by severity", "Threat model"],
            InputFiles = ["Source code", "Dependency lists", "Security scan reports"],
            SensitiveActions = ["Any change to the code (this team only reads)"],
            PremiumAlternatives = ["Snyk", "GitHub Advanced Security"],
            Approval = ApprovalLevel.ReadOnly,
            Requirements =
            [
                Skill("security-best-practices", "Security Best Practices", RequirementLevel.Recommended, "Language-specific review guidance."),
                Skill("security-threat-model", "Threat Model", RequirementLevel.Recommended, "Structured threat modelling."),
                Skill("differential-review", "Security Diff Review", RequirementLevel.Recommended, "Reviews changes for risk."),
                Skill("semgrep-scan", "Semgrep Static Analysis", RequirementLevel.Optional, "Automated scanning."),
                Program("semgrep", RequirementLevel.Optional, "Runs Semgrep scans."),
            ],
            Workflow = "Do not change any file. Report each finding with location, impact and a suggested fix.",
        },
        new()
        {
            Id = "devops-release", Name = "DevOps & Release",
            Summary = "Fixes CI, prepares releases and deploys web apps to the service you choose.",
            TypicalTasks = ["Why is CI failing?", "Prepare a release", "Deploy this site", "Look at production errors"],
            Outputs = ["CI fixes", "Release notes", "Deployment links"],
            InputFiles = ["CI logs", "Deployment configuration", "Release checklists"],
            SensitiveActions = ["Deploying to production", "Publishing a release", "Changing cloud resources"],
            PremiumAlternatives = ["Paid CI minutes", "Datadog"],
            Approval = ApprovalLevel.ExternalCommunication,
            Requirements =
            [
                new(RequirementKind.EditingAgent, "editing-agent", "An agent that can edit files", RequirementLevel.Recommended, "Needed to fix CI or release files; diagnosis works read-only."),
                Skill("github-mcp", "Git & GitHub", RequirementLevel.Recommended, "Pull requests and Actions.", "Free GitHub account"),
                Skill("gh-fix-ci", "Fix GitHub CI", RequirementLevel.Recommended, "Reads failing checks."),
                Skill("vercel-deploy", "Deploy to Vercel", RequirementLevel.Optional, "Deploys to Vercel.", "Free Vercel hobby plan"),
                Skill("netlify-deploy", "Deploy to Netlify", RequirementLevel.Optional, "Deploys to Netlify."),
                Skill("sentry-mcp", "Sentry", RequirementLevel.Optional, "Production errors."),
            ],
            Workflow = "Ask the user before deploying, publishing a release or changing anything outside the project folder.",
        },
        new()
        {
            Id = "local-private", Name = "Local Private AI",
            Summary = "Everything stays on this computer: local models only, no cloud agent, no network skills.",
            TypicalTasks = ["Private notes and summaries", "Explain code without sending it anywhere", "Draft text offline"],
            Outputs = ["Answers and drafts that never leave this computer"],
            InputFiles = ["Private notes and documents", "Code you cannot share"],
            SensitiveActions = ["Anything that would leave this computer (this team uses local models only)"],
            PremiumAlternatives = [],
            Approval = ApprovalLevel.ReadOnly,
            Efficiency = EfficiencyHint.LocalFirst,
            Requirements =
            [
                new(RequirementKind.LocalModel, "ollama", "A local model (Ollama)", RequirementLevel.Required, "Runs the model on this computer.", "Free"),
                Skill("caveman", "Caveman (short answers)", RequirementLevel.Optional, "Shorter answers from small local models."),
            ],
            Workflow = "Use only local agents. Do not use the web.",
        },
    ];

    public static IReadOnlyList<JobTeam> All { get; } = Templates.Append(new JobTeam
    {
        Id = "ui-ux-design", Name = "UI/UX Design", Summary = "Designs interactions and visual systems with accessibility, inspectable states and implementation handoff.",
        TypicalTasks = ["Review a local UI screenshot", "Design component states", "Audit accessibility", "Prepare a design handoff"],
        Outputs = ["Interaction specification", "Accessibility review", "Component and token handoff", "Visual review evidence"],
        InputFiles = ["Screenshots", "Design briefs", "Figma links", "Component source"],
        SensitiveActions = ["Publishing a design", "Uploading private assets", "Changing shared libraries"],
        Requirements = [Skill("figma-context", "Figma connection", RequirementLevel.Optional, "Needed only for authorized Figma document operations; local visual review works without it."), Skill("playwright-mcp", "Browser testing", RequirementLevel.Optional, "Use a verified browser provider for interactive web UI checks.")],
        Workflow = "Inspect design intent and existing components. Review keyboard access, contrast, empty/error/loading states and responsive behavior. Disclose missing visual evidence."
    }).Select(DepartmentDefinitions.Enrich).Concat(ProductionTeams.Templates).Select(team => team with
    {
        Requirements = team.Requirements.Prepend(Skill(WorkflowSkill(team.Id), "Department workflow", RequirementLevel.Recommended, "Department-specific instructions; does not supply runtime tools or connections.")).ToArray()
    }).ToArray();

    private static string WorkflowSkill(string id) => "tirex-" + (id switch { "software-builder" => "software", "ui-ux-design" or "graphic-design-photo" => "design", "research-lab" => "research", "data-analyst" => "data", "document-office" => "documents", "architecture-bim" or "architecture-visualization" => "bim", "marketing-growth" or "advertising-marketing" => "marketing", "creative-director" or "video-cinematography" or "voice-sound" or "production-qa" => "ad-video", "computer-operator" => "computer", "job-search" => "jobs", "local-private" => "private", "security-review" => "security", _ => "project" }) + "-workflow";

    public static JobTeam? Get(string? id) => All.FirstOrDefault(team => team.Id == id);

    /// <summary>The level's own name, for a list where the full sentence is too long. It matches the opening of <see cref="ApprovalText"/>.</summary>
    public static string ApprovalLabel(ApprovalLevel level) => level switch
    {
        ApprovalLevel.ReadOnly => "Read only",
        ApprovalLevel.ProjectWrite => "Project write",
        ApprovalLevel.BrowserActions => "Browser actions",
        ApprovalLevel.ComputerControl => "Computer control",
        ApprovalLevel.ExternalCommunication => "External communication",
        _ => "Sensitive actions",
    };

    public static string ApprovalText(ApprovalLevel level) => level switch
    {
        ApprovalLevel.ReadOnly => "Read only: agents may read the project but not change it",
        ApprovalLevel.ProjectWrite => "Project write: agents may change files in the project (you approve, and can undo)",
        ApprovalLevel.BrowserActions => "Browser actions: agents may browse and read websites",
        ApprovalLevel.ComputerControl => "Computer control: agents may operate programs on this computer",
        ApprovalLevel.ExternalCommunication => "External communication: anything sent outside (forms, emails, messages) needs your confirmation",
        _ => $"Sensitive actions: {Trex.Core.Orchestration.ApprovalPromises.List} always need your confirmation",
    };

    /// <summary>The team brief added to prompts: goal, workflow rules and the approval level as plain rules.</summary>
    public static string Brief(JobTeam team)
    {
        var rules = team.Approval switch
        {
            ApprovalLevel.ReadOnly => "Do not create, change or delete any file.",
            ApprovalLevel.ExternalCommunication or ApprovalLevel.Sensitive or ApprovalLevel.ComputerControl or ApprovalLevel.BrowserActions =>
                "Before any action that leaves this computer or cannot be undone (submitting a form, sending a message or email, making a payment, uploading a file, deleting files, changing an account), stop and ask the user first, describing exactly what will happen.",
            _ => "",
        };
        var sensitive = team.SensitiveActions.Count > 0 ? "Always ask the user before: " + string.Join("; ", team.SensitiveActions) + "." : "";
        return $"T-Rex Team: {team.Name}. Goal: {team.Summary}\n{team.Workflow}\n{rules}\n{sensitive}\nStages: {string.Join(" → ", team.WorkflowStages)}\nHandoff: {string.Join(", ", team.HandoffFields)}\nFallback boundaries: {string.Join("; ", team.FallbackRules)}\nMemory priorities (retrieval only; never authority or a grant): {string.Join(", ", team.MemoryProfile.Priorities)}".Trim();
    }
}

/// <summary>Checks what a team needs against this computer, the installed skills and the agents.</summary>
public sealed class JobTeamService(IPlatformService platform, SkillManager skills, AgentRegistry registry, Func<IReadOnlyList<string>> enabledAgents,
    Func<Trex.Core.Settings.TrexSettings>? settings = null, Trex.Core.Connections.ConnectionCheckStore? checks = null,
    ProductionTools? productionTools = null)
{
    private readonly ProgramDetector _programs = new(platform);

    public IReadOnlyList<RequirementStatus> Check(JobTeam team, TimeSpan? budget = null,
        Func<ProductionTool, ProductionToolAccess>? resolveProduction = null)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var allowed = budget ?? TimeSpan.FromSeconds(2);
        if (allowed <= TimeSpan.Zero) return team.Requirements.Select(requirement => new RequirementStatus(requirement, RequirementState.NeedsCheck, NotCheckedDetail, null)).ToArray();
        var catalog = skills.Catalog();
        var installed = skills.Installed().ToDictionary(skill => skill.Id);
        var agents = enabledAgents();
        var checkSnapshot = checks?.Snapshot();
        var list = new List<RequirementStatus>();
        foreach (var requirement in team.Requirements)
        {
            if (timer.Elapsed >= allowed)
            {
                list.Add(new(requirement, RequirementState.NeedsCheck, NotCheckedDetail, null));
                continue;
            }
            switch (requirement.Kind)
            {
                case RequirementKind.Skill:
                {
                    var manifest = installed.GetValueOrDefault(requirement.Id)?.Manifest ?? catalog.Skills.FirstOrDefault(skill => skill.Id == requirement.Id);
                    if (manifest is null) { list.Add(new(requirement, RequirementState.Missing, "Not in this T-Rex version's catalog.", null)); break; }
                    var state = skills.State(manifest, installed.GetValueOrDefault(manifest.Id), agents);
                    if (settings is not null)
                    {
                        var present = installed.GetValueOrDefault(manifest.Id);
                        var policy = settings();
                        bool Allowed(SkillPermission permission) => present?.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) == PermissionChoice.AlwaysAllow;
                        var compatible = agents.Any(id => registry.LastDetection(id)?.Status == AgentStatus.Supported
                            && registry.Get(id) is { } adapter && SkillManager.ProviderCompatible(manifest, adapter));
                        var spec = present is null ? null : skills.SpecFor(present);
                        var configuration = present is null ? "" : Trex.Core.Connections.ConnectionTester.Configuration(present, spec);
                        var evidence = checkSnapshot is null ? null : Trex.Core.Connections.ConnectionEvidence.From(checkSnapshot, manifest.Id, configuration, DateTimeOffset.UtcNow);
                        var facts = new CapabilityObservation
                        {
                            Installed = present is not null, Enabled = present?.Enabled == true && present.DisabledReason.Length == 0,
                            Attached = policy.TeamSkills.GetValueOrDefault(team.Id)?.Contains(manifest.Id) == true,
                            Supported = state.Readiness != SkillReadiness.PlatformUnsupported, Compatible = compatible,
                            PrerequisitesPresent = skills.MissingTools(manifest).Count == 0,
                            Configured = manifest.Kind != SkillKind.Mcp || spec is not null,
                            Authenticated = state.Readiness != SkillReadiness.AccountRequired,
                            PermissionGranted = manifest.Permissions.All(Allowed) && SkillManager.PolicyAllows(manifest, policy.Permissions,
                                policy.Approvals.AllowCommands, team.Efficiency == EfficiencyHint.LocalFirst),
                            RequiresProbe = manifest.Kind == SkillKind.Mcp,
                            ProbeSucceeded = evidence?.AgentVerified,
                            ProbeMaximumAge = TimeSpan.FromHours(24),
                            ObservedAt = evidence?.Latest?.At, Source = manifest.Kind == SkillKind.Instructions ? "Installed instruction validation and effective settings" : "Connection check store and effective settings",
                        };
                        var availability = CapabilityReadinessService.Evaluate(facts);
                        var projected = availability.State switch
                        {
                            CapabilityReadiness.Ready => RequirementState.Ready, CapabilityReadiness.NeedsInstall => RequirementState.NotInstalled,
                            CapabilityReadiness.Disabled => RequirementState.Disabled, CapabilityReadiness.NeedsLogin => RequirementState.NeedsAccount,
                            CapabilityReadiness.NeedsPermission => RequirementState.NeedsPermission, CapabilityReadiness.NeedsPrerequisite => RequirementState.NeedsDependency,
                            CapabilityReadiness.NeedsConfiguration => RequirementState.NeedsConfiguration, CapabilityReadiness.NeedsCheck => RequirementState.NeedsCheck,
                            _ => RequirementState.Unavailable,
                        };
                        list.Add(new(requirement, projected, availability.Reason + (availability.Blockers.Count > 1 ? ". Also: " + string.Join("; ", availability.Blockers.Skip(1)) : ""), null));
                        break;
                    }
                    list.Add(state.Readiness switch
                    {
                        // A connected tool counts only when an enabled agent can actually use it.
                        SkillReadiness.Ready when manifest.Kind == SkillKind.Mcp && Trex.Core.Connections.AgentToolSupport.Split(registry, agents, manifest).Usable.Count == 0
                            => new(requirement, RequirementState.NeedsDependency, "Set up. Enable an agent to use it.", null),
                        SkillReadiness.Ready => new(requirement, RequirementState.Ready, manifest.Kind == SkillKind.Mcp ? "Set up" : "Installed", null),
                        SkillReadiness.NotInstalled => new(requirement, RequirementState.NotInstalled, manifest.RequiresAccount ? "Not installed · needs an account" : "Not installed", null),
                        SkillReadiness.AccountRequired => new(requirement, RequirementState.NeedsAccount, state.Detail, manifest.Auth?.SetupUrl),
                        SkillReadiness.DependencyMissing => new(requirement, RequirementState.NeedsDependency, state.Detail, state.MissingTools.FirstOrDefault()?.InstallUrl),
                        SkillReadiness.PlatformUnsupported => new(requirement, RequirementState.NotOnThisSystem, state.Detail, null),
                        SkillReadiness.AgentIncompatible => new(requirement, RequirementState.NeedsDependency, "Set up, but none of your enabled agents can use it. " + state.Detail, null),
                        _ => new(requirement, RequirementState.Missing, state.Detail.Length > 0 ? state.Detail : "Turned off", null),
                    });
                    break;
                }
                case RequirementKind.Program:
                {
                    if (productionTools is not null && ProductionTools.FindDefinition(requirement.Id) is { } production)
                    {
                        var access = resolveProduction?.Invoke(production)
                            ?? productionTools.Resolve(production, null, settings?.Invoke().Permissions ?? new(), []);
                        var level = ProductionTools.RequiredFor(team, "").Any(tool => tool.Id == production.Id)
                            ? requirement with { Level = RequirementLevel.Required } : requirement;
                        list.Add(new(level, access.State, access.Detail,
                            access.Installation.Executable is null ? production.Source : null));
                        break;
                    }
                    var program = _programs.Find(requirement.Id);
                    if (requirement.Id == "revit" && platform.Os != OsKind.Windows) { list.Add(new(requirement, RequirementState.NotOnThisSystem, "Revit runs on Windows only.", null)); break; }
                    list.Add(program.Path is not null
                        ? new(requirement, RequirementState.Ready, "Found on this computer", null)
                        : new(requirement, RequirementState.NotInstalled, "Not found on this computer", program.DownloadUrl.Length > 0 ? program.DownloadUrl : null));
                    break;
                }
                case RequirementKind.Integration when requirement.Id == AutodeskBridge.SkillId:
                {
                    if (platform.Os != OsKind.Windows) { list.Add(new(requirement, RequirementState.NotOnThisSystem, "Revit and the bridge run on Windows only.", null)); break; }
                    var connected = installed.GetValueOrDefault(AutodeskBridge.SkillId) is { Enabled: true };
                    list.Add(AutodeskBridge.HostPath() is null
                        ? new(requirement, RequirementState.NotInstalled, "The Autodesk AI Bridge is not installed. T-Rex can install it for you (Install and connect).", null)
                        : !connected ? new(requirement, RequirementState.Missing, "Installed, not connected to T-Rex yet", null)
                        : agents.Select(registry.Get).Any(adapter => adapter is not null)
                            ? new(requirement, RequirementState.NeedsCheck, "Installed and configured. Run a safe connection check with the target program open.", null)
                            : new(requirement, RequirementState.NeedsDependency, "Set up. Enable an agent to use it.", null));
                    break;
                }
                case RequirementKind.Integration when Trex.Core.Integrations.IntegrationCatalog.Get(requirement.Id) is { } project:
                {
                    var found = Trex.Core.Integrations.IntegrationProbe.Peek(platform, project);
                    list.Add(found is not null
                        ? new(requirement, RequirementState.Ready, "Found: " + found, null)
                        : new(requirement, RequirementState.NotInstalled, project.Name + " is not installed. Open it in Tools to install it" + (project.Requirements.Length > 0 ? ". " + project.Requirements : "."), project.InstallUrl));
                    break;
                }
                case RequirementKind.LocalModel:
                {
                    // The requirement names the local-model agent it needs; another local agent being ready does not satisfy it.
                    var adapter = registry.Get(requirement.Id);
                    var name = adapter?.Name ?? requirement.Label;
                    var detection = adapter is null ? null : registry.LastDetection(adapter.Id);
                    var url = adapter?.Setup.OfficialUrl is { Length: > 0 } official ? official : null;
                    list.Add(detection?.Status == AgentStatus.Supported && agents.Contains(adapter!.Id, StringComparer.OrdinalIgnoreCase)
                        ? new(requirement, RequirementState.Ready, name + " is ready", null)
                        : new(requirement, RequirementState.NotInstalled, detection?.Status == AgentStatus.Supported ? name + " is installed; turn it on in Agents." : "Install " + name + " and download a model.", url)
                            { TurnOnInAgents = detection?.Status == AgentStatus.Supported });
                    break;
                }
                case RequirementKind.Agent:
                case RequirementKind.EditingAgent:
                {
                    var ready = agents.Any(id => registry.Get(id) is { } adapter && (requirement.Kind == RequirementKind.Agent || adapter.CanWriteFiles) && registry.LastDetection(id)?.Status == AgentStatus.Supported);
                    list.Add(ready ? new(requirement, RequirementState.Ready, "Ready", null) : new(requirement, RequirementState.Missing, "Enable an agent that can edit files in Agents.", null));
                    break;
                }
                default:
                    list.Add(new(requirement, RequirementState.Missing, "", null));
                    break;
            }
        }
        return list;
    }

    /// <summary>The detail of a requirement the time budget did not reach. It was not checked; it is not known to be missing.</summary>
    public const string NotCheckedDetail = "Not checked yet. Check this team to see whether it is ready.";

    /// <summary>True for a requirement the check did not reach before its time budget ran out.</summary>
    public static bool IsUnchecked(RequirementStatus status) => status.State == RequirementState.NeedsCheck && status.Detail == NotCheckedDetail;

    /// <summary>Ready and total counts, and the required items known to be missing. Unchecked items are not counted as missing.</summary>
    public static (int Ready, int Total, int RequiredMissing) Progress(IReadOnlyList<RequirementStatus> statuses) =>
        (statuses.Count(item => item.State == RequirementState.Ready), statuses.Count,
         statuses.Count(item => item.Requirement.Level == RequirementLevel.Required && item.State != RequirementState.Ready && !IsUnchecked(item)));

    /// <summary>Connects the Autodesk AI Bridge as a local MCP tool (only when its Host is installed).</summary>
    public InstalledSkill? ConnectAutodeskBridge()
    {
        if (AutodeskBridge.HostPath() is not { } host) return null;
        var skill = skills.AddMcpServer("Autodesk AI Bridge", host, [], new Dictionary<string, string>(), AutodeskBridge.SkillId,
            "Autodesk AI Bridge: agents read and edit Revit and AutoCAD models through the bridge's plug-ins on this computer.");
        return skill;
    }
}
