using Trex.Core.Agents;
using Trex.Core.Skills;
using Trex.Core.Teams;

namespace Trex.Core.Connections;

public enum CapabilityKind { Skill, Tool, Connector, Program }
public enum CapabilityNextAction { Install, Enable, Permissions, Profile, Repair, Account, Check, Attach, Use, Providers, Existing }

/// <summary>A read-only view over existing owners. It never installs, probes, logs in or grants access.</summary>
public sealed record CapabilityEntry(string Id, string Name, string Purpose, CapabilityKind Kind, bool IsConnector,
    bool Installed, bool Enabled, bool Attached, bool Connected, bool NeedsAttention, bool Recommended,
    string Status, string Account, string Access, string Requirements, string Source,
    IReadOnlyList<string> Providers, IReadOnlyList<string> Teams, CapabilityNextAction NextAction,
    SkillManifest? Manifest = null, ConnectionItem? Connection = null)
{
    public string ReviewIdentity { get; init; } = "";
    public ConnectionCheck? Diagnostic { get; init; }
    public string Readiness { get; init; } = "";
    public IReadOnlyList<string> OutcomeTags { get; init; } = [];
    public string Publisher { get; init; } = "";
    public bool NeedsConfiguration { get; init; }
    /// <summary>
    /// Set for a failed connection check, a broken connection or a skill that needs repair.
    /// Screens colour these as danger from this value, never from the status wording.
    /// </summary>
    public bool Failed { get; init; }
    public string TypeLabel => Kind == CapabilityKind.Skill ? "Skill · workflow instructions"
        : Kind == CapabilityKind.Tool ? IsConnector ? "Connected tool · account connector" : "Connected tool"
        : Kind == CapabilityKind.Connector ? "Connector · service access" : "Local program or integration";
    public string ActionLabel => NextAction switch
    {
        CapabilityNextAction.Install => "Review setup", CapabilityNextAction.Enable => "Enable",
        CapabilityNextAction.Permissions => "Review permissions", CapabilityNextAction.Repair => "Repair setup",
        CapabilityNextAction.Profile => "Review profile limits",
        CapabilityNextAction.Account => "Connect account", CapabilityNextAction.Check => "Check connection",
        CapabilityNextAction.Attach => "Make available to team", CapabilityNextAction.Use => "Use in next task",
        CapabilityNextAction.Providers => "Review agent support", _ => Connection?.Actions.FirstOrDefault()?.Label ?? "Review details",
    };
}

public static class CapabilityHub
{
    /// <summary>What the checks established, in words. It says what was checked, never that anything is verified.</summary>
    internal static string ReadinessText(bool installed, bool configured, bool connected, bool toolChecked, bool agentChecked)
    {
        var setup = installed ? configured ? "Installed and configured." : "Installed; its settings are incomplete." : "Not installed.";
        var connection = connected ? "A check confirmed the connection." : "No check has confirmed the connection.";
        var tests = toolChecked && agentChecked ? "A tool call has been checked and an agent test has run."
            : toolChecked ? "A tool call has been checked; no agent test has run."
            : agentChecked ? "No tool call has been checked, but an agent test has run."
            : "No tool call has been checked and no agent test has run.";
        return setup + " " + connection + " " + tests;
    }

    public static IReadOnlyList<CapabilityEntry> Build(TrexCore core, IReadOnlyList<ConnectionItem> connections,
        IEnumerable<string>? projectFiles = null, JobTeam? team = null, bool localOnly = false, bool useProfileTeam = true)
    {
        var installed = core.Skills.Installed().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        var checks = core.ConnectionChecks.Snapshot();
        var observedAt = DateTimeOffset.UtcNow;
        var manifests = core.Skills.Catalog().Skills.Concat(installed.Values.Select(skill => skill.Manifest))
            .GroupBy(skill => skill.Id, StringComparer.Ordinal).Select(group => installed.GetValueOrDefault(group.Key)?.Manifest ?? group.First());
        var adapters = core.Settings.EnabledAgents.Select(core.Registry.Get).OfType<IAgentAdapter>().ToArray();
        var teams = DepartmentCustomization.All(core.Settings);
        if (useProfileTeam) team ??= DepartmentCustomization.Resolve(core.Settings);
        var files = (projectFiles ?? []).Take(128).ToArray();
        var rows = new List<CapabilityEntry>();
        foreach (var manifest in manifests)
        {
            var skill = installed.GetValueOrDefault(manifest.Id);
            var connection = connections.FirstOrDefault(item => item.SkillId == manifest.Id);
            var state = core.Skills.State(manifest, skill, core.Settings.EnabledAgents);
            var configuration = skill is not null && manifest.Kind == SkillKind.Mcp
                ? ConnectionTester.Configuration(skill, core.Skills.SpecFor(skill)) : "";
            var evidence = ConnectionEvidence.From(checks, manifest.Id, configuration, observedAt);
            var providerRows = adapters.Select(adapter => adapter.Name + ": "
                + (SkillManager.ProviderCompatible(manifest, adapter) ? "Compatible transport; task permissions still apply" : "Not supported: instruction format or provider restriction")).ToArray();
            // Local MCP setup/diagnostics are independent of a conversational executor; agent supply remains separately gated.
            var compatible = manifest.Kind == SkillKind.Mcp || adapters.Any(adapter => SkillManager.ProviderCompatible(manifest, adapter));
            var attached = core.Settings.TeamSkills.GetValueOrDefault(team?.Id ?? "")?.Contains(manifest.Id) == true;
            var denied = skill is not null && (manifest.Permissions.Any(permission => !Enum.IsDefined(permission))
                || skill.PermissionChoices.Any(choice => !Enum.IsDefined(choice.Key) || !Enum.IsDefined(choice.Value) || choice.Value == PermissionChoice.Deny));
            var approval = skill is not null && manifest.Permissions.Any(permission => skill.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime) != PermissionChoice.AlwaysAllow);
            bool ProfileAllows(SkillPermission permission) =>
                SkillManager.PolicyAllows(permission, core.Settings.Permissions, core.Settings.Approvals.AllowCommands, localOnly);
            var blocked = core.Skills.SafeMode || manifest.Kind == SkillKind.Mcp && !core.Settings.Permissions.McpTools
                || !manifest.Permissions.All(ProfileAllows);
            var account = !manifest.RequiresAccount ? "No account needed"
                : skill is null ? "Requires an account; not connected"
                : state.Readiness == SkillReadiness.AccountRequired ? "Account required; login or key missing"
                : connection?.State == ConnectionState.SignInRequired ? "Login required or no longer valid"
                : connection?.State == ConnectionState.Broken ? "Connection failed; authentication or service access may need repair"
                : "Account configured; authenticated access requires a current connection check";
            var limits = manifest.Permissions.Where(permission => !ProfileAllows(permission)).Select(SkillText.Permission).ToArray();
            var access = denied ? "Denied or invalid permission; supply blocked" : blocked ? "Profile/privacy blocks: "
                + (core.Skills.SafeMode ? "safe mode" : limits.Length > 0 ? string.Join(", ", limits) : "connected tools")
                : skill is null ? "Permissions reviewed during setup and task use"
                : approval ? "Approval required when used" : "Within saved permissions; task boundaries still apply";
            var status = "Not installed";
            var next = CapabilityNextAction.Install;
            var connected = false;
            var failed = false;
            if (skill is not null)
            {
                if (denied || blocked) { status = "Access blocked"; next = denied ? CapabilityNextAction.Permissions : CapabilityNextAction.Profile; }
                else if (core.Skills.IntegrityProblem(skill) is { } integrity) { status = "Needs repair: " + integrity; next = CapabilityNextAction.Repair; failed = true; }
                else if (!skill.Enabled) { status = "Disabled"; next = CapabilityNextAction.Enable; }
                else if (!compatible || state.Readiness is SkillReadiness.PlatformUnsupported or SkillReadiness.AgentIncompatible)
                { status = compatible ? state.Detail : "No enabled compatible agent"; next = CapabilityNextAction.Providers; }
                else if (state.Readiness == SkillReadiness.DependencyMissing) { status = "Runtime or dependency missing"; next = CapabilityNextAction.Repair; }
                else if (state.Readiness == SkillReadiness.AccountRequired || connection?.State == ConnectionState.SignInRequired)
                { status = "Needs login or account key"; next = CapabilityNextAction.Account; }
                else if (state.Readiness == SkillReadiness.Broken) { status = "Needs repair"; next = CapabilityNextAction.Repair; failed = true; }
                else if (manifest.Kind == SkillKind.Mcp)
                {
                    var latest = evidence.Latest;
                    connected = latest?.Ok == true;
                    failed = latest?.Ok == false;
                    status = latest switch
                    {
                        { Ok: false } => "Connection check failed · " + Trex.Core.Runtime.Redactor.Redact(latest.Message),
                        _ when evidence.AgentVerified => "AI-tested · " + (core.Registry.Get(evidence.Agent!.Agent)?.Name ?? ConnectionCheckNames.Agent(evidence.Agent!.Agent)),
                        { ToolVerified: true } => "Tool verified · agent unverified",
                        { Ok: true } when latest == evidence.Handshake => "Connected · connection checked only; not yet tested with an AI",
                        { Ok: true } => "Connected · operation unverified",
                        _ => "Configured · connection unverified",
                    };
                    next = connected ? attached ? CapabilityNextAction.Use : CapabilityNextAction.Attach : CapabilityNextAction.Check;
                }
                else { status = approval ? "Instructions validated · approval when used" : "Instructions validated"; next = attached ? CapabilityNextAction.Use : CapabilityNextAction.Attach; }
            }
            var recommendedTeams = teams.Where(item => item.Requirements.Any(requirement => requirement.Kind == RequirementKind.Skill && requirement.Id == manifest.Id)).Select(item => item.Name).ToArray();
            var recommended = team?.Requirements.Any(requirement => requirement.Kind == RequirementKind.Skill && requirement.Id == manifest.Id) == true
                || SkillManager.RecommendedForProject(manifest, files);
            var diagnosticEvidence = checks.GetValueOrDefault("diagnostic|" + manifest.Id);
            var agentVerified = connected && evidence.AgentVerified;
            var toolVerified = connected && (agentVerified || evidence.Diagnostic is { Ok: true, ToolVerified: true });
            rows.Add(new(manifest.Id, manifest.Name, Trex.Core.Runtime.Redactor.Redact(manifest.Description), manifest.Kind == SkillKind.Instructions ? CapabilityKind.Skill : CapabilityKind.Tool,
                manifest.RequiresAccount, skill is not null, skill?.Enabled == true, attached, connected,
                skill is not null && next is not (CapabilityNextAction.Use or CapabilityNextAction.Attach), recommended,
                status, account, access, state.MissingTools.Count > 0 ? string.Join(", ", state.MissingTools.Select(item => item.Label))
                    : manifest.RequiredTools.Count > 0 ? string.Join(", ", manifest.RequiredTools) : "No extra runtime declared",
                Trex.Core.Runtime.Redactor.Redact(manifest.Source is { } source ? source.Repository + " @ " + source.Commit : manifest.Homepage.Length > 0 ? manifest.Homepage : "Local user-supplied content"),
                providerRows, recommendedTeams, next, manifest, connection)
            { ReviewIdentity = Identity(manifest, skill, core), Diagnostic = diagnosticEvidence, Failed = failed,
                OutcomeTags = Outcomes(manifest.Id), Publisher = manifest.Author,
                NeedsConfiguration = skill is null || next is not (CapabilityNextAction.Use or CapabilityNextAction.Attach),
                Readiness = manifest.Kind != SkillKind.Mcp ? "" : ReadinessText(skill is not null, skill is not null && core.Skills.SpecFor(skill) is not null, connected, toolVerified, agentVerified) });
        }
        // Native integrations without a catalog package stay visible, without duplicating package cards.
        foreach (var item in connections.Where(item => item.SkillId.Length == 0
            && ConnectionCatalog.Get(item.Id)?.SkillIds?.Any(id => rows.Any(row => row.Id == id)) != true))
            rows.Add(new("connection:" + item.Id, item.Name, Trex.Core.Runtime.Redactor.Redact(item.Detail), item.Category == "Web services" ? CapabilityKind.Connector : CapabilityKind.Program,
                item.Category == "Web services" || item.Id == "gh",
                item.State is ConnectionState.Connected or ConnectionState.Configured or ConnectionState.InstalledNotConnected or ConnectionState.SignInRequired,
                item.State == ConnectionState.Connected, false, item.State == ConnectionState.Connected && item.Method is not (ConnectionMethod.FilesOnly or ConnectionMethod.OpenProjectOnly),
                item.State is ConnectionState.Broken or ConnectionState.SignInRequired or ConnectionState.DependencyMissing,
                ConnectionService.ForTeam([item], team?.Id).Count > 0, ConnectionUiText(item),
                item.Id == "gh" ? "Uses the CLI's own account; inspect its status"
                    : item.Category == "Web services" ? "Provider authorization is not verified; this entry does not connect an account" : "Account requirements depend on the native integration",
                "Existing project and command permissions apply", item.Detail, "Built-in integration catalog", [], [], CapabilityNextAction.Existing, Connection: item)
            { Failed = item.State == ConnectionState.Broken });
        return rows.OrderByDescending(item => item.Recommended).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<string> Outcomes(string id) => id switch
    {
        "comfyui" => ["Generate image", "Create image", "Edit image"],
        "rembg" => ["Remove background", "Transparent image", "Cutout"],
        "real-esrgan" => ["Upscale", "Upscale image", "Restore image"],
        "ffmpeg" => ["Edit video", "Convert video", "Extract frames", "Make subtitles"],
        "whisper-cpp" => ["Make subtitles", "Transcribe audio", "Video captions"],
        "pyscenedetect" => ["Edit video", "Detect scenes", "Split clips"],
        "pdf-documents" => ["Analyze PDF", "Read PDF", "Create PDF"],
        "systematic-debugging" or "tirex-software-workflow" => ["Debug code", "Fix errors", "Investigate bug"],
        _ => [],
    };

    private static string Identity(SkillManifest manifest, InstalledSkill? skill, TrexCore core)
    {
        var data = System.Text.Json.JsonSerializer.Serialize(new { Manifest = manifest,
            Files = skill?.FileHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Connection = skill is not null && manifest.Kind == SkillKind.Mcp ? ConnectionTester.Configuration(skill, core.Skills.SpecFor(skill)) : "" });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)));
    }

    private static string ConnectionUiText(ConnectionItem item) => item.Method is ConnectionMethod.FilesOnly or ConnectionMethod.OpenProjectOnly
        ? item.State == ConnectionState.Connected ? "Available for files/projects; no live app control" : ConnectionItem.StateText(item.State)
        : ConnectionItem.StateText(item.State);

    public static IReadOnlyList<CapabilityEntry> Filter(IEnumerable<CapabilityEntry> rows, string query, string category, string type) => rows
        .Where(item => category switch { "Installed" => item.Installed, "Available" => !item.Installed, "Connected" => item.Connected,
            "Recommended" => item.Recommended, "Needs attention" => item.NeedsAttention,
            "Needs configuration" => item.NeedsConfiguration, _ => true })
        .Where(item => type switch { "Skills" => item.Kind == CapabilityKind.Skill, "Connected tools" => item.Kind == CapabilityKind.Tool,
            "Connectors" => item.IsConnector, "Programs" => item.Kind == CapabilityKind.Program, _ => true })
        .Where(item => string.IsNullOrWhiteSpace(query) || query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => new[] { item.Name, item.Id, item.Purpose, item.Source, item.Requirements, item.Publisher }
                .Concat(item.Teams).Concat(item.OutcomeTags).Concat(item.Manifest?.Tags ?? [])
                .Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase)))).ToArray();
}
