using Trex.Core.Connections;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

public sealed partial class SkillsPage
{
    private async Task ShowSetupFailureAsync(Exception error, string stage) =>
        await Window.Dialogs.ShowAsync("Setup paused", CapabilityFailureView.Build(error, stage), ["Close"]);
    private SkillSetupService SetupService => new(Workspace.Core.Skills, Workspace.Settings, Workspace.SaveSettings, ReviewSkillSecurityAsync);
    private SkillSetupJournal SetupJournal => new(Workspace.Core.Skills, Workspace.Settings, Workspace.SaveSettings);

    /// <summary>Captures the destination team before any asynchronous setup work.</summary>
    /// <param name="recommended">
    /// The skills "Set up recommended" proposes (not deferred, not needing an account, installable). Only these start
    /// checked; every team skill stays listed. Null checks every non-optional skill.
    /// </param>
    public async Task SetupForTeamAsync(JobTeam team, IReadOnlyCollection<string>? recommended = null)
    {
        var previous = SetupJournal.Latest(team.Id);
        if (previous is not null)
        {
            var history = Kit.Column(8, Kit.Text("Completed installations, permissions and accounts remain in their existing owners. Retry checks current state; it does not repeat successful downloads.", "small"));
            var installedNames = Workspace.Core.Skills.Installed().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
            var catalogNames = Workspace.Core.Skills.Everything().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
            string SkillName(string id) => installedNames.GetValueOrDefault(id)?.Manifest.Name ?? catalogNames.GetValueOrDefault(id)?.Name ?? id;
            foreach (var item in previous.Items) history.Children.Add(Kit.Text($"{SkillName(item.SkillId)}: {SetupStateWords(item.State)} · {item.Detail}", "small"));
            var choice = await Window.Dialogs.ShowAsync("Previous setup for " + team.Name, new ScrollViewer { Content = history, MaxHeight = 400 }, ["Resume", "Review new selection", "Review undo", "Cancel"]);
            if (choice == 0)
            {
                foreach (var item in previous.Items)
                    if (!await SetupSkillAsync(item.SkillId, team.Id, previous.Id)) break;
                Refresh(); Workspace.NotifyConnectionsChanged(); return;
            }
            if (choice == 2) { await UndoSetupAsync(previous); return; }
            if (choice != 1) return;
        }
        var ids = team.Requirements.Where(requirement => requirement.Kind == RequirementKind.Skill)
            .Select(requirement => requirement.Id).Distinct(StringComparer.Ordinal).ToList();
        var chosen = ids.ToDictionary(id => id, id => recommended?.Contains(id)
            ?? team.Requirements.Any(requirement => requirement.Id == id && requirement.Level != RequirementLevel.Optional));
        var rows = Kit.Column(8, Kit.Text($"Review capabilities for {team.Name}. Each selected item opens its own source, permission and destination review. Cancel or close leaves completed items available for retry.", "small"));
        foreach (var id in ids)
        {
            var manifest = Workspace.Core.Skills.ManifestOf(id);
            var status = SetupService.Inspect(id, team.Id);
            var check = new CheckBox { Content = manifest?.Name ?? id, IsChecked = chosen[id] };
            var captured = id;
            check.IsCheckedChanged += (_, _) => chosen[captured] = check.IsChecked == true;
            rows.Children.Add(Kit.Column(2, check, Kit.Text(status.Detail, "caption")));
        }
        if (await Window.Dialogs.ShowAsync($"Set up {team.Name}", new ScrollViewer { Content = rows, MaxHeight = 460 }, ["Review selected", "Cancel"]) != 0) return;
        var selected = ids.Where(id => chosen[id]).ToArray();
        if (selected.Length == 0) return;
        var job = SetupJournal.Begin(team.Id, selected);
        foreach (var id in selected) if (!await SetupSkillAsync(id, team.Id, job.Id)) break;
        Refresh();
        Workspace.NotifyConnectionsChanged();
    }

    public Task SetupSkillForTeamAsync(string skillId, string teamId)
    {
        var previous = SetupJournal.Latest(teamId);
        var job = previous?.Items.Any(item => item.SkillId == skillId) == true ? previous : SetupJournal.Begin(teamId, [skillId]);
        return SetupSkillAsync(skillId, teamId, job.Id);
    }

    private async Task<bool> SetupSkillAsync(string skillId, string teamId, string jobId)
    {
        var teamName = DepartmentCustomization.All(Workspace.Settings).FirstOrDefault(team => team.Id == teamId)?.Name ?? teamId;
        while (true)
        {
            var manager = Workspace.Core.Skills;
            var installed = manager.Installed().FirstOrDefault(skill => skill.Id == skillId);
            var manifest = installed?.Manifest ?? manager.ManifestOf(skillId);
            if (manifest is null)
            {
                await Window.Dialogs.MessageAsync("This step is not available", $"{skillId} is not available in this catalog. The saved reference for {teamName} is retained. Choose an alternative provider from the team configuration.");
                SetupJournal.Pause(jobId, skillId); return false;
            }
            var result = SetupService.Inspect(skillId, teamId);
            var state = manager.State(manifest, installed, Workspace.Settings.EnabledAgents);
            var actions = new List<(string Label, Func<Task> Action)>();
            if (installed is null) actions.Add(("Review install", () => InstallAsync(manifest)));
            else
            {
                if (!installed.Enabled && installed.DisabledReason.Length == 0)
                    actions.Add(("Enable globally", () => { manager.SetEnabled(skillId, true); return Task.CompletedTask; }));
                if (manifest.Kind == SkillKind.Mcp)
                    actions.Add(("Configure / repair", async () => { await new ConnectWizard(Window).RunAsync(skillId); }));
                if (manifest.RequiresAccount) actions.Add(("Connect account", () => ConnectByIdAsync(skillId)));
                actions.Add(("Permissions", () => ReviewPermissionsAsync(installed)));
                if (!result.Attached && installed.Enabled)
                    actions.Add(("Validate and attach", async () => { await SetupService.ApplyAsync(skillId, teamId, false, true, null, CancellationToken.None); }));
                actions.Add((manifest.Kind == SkillKind.Instructions ? "Validate instructions" : "Check connection", async () =>
                {
                    if (manifest.Kind == SkillKind.Instructions)
                        await Window.Dialogs.MessageAsync("Instruction validation", SetupService.Inspect(skillId, teamId).Detail + ". No runtime, browser, account or AI execution was tested.");
                    else await ProbeConnectionAsync(installed);
                }));
                if (manifest.Kind == SkillKind.Mcp)
                    actions.Add(("AI test (may use quota)", () => TestThroughAgentAsync(skillId)));
                if (!result.Validated && manifest.Kind == SkillKind.Instructions)
                    actions.Add(("Review reinstall", () => InstallAsync(manifest)));
            }
            foreach (var tool in state.MissingTools.Where(tool => tool.InstallUrl.Length > 0))
                actions.Add(("Get " + tool.Label, () => { Workspace.Core.Platform.OpenUrl(new Uri(tool.InstallUrl)); return Task.CompletedTask; }));
            actions.Add(("Done / pause", () => Task.CompletedTask));
            var selectedAction = 0;
            var body = Kit.Column(8,
                Kit.Text(manifest.Description, "body"),
                Kit.Text("Destination: " + Trex.Core.Runtime.Redactor.RedactPaths(Workspace.Core.Platform.Paths.Skills) + ". This T-Rex profile only, for team " + teamName + ".", "small"),
                Kit.Text("Source: " + SourceText(manifest), "small"),
                Kit.Text($"Installed: {(result.Installed ? "yes" : "no")} · Globally enabled: {(result.Enabled ? "yes" : "no")} · Attached to this team: {(result.Attached ? "yes" : "no")}", "small"),
                Kit.Text(result.Detail, "body"),
                Kit.Text("Prerequisites / compatibility: " + (state.Detail.Length > 0 ? state.Detail : "Configured agents: " + string.Join(", ", Workspace.Settings.EnabledAgents.Select(id => Workspace.Core.Registry.Get(id)?.Name ?? id))), "small"),
                Kit.Text(RelationshipText(skillId), "caption"),
                Kit.Text("Permissions: " + (installed is null ? "New permissions start as Ask each time." : string.Join(", ", installed.PermissionChoices.Select(pair => SkillText.Permission(pair.Key) + ": " + SkillText.Choice(pair.Value)))), "small"),
                Kit.Text(SkillCosts.Explanation(SkillCosts.Of(manifest)) + " Agent AI tests may consume the selected agent's quota. Installation, validation, account checks and AI tests are distinct.", "small"),
                Kit.Text(CheckText(manifest), "caption"));
            body.Children.Add(Kit.SettingRow("Next action", "Choose a single reviewed step. Completed steps are retained when you pause.",
                Kit.Combo(actions.Select((action, index) => (index, action.Label)), 0, value => selectedAction = value, 220)));
            foreach (var text in body.Children.OfType<TextBlock>()) text.TextWrapping = TextWrapping.Wrap;
            var choice = await Window.Dialogs.ShowAsync($"Set up the {manifest.Name}", new ScrollViewer { Content = body, MaxHeight = 470 }, ["Run the chosen step", "Done / pause"]);
            if (choice != 0 || selectedAction >= actions.Count - 1)
            {
                SetupJournal.Pause(jobId, skillId);
                return result.Attached && result.Validated && result.Enabled;
            }
            try { await SetupJournal.ExecuteAsync(jobId, skillId, actions[selectedAction].Label, actions[selectedAction].Action); }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException or HttpRequestException or InvalidOperationException)
            {
                await ShowSetupFailureAsync(ex, "Setup");
            }
            Refresh();
            Workspace.NotifyConnectionsChanged();
        }
    }

    private async Task UndoSetupAsync(SetupJournalJob job)
    {
        var installed = Workspace.Core.Skills.Installed().ToDictionary(skill => skill.Id);
        var removals = new Dictionary<string, CheckBox>();
        var body = Kit.Column(8, Kit.Text("Detach only attachments added by this setup. Existing installations and provider accounts are retained. Select removal only for a new unused installation; removing it also removes its local credentials and managed package through the existing installer. Shared, changed or pre-existing installations are retained even if selected. Undo is recoverable per item; it is not an atomic installer transaction.", "small"));
        var installedNames = Workspace.Core.Skills.Installed().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        var catalogNames = Workspace.Core.Skills.Everything().ToDictionary(skill => skill.Id, StringComparer.Ordinal);
        string CapabilityName(string id) => installedNames.GetValueOrDefault(id)?.Manifest.Name ?? catalogNames.GetValueOrDefault(id)?.Name ?? id;
        string TeamLabel(string id) => JobTeamCatalog.Get(id)?.Name ?? id;
        string AgentLabel(string id) => Workspace.Core.Registry.Get(id)?.Name ?? id;
        foreach (var item in job.Items)
        {
            body.Children.Add(Kit.Text(CapabilityName(item.SkillId) + (item.WasAttached ? " · prior attachment retained" : item.AddedAttachment ? " · remove setup attachment" : " · no recorded setup attachment"), "small"));
            if (item.WasInstalled || !installed.ContainsKey(item.SkillId)) continue;
            var consumers = Workspace.Settings.TeamSkills.Where(pair => pair.Key != job.TeamId && pair.Value.Contains(item.SkillId)).Select(pair => TeamLabel(pair.Key))
                .Concat(Workspace.Settings.AgentSkills.Where(pair => pair.Value.Contains(item.SkillId)).Select(pair => AgentLabel(pair.Key))).ToArray();
            var check = new CheckBox { Content = "Remove new installation: " + CapabilityName(item.SkillId) + (consumers.Length > 0 ? " · used by " + string.Join(", ", consumers) : " · no other saved consumers"), IsChecked = false, IsEnabled = consumers.Length == 0 };
            removals[item.SkillId] = check; body.Children.Add(check);
        }
        if (await Window.Dialogs.ShowAsync("Review setup undo", new ScrollViewer { Content = body, MaxHeight = 440 }, ["Undo selected setup changes", "Cancel"]) != 0) return;
        await SetupJournal.UndoAsync(job.Id, removals.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToHashSet());
        Refresh(); Workspace.NotifyConnectionsChanged();
    }

    private async Task ReviewPermissionsAsync(InstalledSkill installed)
    {
        var choices = new Dictionary<SkillPermission, PermissionChoice>(installed.PermissionChoices);
        var rows = Kit.Column(8, Kit.Text("These are profile-wide skill permissions. Attaching the skill to a team does not override a denial, and does not give it access to a project.", "small"));
        foreach (var permission in installed.Manifest.Permissions)
        {
            var captured = permission;
            rows.Children.Add(Kit.SettingRow(SkillText.Permission(permission), null,
                Kit.Combo([(PermissionChoice.AskEachTime, "Ask each time"), (PermissionChoice.Deny, "Deny"), (PermissionChoice.AlwaysAllow, "Always allow")],
                    choices.GetValueOrDefault(permission, PermissionChoice.AskEachTime), value => choices[captured] = value, 170)));
        }
        if (await Window.Dialogs.ShowAsync("Review permissions", rows, ["Save", "Cancel"]) != 0) return;
        foreach (var pair in choices) Workspace.Core.Skills.SetPermission(installed.Id, pair.Key, pair.Value);
    }

    private async Task UpdateOneAsync(InstalledSkill installed)
    {
        var update = Workspace.Core.Skills.AvailableUpdates().FirstOrDefault(item => item.Installed.Id == installed.Id);
        if (update.Available is null) return;
        if (!await Window.ConfirmAsync("Update " + installed.Manifest.Name + "?",
            $"{installed.Manifest.Version} -> {update.Available.Version}. {SourceText(update.Available)} Existing permission choices are retained; newly requested permissions require approval. Other skills are unchanged.", "Update", "Cancel")) return;
        var choices = update.Available.Permissions.ToDictionary(permission => permission,
            permission => installed.PermissionChoices.GetValueOrDefault(permission, PermissionChoice.AskEachTime));
        await Workspace.Core.Skills.InstallAsync(update.Available, choices, null, CancellationToken.None, ReviewSkillSecurityAsync);
        if (!installed.Enabled) Workspace.Core.Skills.SetEnabled(installed.Id, false);
        Workspace.Core.ConnectionChecks.Forget(installed.Id);
        Refresh();
    }

    private async Task TestThroughAgentAsync(string skillId)
    {
        var installed = Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == skillId);
        if (Workspace.Core.Skills.SafeMode || installed is null || !installed.Enabled || installed.PermissionChoices.Values.Contains(PermissionChoice.Deny))
            throw new SkillException("Review global enablement, safe mode and denied permissions before testing with an agent.");
        if (!await Window.ConfirmAsync("Run an AI connection test?", "A safe read-only tool test runs through the connection T-Rex already uses, with the agent you selected. It may use up the provider's quota. A successful connection check alone does not prove the AI can use it.", "Run AI test", "Cancel")) return;
        await new ConnectWizard(Window).TestWithAgentAsync(skillId);
    }

    private async Task ProbeConnectionAsync(InstalledSkill installed)
    {
        if (Workspace.Core.Skills.SafeMode || !installed.Enabled || installed.PermissionChoices.Values.Contains(PermissionChoice.Deny))
            throw new SkillException("Enable this skill and review denied permissions before testing.");
        var spec = Workspace.Core.Skills.SpecFor(installed) ?? throw new SkillException("Complete configuration and account setup first.");
        if (!await Window.ConfirmAsync("Check this connection?", "This check starts the server or contacts its endpoint, then lists the tools it offers. It does not call an AI model or run a listed tool.", "Check", "Cancel")) return;
        var probe = await Workspace.Core.McpProbe.TestAsync(spec, CancellationToken.None, TimeSpan.FromSeconds(30));
        // Do not replace the separately stored agent/AI check with a handshake result.
        Workspace.Core.ConnectionChecks.RecordHandshake(new() { SkillId = installed.Id, Agent = "T-Rex MCP handshake",
            Ok = probe.Ok, Message = probe.Message, Configuration = ConnectionTester.Configuration(installed, spec) });
        Workspace.NotifyConnectionsChanged();
        await Window.Dialogs.MessageAsync(probe.Ok ? "Connection check passed" : "Connection check failed", probe.Message + "\nScope: the connection check and the tool list only. The AI test is separate.");
    }

    /// <summary>A recorded setup state in words. The journal keeps its value; only the line a person reads changes.</summary>
    private static string SetupStateWords(SetupItemState state) => state switch
    {
        SetupItemState.Pending => "Not started",
        SetupItemState.Running => "Running",
        SetupItemState.Completed => "Finished",
        SetupItemState.Failed => "Failed",
        SetupItemState.Cancelled => "Cancelled",
        SetupItemState.Skipped => "Skipped",
        _ => state.ToString(),
    };

    private static string SourceText(SkillManifest manifest) => BundledWorkflows.Payload(manifest) is not null
        ? $"T-Rex bundled workflow {manifest.Version}; reviewed local content, SHA-256 checked; no download or executable dependency."
        : SpecKitPackage.IsBundled(manifest) ? $"T-Rex bundled package {manifest.Version}; {manifest.Source?.Repository} content vendored unmodified, per-file SHA-256 checked; installs offline, no download."
        : manifest.Kind == SkillKind.Instructions ? $"{manifest.Source?.Repository}, pinned {manifest.Source?.Commit}; per-file SHA-256 verification."
        : manifest.Mcp?.Transport == "http" ? $"Hosted endpoint {manifest.Mcp.Url}"
        : $"{manifest.Mcp?.Command} {string.Join(' ', manifest.Mcp?.Args ?? [])}";

    private string RelationshipText(string skillId)
    {
        var teams = Workspace.Settings.TeamSkills.Where(pair => pair.Value.Contains(skillId)).Select(pair => JobTeamCatalog.Get(pair.Key)?.Name ?? pair.Key);
        var agents = Workspace.Settings.AgentSkills.Where(pair => pair.Value.Contains(skillId)).Select(pair => Workspace.Core.Registry.Get(pair.Key)?.Name ?? pair.Key);
        return "Teams: " + string.Join(", ", teams.DefaultIfEmpty("none attached")) + ". Agent assignments: " + string.Join(", ", agents.DefaultIfEmpty("none pinned")) + ".";
    }

    /// <summary>The agent a check recorded, by the name a person reads. A recorded non-AI name becomes words.</summary>
    private string CheckedBy(string agent) => Workspace.Core.Registry.Get(agent)?.Name ?? ConnectionCheckNames.Agent(agent);

    private string CheckText(SkillManifest manifest)
    {
        if (manifest.Kind == SkillKind.Instructions) return "Instructions can be validated; they do not have a live connection or an AI test.";
        var check = Workspace.Core.ConnectionChecks.Get(manifest.Id);
        var handshake = Workspace.Core.ConnectionChecks.GetHandshake(manifest.Id);
        var handshakeText = handshake is null ? "Connection check: not recorded. " : $"Connection check: {(handshake.Ok ? "passed" : "failed")} {Kit.Ago(handshake.At)}. This did not call a tool or test AI access. ";
        if (check is null) return handshakeText + "AI test: not run.";
        var installed = Workspace.Core.Skills.Installed().FirstOrDefault(skill => skill.Id == manifest.Id);
        var current = installed is not null && check.Configuration == ConnectionTester.Configuration(installed, Workspace.Core.Skills.SpecFor(installed));
        var scope = check.Configuration.StartsWith("api-auth|", StringComparison.Ordinal) ? "Account authentication only; AI test not recorded" : "Deeper check";
        return handshakeText + $"{scope}: {(check.Ok ? "passed" : "failed")} {Kit.Ago(check.At)}, checked by {CheckedBy(check.Agent)}{(check.Tool.Length > 0 ? ", tool " + check.Tool : "")}. {(current ? "Configuration matches; effective permissions still apply." : "Configuration differs or scope is limited: needs a fresh check.")} {check.Message}";
    }

    private void RefreshSetupLists()
    {
        _recommended.Children.Clear(); _needsSetup.Children.Clear();
        var installed = Workspace.Core.Skills.Installed().ToDictionary(skill => skill.Id);
        var team = DepartmentCustomization.Resolve(Workspace.Settings, Workspace.Project);
        var recommended = team?.Requirements.Where(requirement => requirement.Kind == RequirementKind.Skill).Select(requirement => requirement.Id).ToHashSet() ?? [];
        foreach (var manifest in Workspace.Core.Skills.Everything())
        {
            installed.TryGetValue(manifest.Id, out var own);
            if (recommended.Contains(manifest.Id) || team is null && manifest.Recommended) _recommended.Children.Add(Card(manifest, own));
            if (own is not null && (Workspace.Core.Skills.State(manifest, own, Workspace.Settings.EnabledAgents).Readiness != SkillReadiness.Ready
                || own.PermissionChoices.Values.Any(choice => choice != PermissionChoice.AlwaysAllow)
                || team is not null && recommended.Contains(manifest.Id) && Workspace.Settings.TeamSkills.GetValueOrDefault(team.Id)?.Contains(manifest.Id) != true)
                || own is null && recommended.Contains(manifest.Id)) _needsSetup.Children.Add(Card(manifest, own));
        }
        if (_needsSetup.Children.Count == 0) _needsSetup.Children.Add(Kit.Text("No known setup blockers in this selection. Tool connections, this project's permissions and the task's requirements are checked separately.", "small"));
    }
}
