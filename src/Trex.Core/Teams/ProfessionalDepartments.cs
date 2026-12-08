using Trex.Core.Orchestration;
using Trex.Core.Settings;
using System.Text.RegularExpressions;

namespace Trex.Core.Teams;

public enum RoleActivation { Always, Planned, Sensitive }
public enum ExecutionShape { Direct, Planned, Sensitive }
public enum QualityGateState { Passed, Failed, NotRun, NotApplicable }
public enum DepartmentParallelPolicy { Serial, IndependentReadOnly }
public enum DepartmentRiskClassification { Routine, Sensitive, Uncertain }
public sealed record DepartmentRole(string Id, string Name, string Responsibility, RoleActivation Activation, bool Enabled = true, string AgentId = "", string ModelId = "");
public sealed record DepartmentGate(string Id, string Name, string Evidence, bool Required = true, bool SensitiveOnly = false);
public sealed record DepartmentMemoryProfile(string Id, IReadOnlyList<string> Priorities);
public sealed record DepartmentRun(ExecutionShape Shape, IReadOnlyList<DepartmentRole> Roles, IReadOnlyList<DepartmentGate> Gates, bool RequiresFreshReview)
{
    public RequestKind Classification { get; init; }
    public NeededCapability RequiredCapabilities { get; init; }
    public NeededCapability RecommendedCapabilities { get; init; }
    public IReadOnlyList<TeamRequirement> RequiredTools { get; init; } = [];
    public IReadOnlyList<TeamRequirement> RecommendedTools { get; init; } = [];
    public DepartmentParallelPolicy ParallelPolicy { get; init; } = DepartmentParallelPolicy.Serial;
    public DepartmentRiskClassification RiskClassification { get; init; }
    public IReadOnlyList<string> ExpectedOutputs { get; init; } = [];
    public IReadOnlyList<DepartmentGate> CompletionGates => Gates;
    public string Brief => $"Execution: {Shape}. Responsibilities: {string.Join("; ", Roles.Select(role => role.Name + ": " + role.Responsibility + (role.AgentId.Length > 0 || role.ModelId.Length > 0 ? " [pinned destination " + role.AgentId + "/" + role.ModelId + "]" : "")))}. "
        + "Roles are responsibilities, not additional agent calls. "
        + $"Classification: {Classification}; risk: {RiskClassification}; scheduling policy: {ParallelPolicy}. "
        + $"Required capabilities: {RequiredCapabilities}; recommended: {RecommendedCapabilities}. "
        + $"Expected outputs: {string.Join("; ", ExpectedOutputs)}. "
        + $"Required gates: {string.Join("; ", Gates.Where(gate => gate.Required).Select(gate => gate.Name + " (" + gate.Evidence + ")"))}. "
        + (RequiresFreshReview ? "Sensitive work requires a fresh reviewer context. Do not certify completion without it. " : "Label same-context review as self-review. ")
        + "Report each gate as Passed, Failed, Not run, or Not applicable with evidence. Never infer test success from an agent claim. Serialize overlapping or unknown writes.";
}

public static class DepartmentExecution
{
    public static DepartmentRun Resolve(JobTeam team, RequestIntent intent, IReadOnlyList<string>? relevantFiles = null, bool riskUncertain = false, string taskDescription = "")
    {
        var sensitive = intent.Sensitive.Count > 0 || intent.Wants(NeededCapability.Destructive) || intent.Wants(NeededCapability.ExternalCommunication)
            || riskUncertain || (relevantFiles ?? []).Any(path => IsSensitivePath(path) || path.Contains('*'))
            || intent.Kind == RequestKind.Build && HasSensitiveWorkDescription(taskDescription)
            || team.Id == "architecture-bim" && intent.Has(NeededCapability.AppControl) && intent.Kind == RequestKind.Build;
        var shape = sensitive ? ExecutionShape.Sensitive : intent.Kind is RequestKind.Chat or RequestKind.Question ? ExecutionShape.Direct : ExecutionShape.Planned;
        var roles = team.Roles.Where(role => role.Enabled && (role.Activation == RoleActivation.Always || shape != ExecutionShape.Direct && role.Activation == RoleActivation.Planned || sensitive && role.Activation == RoleActivation.Sensitive)).ToList();
        // A disabled risk role is a customization preference, never a waiver of a mandatory safety gate.
        if (sensitive && roles.All(role => role.Activation != RoleActivation.Sensitive)) roles.Add(new("risk-review", "Risk reviewer", "Check scope, authorization, recovery and source evidence before completion", RoleActivation.Sensitive));
        if (roles.Count == 0) roles.Add(new("executor", "Executor", "Perform the requested task and applicable self-checks", RoleActivation.Always));
        var recommended = intent.Prefers;
        var departmentId = team.OriginId.Length > 0 ? team.OriginId : team.Id;
        if (departmentId == "software-builder" && intent.Kind == RequestKind.Build && intent.Has(NeededCapability.EditProject)) recommended |= NeededCapability.RunShell;
        if (departmentId == "ui-ux-design" && intent.Kind == RequestKind.Build) recommended |= NeededCapability.Browser;
        var writesOrActions = (intent.Needs & (NeededCapability.EditProject | NeededCapability.Destructive | NeededCapability.ExternalCommunication | NeededCapability.ComputerControl | NeededCapability.AppControl)) != 0;
        return new(shape, roles, team.QualityGates.Where(gate => !gate.SensitiveOnly || sensitive).ToArray(), sensitive && intent.Kind == RequestKind.Build)
        {
            Classification = intent.Kind,
            RequiredCapabilities = intent.Needs,
            RecommendedCapabilities = recommended & ~intent.Needs,
            RequiredTools = team.Requirements.Where(requirement => requirement.Level == RequirementLevel.Required).ToArray(),
            RecommendedTools = team.Requirements.Where(requirement => requirement.Level == RequirementLevel.Recommended).ToArray(),
            ParallelPolicy = !sensitive && !writesOrActions && intent.Kind is RequestKind.Question or RequestKind.Plan
                ? DepartmentParallelPolicy.IndependentReadOnly : DepartmentParallelPolicy.Serial,
            RiskClassification = riskUncertain ? DepartmentRiskClassification.Uncertain : sensitive ? DepartmentRiskClassification.Sensitive : DepartmentRiskClassification.Routine,
            ExpectedOutputs = intent.Kind switch
            {
                RequestKind.Chat or RequestKind.Question => ["Direct answer with source evidence and limitations"],
                RequestKind.Plan => ["Bounded plan with dependencies, validation and completion gates"],
                _ => team.Outputs.Count > 0 ? team.Outputs : ["Requested artifact with validation evidence and handoff"],
            },
        };
    }

    private static bool HasSensitiveWorkDescription(string description)
    {
        if (Regex.IsMatch(description, @"\b(?:user\s+auth(?:entication|orization)?|RLS\s+polic(?:y|ies)|database\s+migrat(?:e|ion|ions)|user\s+credentials?|api\s+secrets?)\b|\bfinancial\s+(?:records?|accounts?|transactions?|data)\b|\bpayments?\s+(?:processing|integration|gateway|flows?|records?|data)\b", RegexOptions.IgnoreCase))
            return true;
        // Creative workflows also call Blender, CAD, render and media tools their production environment.
        var operational = Regex.Replace(description,
            @"\b(?:Blender|FreeCAD|OpenSCAD|FFmpeg|media|asset|scene|render|3D)\s+(?:as\s+(?:the\s+)?(?:main\s+)?)?production\b", "", RegexOptions.IgnoreCase);
        return Regex.IsMatch(operational,
            @"\bproduction\s+(?:infrastructure|servers?|(?:live\s+)?databases?|clusters?|live\s+traffic)\b|\b(?:change|update|modify|replace|rewrite|disable)\s+(?:the\s+)?(?:user\s+)?(?:authentication|authorization)\b|\b(?:deploy|promote|push|release|roll\s+out)\b[^\r\n.!?]{0,80}\b(?:to|into|on)\s+production\b",
            RegexOptions.IgnoreCase);
    }

    /// <summary>Positive bounded scope evidence plus narrow intent; general fixes remain planned.</summary>
    public static IReadOnlyList<string> ProveIsolatedTextTask(string project, string request, RequestIntent intent, IReadOnlyList<string>? ignoredFolders = null)
    {
        if (intent.Kind != RequestKind.Build || intent.Sensitive.Count > 0 || request.Length > 400
            || !Regex.IsMatch(request, @"\b(typo|spelling|punctuation|display text|label text)\b", RegexOptions.IgnoreCase)
            || Regex.IsMatch(request, @"\b(and|then|also|across|all|every|auth|migration|production|secret|payment|test)\b", RegexOptions.IgnoreCase)) return [];
        var files = Regex.Matches(request, @"[A-Za-z0-9_.\-]+(?:[/\\][A-Za-z0-9_.\-]+)*\.[A-Za-z0-9]{1,10}").Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length != 1 || IsSensitivePath(files[0]) || !Trex.Core.Projects.ProjectScanner.IsInside(project, files[0])) return [];
        var relative = files[0].Replace('\\', '/');
        if ((ignoredFolders ?? []).Any(ignored => relative.Equals(ignored, StringComparison.OrdinalIgnoreCase) || relative.StartsWith(ignored.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))) return [];
        try
        {
            var full = Path.GetFullPath(Path.Combine(project, files[0]));
            if (!File.Exists(full) || new FileInfo(full).Length > 64 * 1024 || Path.GetExtension(full).ToLowerInvariant() is not (".txt" or ".md" or ".cs" or ".tsx" or ".jsx" or ".html" or ".xaml" or ".axaml")) return [];
            for (var item = new FileInfo(full) as FileSystemInfo; item is not null; item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return [];
                if (item.FullName.Equals(Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase)) break;
            }
            var content = File.ReadAllText(full);
            if (content.Contains('\0') || Regex.IsMatch(content, @"\b(auth(entication|orization)?|migrat(e|ion)|payment|financial|production|password|credentials?|secrets?|access.?token)\b", RegexOptions.IgnoreCase)) return [];
            return files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    private static bool IsSensitivePath(string path) => path.Replace('\\', '/').Split('/').Any(part =>
        part.Equals("auth", StringComparison.OrdinalIgnoreCase) || part.Equals("migrations", StringComparison.OrdinalIgnoreCase)
        || part.Equals("payments", StringComparison.OrdinalIgnoreCase) || part.Equals("production", StringComparison.OrdinalIgnoreCase)
        || part.Equals("secrets", StringComparison.OrdinalIgnoreCase) || part.StartsWith(".env", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Saved choices contain references, not effective grants. Unknown references remain repairable.</summary>
public sealed class DepartmentOverride
{
    public string Instructions { get; set; } = "";
    public List<string> KnowledgePriorities { get; set; } = [];
    public int? MaximumInvocations { get; set; }
    public string? Name { get; set; }
    public Dictionary<string, bool> EnabledRoles { get; set; } = new();
    public Dictionary<string, string> AgentPins { get; set; } = new();
    public Dictionary<string, string> ModelPins { get; set; } = new();
    public List<string> AddedSkills { get; set; } = [];
    public List<string> RemovedRequirements { get; set; } = [];
    public List<string> AddedTools { get; set; } = [];
    public ApprovalLevel? Approval { get; set; }
}

public static class DepartmentCustomization
{
    private static readonly (string Id, string Name)[] Primary =
    [
        ("software-builder", "Software Engineering"),
        ("creative-director", "Advertising Creative Director"),
        ("advertising-marketing", "Copywriting & Marketing"),
        ("graphic-design-photo", "AI Images & Graphic Design"),
        ("modeling-animation", "3D Modeling & Animation"),
        ("video-cinematography", "Video Production & Cinematography"),
        ("voice-sound", "Voice & Sound Production"),
        ("production-qa", "Production Quality Assurance & Editing"),
        ("architecture-visualization", "Architecture & Visualization"),
        ("engineering-cad", "Engineering & CAD"),
        ("research-lab", "Research & Automation"),
    ];

    public static IReadOnlyList<JobTeam> Catalog(TrexSettings settings, ProjectProfile? project = null)
    {
        var all = All(settings);
        var primary = Primary.Select(entry =>
        {
            var team = all.Single(item => item.Id == entry.Id);
            return string.IsNullOrWhiteSpace(settings.DepartmentOverrides.GetValueOrDefault(entry.Id)?.Name)
                ? team with { Name = entry.Name } : team;
        }).ToArray();
        var visible = primary.Select(team => team.Id).ToHashSet(StringComparer.Ordinal);
        return primary.Concat(all.Where(team => !visible.Contains(team.Id) &&
            (JobTeamCatalog.Get(team.Id) is null || settings.DepartmentOverrides.ContainsKey(team.Id)
                || team.Id == settings.ActiveJobTeam || team.Id == project?.Department))).ToArray();
    }

    public static IReadOnlyList<JobTeam> All(TrexSettings settings) => JobTeamCatalog.All.Concat(settings.CustomJobTeams.Where(team => !string.IsNullOrWhiteSpace(team.Id) && JobTeamCatalog.Get(team.Id) is null)).Select(team => Apply(team, settings.DepartmentOverrides.GetValueOrDefault(team.Id))).ToArray();
    /// <summary>
    /// The team in use, when there is one team. It answers which team, never whether a team was chosen: null means "no single team",
    /// and that covers both Automatic and general work. The mode is read from <see cref="TeamChoice"/>, which is the one place that
    /// distinguishes them, so a caller must not treat this null as "nothing was chosen".
    /// </summary>
    public static JobTeam? Resolve(TrexSettings settings, ProjectProfile? project = null)
    {
        var choice = TeamChoice.For(settings, project);
        if (choice.Mode != TeamMode.Specific) return null;
        var id = choice.TeamId;
        var team = Catalog(settings, project).FirstOrDefault(item => item.Id == id);
        if (team is null) return null;
        team = Apply(team, project?.Department == id ? project.DepartmentOverride : null);
        if (project is null || team.ComponentTeamIds.Count == 0) return team;
        var inherited = SourceTeamIds(settings, team).Where(source => source != team.Id)
            .Select(source => project.InactiveDepartmentOverrides.GetValueOrDefault(source)).OfType<DepartmentOverride>().ToArray();
        return team with
        {
            Approval = MergeApproval(inherited.Where(overlay => overlay.Approval.HasValue).Select(overlay => overlay.Approval!.Value).Append(team.Approval)),
            Workflow = string.Join("\n", inherited.Select(overlay => overlay.Instructions.Trim()).Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(value => "Project Team instructions: " + value).Prepend(team.Workflow)),
            MemoryProfile = team.MemoryProfile with { Priorities = team.MemoryProfile.Priorities.Concat(inherited.SelectMany(overlay => overlay.KnowledgePriorities))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() },
        };
    }
    public static JobTeam Duplicate(JobTeam team, string name) => team with { Id = "custom-" + Guid.NewGuid().ToString("N"), Name = name.Trim(), OriginId = team.OriginId.Length > 0 ? team.OriginId : team.Id, OriginRevision = team.Revision };
    public static JobTeam Compose(IReadOnlyList<JobTeam> teams, string name)
    {
        teams = teams.DistinctBy(team => team.Id, StringComparer.Ordinal).ToArray();
        if (teams.Count < 2) throw new ArgumentException("Select two or more distinct Teams.", nameof(teams));
        var primary = teams[0];
        string[] Merge(Func<JobTeam, IEnumerable<string>> values) => teams.SelectMany(values).Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Duplicate(primary, name) with
        {
            ComponentTeamIds = teams.Select(team => team.Id).ToArray(),
            Summary = string.Join(" ", Merge(team => [team.Summary])),
            Approval = MergeApproval(teams.Select(team => team.Approval)),
            Efficiency = teams.Any(team => team.Efficiency == EfficiencyHint.LocalFirst) ? EfficiencyHint.LocalFirst : EfficiencyHint.None,
            Roles = teams.SelectMany(team => team.Roles).DistinctBy(role => role.Id, StringComparer.OrdinalIgnoreCase).ToArray(),
            QualityGates = teams.SelectMany(team => team.QualityGates).Distinct().ToArray(),
            Requirements = teams.SelectMany(team => team.Requirements).GroupBy(item => (item.Kind, item.Id.ToLowerInvariant()))
                .Select(group => group.MinBy(item => item.Level)!).ToArray(),
            TypicalTasks = Merge(team => team.TypicalTasks),
            InputFiles = Merge(team => team.InputFiles),
            Outputs = Merge(team => team.Outputs),
            SensitiveActions = Merge(team => team.SensitiveActions),
            WorkflowStages = Merge(team => team.WorkflowStages),
            HandoffFields = Merge(team => team.HandoffFields),
            FallbackRules = Merge(team => team.FallbackRules),
            MemoryProfile = new(primary.MemoryProfile.Id, Merge(team => team.MemoryProfile.Priorities)),
            MaximumInvocations = teams.Where(team => team.MaximumInvocations.HasValue).Select(team => team.MaximumInvocations).DefaultIfEmpty(null).Min(),
            Workflow = $"Apply only relevant workflows. If instructions conflict, prioritize {primary.Name}. Project rules and existing permissions take precedence.\n"
                + string.Join("\n\n", Merge(team => [team.Workflow])),
        };
    }

    private static ApprovalLevel MergeApproval(IEnumerable<ApprovalLevel> levels)
    {
        var policies = levels.ToArray();
        return policies.Contains(ApprovalLevel.ReadOnly) ? ApprovalLevel.ReadOnly : policies.Max();
    }

    public static JobTeam SaveComposition(TrexSettings settings, IReadOnlyList<JobTeam> teams, string name)
    {
        var composed = Compose(teams, name);
        var existing = settings.CustomJobTeams.FirstOrDefault(team => team.ComponentTeamIds.SequenceEqual(composed.ComponentTeamIds)
            && string.Equals(team.Name, composed.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        settings.CustomJobTeams.Add(composed);
        return composed;
    }

    public static IReadOnlyList<string> SourceTeamIds(TrexSettings settings, JobTeam team)
    {
        var templates = settings.CustomJobTeams.ToLookup(item => item.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string id)
        {
            if (!seen.Add(id)) return;
            foreach (var source in templates[id].SelectMany(item => item.ComponentTeamIds)) Add(source);
        }
        Add(team.Id);
        foreach (var id in team.ComponentTeamIds) Add(id);
        return seen.ToArray();
    }

    public static IReadOnlyList<string>? SkillPins(TrexSettings settings, JobTeam? team) => team is null ? null
        : SourceTeamIds(settings, team).SelectMany(id => settings.TeamSkills.GetValueOrDefault(id) ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static void SelectProjectTeam(ProjectProfile project, string id)
    {
        if (project.Department != id)
        {
            if (project.Department.Length > 0 && project.DepartmentOverride is { } active)
                project.InactiveDepartmentOverrides[project.Department] = active;
            project.DepartmentOverride = project.InactiveDepartmentOverrides.Remove(id, out var saved) ? saved : null;
        }
        project.Department = id;
        project.UseGeneralWork = id.Length == 0;
    }
    public static JobTeam Apply(JobTeam team, DepartmentOverride? overlay)
    {
        if (overlay is null) return team;
        var requirements = team.Requirements.Where(requirement => requirement.Level == RequirementLevel.Required || !overlay.RemovedRequirements.Contains(requirement.Id)).ToList();
        foreach (var id in overlay.AddedSkills.Concat(overlay.AddedTools).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct())
            if (requirements.All(requirement => requirement.Id != id)) requirements.Add(new(RequirementKind.Skill, id, id, RequirementLevel.Recommended, "User selected capability; availability must be checked."));
        return team with
        {
            Name = string.IsNullOrWhiteSpace(overlay.Name) ? team.Name : overlay.Name.Trim(),
            // The ordering is not a permission lattice: customization can recommend a restriction but cannot grant anything.
            Approval = overlay.Approval ?? team.Approval,
            Workflow = string.IsNullOrWhiteSpace(overlay.Instructions) ? team.Workflow : team.Workflow + "\nTeam instructions: " + overlay.Instructions.Trim(),
            MemoryProfile = team.MemoryProfile with { Priorities = team.MemoryProfile.Priorities.Concat(overlay.KnowledgePriorities ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() },
            MaximumInvocations = overlay.MaximumInvocations is { } maximum ? Math.Clamp(maximum, 1, 100) : team.MaximumInvocations,
            Requirements = requirements,
            Roles = team.Roles.Select(role => role with { Enabled = overlay.EnabledRoles.GetValueOrDefault(role.Id, role.Enabled), AgentId = overlay.AgentPins.GetValueOrDefault(role.Id, role.AgentId), ModelId = overlay.ModelPins.GetValueOrDefault(role.Id, role.ModelId) }).ToArray(),
        };
    }
}

internal static class DepartmentDefinitions
{
    public static JobTeam Enrich(JobTeam team)
    {
        var (specialist, review, memory, stages) = team.Id switch
        {
            "software-builder" => ("Software engineer", "Regression and code review", new[] { "architecture", "decisions", "files", "tests", "remaining tasks" }, new[] { "Inspect source and reproduce", "Implement bounded change", "Test and review", "Handoff files and limitations" }),
            "research-lab" => ("Source researcher", "Source and uncertainty review", new[] { "sources", "claims", "contradictions", "research gaps" }, new[] { "Frame question", "Gather primary sources", "Compare evidence", "Publish sourced findings" }),
            "architecture-bim" => ("BIM and drawing analyst", "Units, assumptions and safety review", new[] { "units", "model versions", "assumptions", "issues", "approvals" }, new[] { "Confirm model and units", "Inspect copies", "Check quantities and constraints", "Issue review handoff" }),
            "ui-ux-design" => ("Interaction and visual designer", "Accessibility and visual review", new[] { "design intent", "tokens", "components", "accessibility", "visual evidence" }, new[] { "Inspect users and existing UI", "Design interaction and states", "Review accessibility and visuals", "Hand off implementation guidance" }),
            "marketing-growth" => ("Campaign strategist", "Claims, brand and audience review", new[] { "audience", "brand voice", "claims", "campaign decisions", "metrics" }, new[] { "Inspect audience evidence", "Develop campaign", "Review claims and brand", "Prepare drafts for approval" }),
            "computer-operator" => ("Computer operations specialist", "Target and action safety review", new[] { "targets", "action history", "recovery steps", "confirmations" }, new[] { "Confirm target and scope", "Inspect current UI", "Perform approved actions", "Verify resulting state" }),
            "job-search" => ("Application specialist", "Accuracy and personal data review", new[] { "verified experience", "job requirements", "draft versions", "submission approvals" }, new[] { "Inspect role requirements", "Match verified experience", "Prepare truthful drafts", "Review before submission" }),
            "document-office" => ("Document editor", "Layout, references and consistency review", new[] { "document purpose", "style", "source references", "render evidence" }, new[] { "Inspect source and template", "Draft structured document", "Render and inspect", "Deliver editable artifact" }),
            "data-analyst" => ("Data analyst", "Reproducibility and statistical review", new[] { "schema", "data provenance", "transformations", "assumptions", "validation" }, new[] { "Inspect schema and quality", "Analyze reproducibly", "Validate calculations", "Explain findings and uncertainty" }),
            "security-review" => ("Security investigator", "Exploitability and remediation review", new[] { "trust boundaries", "source evidence", "validated findings", "fix verification" }, new[] { "Establish scope and trust boundaries", "Trace source to sink", "Validate findings", "Report reproducible evidence" }),
            "devops-release" => ("Delivery engineer", "Recovery and environment review", new[] { "environments", "deployment state", "rollback", "release evidence" }, new[] { "Inspect logs and configuration", "Prepare reversible change", "Validate target and recovery", "Obtain release approval" }),
            _ => ("Local analysis specialist", "Privacy and source review", new[] { "local sources", "privacy constraints", "decisions", "limitations" }, new[] { "Verify local destination", "Inspect permitted local context", "Analyze offline", "Disclose limitations" }),
        };
        var required = team.Requirements.ToList();
        var validation = team.Id switch
        {
            "software-builder" => "Changed source and actual focused command/exit/output; reported claims alone are not passed tests",
            "research-lab" => "Source references, claim coverage, dates, contradictions and unresolved evidence gaps",
            "architecture-bim" => "Source model/drawing version, explicit units and inspected quantities; native CAD/BIM editing requires a verified editing tool",
            "ui-ux-design" => "Actual supplied visual evidence, responsive/keyboard states and accessibility findings; disclose unavailable rendering",
            "marketing-growth" => "Audience evidence, supported claims, draft status and a measurable experiment; no invented outcomes",
            "computer-operator" => "Verified application/target before action and observed resulting state; no completion from an unobserved click",
            "job-search" => "Experience checked against supplied sources; truthful draft and no submission without exact action approval",
            "document-office" => "Preserved originals, generated artifact and actual render/inspection evidence or explicit rendering limitation",
            "data-analyst" => "Preserved input, reproducible transformation, row/missingness/units checks and validated calculation output",
            "security-review" => "Authorized scope, current source location, reproduced or clearly unverified impact, read-only findings",
            "devops-release" => "Exact environment, observed checks, rollback preparation and separate approval before production/release action",
            _ => "Verified local destination, local tools only, no network/cloud fallback, actual source evidence",
        };
        var fallback = team.Id switch
        {
            "architecture-bim" => "When native model editing is unavailable, provide bounded document/model analysis with units; never imply CAD/BIM edits occurred",
            "ui-ux-design" => "When image input or rendering is unavailable, disclose missing visual evidence; do not invent an image review from a filename",
            "research-lab" => "When network sources are unavailable, use authorized local sources and preserve contradictions; never fabricate citations",
            "job-search" => "Prepare drafts when submission tools or approval are unavailable; never submit or send automatically",
            "devops-release" => "Keep diagnosis and rollback preparation local when release authorization is absent; never substitute a production destination",
            "local-private" => "Fail closed when no verified local destination remains; never switch to a cloud provider",
            _ => "Preserve completed artifacts and observed evidence; inspect uncertain writes before a compatible authorized provider continues",
        };
        if (!required.Any(item => item.Kind is RequirementKind.EditingAgent or RequirementKind.LocalModel && item.Level == RequirementLevel.Required))
            required.Insert(0, new(RequirementKind.Agent, "enabled-agent", "A usable enabled agent", RequirementLevel.Required, "Runs the department's core workflow."));
        var specialists = team.Id switch
        {
            "software-builder" => new[] { new DepartmentRole("tester", "Behavior tester", "Define acceptance and run relevant regression checks for changed behavior; report actual output", RoleActivation.Planned) },
            "ui-ux-design" => [new("researcher", "User researcher", "Tie interaction decisions to supplied user evidence; label assumptions", RoleActivation.Planned), new("system-designer", "Information and system designer", "Inspect navigation, reusable tokens/components and responsive state coverage", RoleActivation.Planned)],
            "research-lab" => [new("source-evaluator", "Source evaluator", "Check source authority, date, claim coverage and conflicting evidence", RoleActivation.Planned), new("synthesizer", "Evidence synthesizer", "Connect multiple source sets while retaining disagreement and uncertainty", RoleActivation.Planned)],
            "architecture-bim" => [new("coordinator", "BIM coordinator", "Check references, coordinate systems, model versions and drawing consistency", RoleActivation.Planned), new("quantity-reviewer", "Quantity and regulation reviewer", "Validate units, schedules and jurisdiction-specific source assumptions", RoleActivation.Planned)],
            "marketing-growth" => [new("audience-analyst", "Audience analyst", "Separate audience evidence and measured outcomes from estimates", RoleActivation.Planned), new("copy-specialist", "Copy specialist", "Prepare channel-specific variants with supported claims and measurable hypotheses", RoleActivation.Planned)],
            "data-analyst" => [new("data-quality", "Data quality reviewer", "Validate schema, joins, missingness, denominators and input preservation", RoleActivation.Planned), new("statistical-reviewer", "Statistics and visualization reviewer", "Check leakage, uncertainty, chart scales and reproducibility", RoleActivation.Planned)],
            "devops-release" => [new("release-coordinator", "Release coordinator", "Check target identity, dependencies and staged delivery order", RoleActivation.Planned), new("configuration-reviewer", "Configuration reviewer", "Check environment drift, secrets and rollback without changing production implicitly", RoleActivation.Planned)],
            "security-review" => [new("threat-modeler", "Threat modeler", "Inspect assets and trust boundaries within authorized scope", RoleActivation.Planned), new("finding-validator", "Finding validator", "Trace candidate findings to source evidence and calibrate exploitability", RoleActivation.Planned)],
            "document-office" => [new("reference-editor", "Reference editor", "Check citations, cross-references, source attribution and consistent terminology", RoleActivation.Planned), new("layout-reviewer", "Layout reviewer", "Inspect rendered pages and disclose rendering gaps", RoleActivation.Planned)],
            "job-search" => [new("role-matcher", "Role matcher", "Match job requirements against verified experience without invented qualifications", RoleActivation.Planned), new("application-reviewer", "Application reviewer", "Check personal details, draft versions and exact submission authorization", RoleActivation.Planned)],
            "computer-operator" => [new("target-verifier", "Target verifier", "Confirm application, window, selected target and resulting state before acting", RoleActivation.Planned)],
            _ => [new("privacy-reviewer", "Local destination reviewer", "Verify local model and permitted local tools; exclude cloud destinations", RoleActivation.Planned)],
        };
        return team with
        {
            Roles = new DepartmentRole[] { new("executor", specialist, stages[0] + "; " + stages[1], RoleActivation.Always), new("lead", "Department lead", "Resolve goal, dependencies, destinations and bounded scope", RoleActivation.Planned), new("reviewer", review, stages[2] + "; disclose unverified outcomes", RoleActivation.Planned), new("risk-review", "Risk reviewer", "Check authorization, privacy, safety and recovery", RoleActivation.Sensitive) }.Concat(specialists).ToArray(),
            QualityGates = [new("scope", "Scope and source check", "Inspected source, explicit goal and allowed paths"), new("department-review", review, string.Join(", ", memory.Take(3))), new("validation", "Outcome validation", validation), new("sensitive-review", "Fresh risk review", "Fresh reviewer context, scoped approval and recovery evidence", true, true)],
            MemoryProfile = new(team.Id, memory), WorkflowStages = stages, Requirements = required,
            HandoffFields = ["goal", "owner and dependencies", "source evidence and freshness", "changed files / artifacts", "actual command/test status", "gate status and evidence", "remaining tasks", "blocked resources", "risks and approvals", "next action"],
            FallbackRules = [fallback, "Use supported read-only analysis when writes or tools are blocked", "Disclose unavailable independent review", "Never substitute an unavailable pinned agent/model silently"],
        };
    }
}
