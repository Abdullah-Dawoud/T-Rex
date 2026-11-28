using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class TeamsPage
{
    public async Task CheckConnectionsAsync(JobTeam team)
    {
        var core = Workspace.Core;
        var attached = Workspace.Settings.TeamSkills.GetValueOrDefault(team.Id) ?? [];
        var installed = core.Skills.Installed().ToDictionary(skill => skill.Id);
        var reviewed = new List<(InstalledSkill Skill, McpServerSpec Spec, string Configuration)>();
        var rows = Kit.Column(8, Kit.Text("MCP initialization and tool listing only. No tools or AI models are called. Remote services may apply their own connection quotas. At most four checks run concurrently, ten seconds each and thirty seconds overall. Cancel stops scheduling and requests termination.", "small"));
        foreach (var id in team.Requirements.Where(requirement => requirement.Kind == RequirementKind.Skill).Select(requirement => requirement.Id).Distinct())
        {
            if (!installed.TryGetValue(id, out var skill) || skill.Manifest.Kind != SkillKind.Mcp) continue;
            var spec = core.Skills.SpecFor(skill);
            var blocked = core.Skills.SafeMode || !skill.Enabled || !attached.Contains(id) || skill.DisabledReason.Length > 0
                || skill.PermissionChoices.Values.Contains(PermissionChoice.Deny) || !Workspace.Settings.Permissions.McpTools
                || !Workspace.Settings.Permissions.RunCommands && spec is { IsRemote: false }
                || !Workspace.Settings.Permissions.Network && spec is { IsRemote: true };
            if (blocked || spec is null) { rows.Children.Add(Kit.Text(skill.Manifest.Name + ": not scheduled; review enablement, attachment, configuration and permissions.", "small")); continue; }
            reviewed.Add((skill, spec, ConnectionTester.Configuration(skill, spec)));
            rows.Children.Add(Kit.Text(skill.Manifest.Name + " · " + Redactor.Redact(spec.IsRemote ? spec.Url : spec.Command) + " · no environment values shown", "small"));
        }
        if (reviewed.Count == 0) { await Window.Dialogs.ShowAsync("No configured team connections", rows, ["Close"]); return; }
        if (await Window.Dialogs.ShowAsync("Review team connection checks", new ScrollViewer { Content = rows, MaxHeight = 440 }, ["Run reviewed checks", "Cancel"]) != 0) return;
        var requests = reviewed.Select(item => new TeamProbeRequest(item.Skill.Id, token => core.McpProbe.TestAsync(item.Spec, token, TimeSpan.FromSeconds(10)))).ToArray();
        var outcomes = await MemoryFlowWork.RunAsync(Window, "Checking team connections", async token =>
            (await new TeamProbeScheduler().RunAsync(requests, token)).ToList());
        if (outcomes is null) return;
        foreach (var outcome in outcomes.Where(outcome => outcome.Result is not null))
        {
            var item = reviewed.Single(item => item.Skill.Id == outcome.Id);
            var current = core.Skills.Installed().FirstOrDefault(skill => skill.Id == outcome.Id);
            if (current is null || ConnectionTester.Configuration(current, core.Skills.SpecFor(current)) != item.Configuration) continue;
            core.ConnectionChecks.RecordHandshake(new() { SkillId = outcome.Id, Agent = "T-Rex MCP handshake", Ok = outcome.Result!.Ok, Message = Redactor.Redact(outcome.Detail), Configuration = item.Configuration });
        }
        await Window.Dialogs.ShowAsync("Team connection results", Kit.Column(8,
            Kit.Text("Handshake results do not replace agent/tool checks, grants or task readiness.", "small"),
            Kit.Column(6, outcomes.Select(outcome => (Control?)Kit.Text(outcome.Id + ": " + outcome.State + " · " + Redactor.Redact(outcome.Detail), "small")).ToArray())), ["Done"]);
        Workspace.NotifyConnectionsChanged(); Refresh();
    }
}
