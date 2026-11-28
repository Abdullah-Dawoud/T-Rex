using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class SettingsPage
{
    private Control RecoverySection()
    {
        var reviews = new NumericUpDown { Minimum = 0, Maximum = 5, Value = Math.Clamp(S.ProgressReviewRounds, 0, 5), Width = 120, FormatString = "0" };
        reviews.ValueChanged += (_, _) => { S.ProgressReviewRounds = (int)(reviews.Value ?? 1); Save(); };
        var calls = new NumericUpDown { Minimum = 1, Maximum = 100, Value = Math.Clamp(S.MaximumAgentInvocations, 1, 100), Width = 120, FormatString = "0" };
        calls.ValueChanged += (_, _) => { S.MaximumAgentInvocations = (int)(calls.Value ?? 48); Save(); };
        var workspaceIo = new NumericUpDown { Minimum = 1, Maximum = 32768, Value = Math.Clamp(S.WorkspaceIoLimitMiB, 1, 32768),
            Width = 120, FormatString = "0" };
        Avalonia.Automation.AutomationProperties.SetName(workspaceIo, "Workspace I/O limit in MiB");
        workspaceIo.ValueChanged += (_, _) => { S.WorkspaceIoLimitMiB = (int)(workspaceIo.Value ?? 2048); Save(); };
        var limits = S.TimeLimits;
        var stall = new NumericUpDown { Minimum = 0, Maximum = 720, Value = Math.Clamp(limits.StallMinutes, 0, 720), Width = 120, FormatString = "0" };
        Avalonia.Automation.AutomationProperties.SetName(stall, "Stop a silent call after minutes");
        stall.ValueChanged += (_, _) => { limits.StallMinutes = (int)(stall.Value ?? 10); Save(); };
        var content = Kit.Column(12,
            Kit.SectionHeader("Execution & Time Limits", "Custom limits use seconds. For example, 60 is one minute and 3600 is one hour."),
            LimitRow("Planning timeout", ExecutionLimitSettings.Limit(limits.PlanningSeconds, S.MaximumPlanningMinutes, 5), value => limits.PlanningSeconds = value),
            LimitRow("Execution timeout", ExecutionLimitSettings.Limit(limits.ExecutionSeconds,
                S.MaximumExecutionMinutes != 30 ? S.MaximumExecutionMinutes : S.AgentTimeoutMinutes != 15 ? S.AgentTimeoutMinutes : 0), value => limits.ExecutionSeconds = value),
            LimitRow("Tool execution timeout", ExecutionLimitSettings.Limit(limits.ToolSeconds), value => limits.ToolSeconds = value),
            Kit.SettingRow("Workspace I/O limit", "Maximum MiB per Workspace MCP hash, copy or move. Applies to new requests.", workspaceIo),
            LimitRow("Review timeout", ExecutionLimitSettings.Limit(limits.ReviewSeconds, S.MaximumReviewMinutes, 2), value => limits.ReviewSeconds = value),
            Kit.SettingRow("Stop a silent call after (minutes)", "A call that reports nothing for this long (a hung render, a command waiting for input) is stopped and resumed from the saved files. 0 turns this off.", stall),
            Kit.SettingRow("Inactivity monitoring", "Report a quiet provider while leaving the request running.", Toggle(limits.MonitorInactivity, value => { limits.MonitorInactivity = value; Save(); })),
            Kit.SettingRow("Automatic recovery", "Retry eligible provider failures and use explicitly approved recovery grants.", Toggle(limits.AutomaticRecovery, value => { limits.AutomaticRecovery = value; Save(); })),
            Kit.SectionHeader("Agent recovery", "Preserve checkpoints and continue within your approved destinations and permissions."),
            Kit.SettingRow("Progress review rounds", "Maximum follow-up reviews after planning. Required sensitive-work checks still run.", reviews),
            Kit.SettingRow("Agent calls per request", "Counts dispatches, including retries. Native agents can make multiple provider calls within one dispatch.", calls),
            Kit.SettingRow("When an agent becomes unavailable", "Ask is the default. Stay selected never reassigns. Automatic recovery needs an exact grant below.",
                Kit.Combo([(RecoveryMode.AskBeforeSwitching, "Ask before switching"), (RecoveryMode.Preapproved, "Use preapproved compatible agents"),
                    (RecoveryMode.StaySelected, "Stay with selected agent")], S.Recovery.Mode, value => { S.Recovery.Mode = value; Save(); })),
            Kit.Text("Interrupted writes stop for source and side-effect inspection. A timeout is not proof of a crash. Missing usage is never quota exhaustion.", "small"),
            Kit.Text("Grants authorize one additional read-only invocation per request. They do not waive project, tool or privacy permissions. No monetary cap is claimed for providers without enforceable billing controls.", "small"));
        foreach (var member in Workspace.Core.BuildMembers(Workspace.Project))
        {
            var destination = RecoveryDestination.ForMember(member);
            var project = Workspace.Project?.Path ?? "";
            var granted = S.Recovery.Grants.Any(grant => grant.Destination == destination && grant.Project == project);
            var control = Kit.Button(granted ? "Remove grant" : "Review grant", async () =>
            {
                if (granted) { S.Recovery.Grants.RemoveAll(grant => grant.Destination == destination && grant.Project == project); Save(); ShowSection("recovery"); return; }
                var unpriced = new CheckBox { Content = "Allow one additional invocation with unreported price", IsChecked = false };
                var body = Kit.Column(10, Kit.Text(member.Name + " / " + (member.Model ?? "Auto"), "body"),
                    Kit.Text("Destination: " + destination.Endpoint + " · " + member.Privacy, "small"),
                    Kit.Text("Scope: read-only, one extra agent invocation per request, current project and configured account/model only. Native agents may make multiple model calls internally. Existing privacy and tool permissions still apply. No billing cap is claimed.", "small"));
                if (member.Privacy != PrivacyKind.Local) body.Children.Add(unpriced);
                var accepted = await Window.Dialogs.ShowAsync("Preapprove agent continuation?", body, ["Preapprove", "Cancel"]);
                if (accepted != 0 || member.Privacy != PrivacyKind.Local && unpriced.IsChecked != true) return;
                S.Recovery.Grants.Add(new() { Destination = destination, Project = project, Operations = [RecoveryOperation.ReadOnly], MaximumAdditionalRuns = 1,
                    AllowUnpricedUsage = member.Privacy != PrivacyKind.Local });
                Save(); ShowSection("recovery");
            }, "subtle");
            control.IsEnabled = destination.Account.Length > 0 && (member.Privacy == PrivacyKind.Local || member.Model is { Length: > 0 } and not "Auto");
            content.Children.Add(Kit.SettingRow(member.Name + " · " + Workspace.Core.Registry.Availability(member.Id).State,
                !control.IsEnabled ? "An exact account and model are not exposed on this path; changing destination always asks."
                    : granted ? "Exact destination grant saved; only applies in preapproved mode." : "No automatic continuation grant.", control));
        }
        if (S.Recovery.Grants.Count > 0) content.Children.Add(Kit.Button("Remove all recovery grants", () => { S.Recovery.Grants.Clear(); Save(); ShowSection("recovery"); }, "subtle"));
        return content;
    }

    private Control LimitRow(string name, TimeSpan current, Action<int> accept)
    {
        var custom = current != Timeout.InfiniteTimeSpan;
        var input = new NumericUpDown { Minimum = 1, Maximum = 86400, Value = custom ? (decimal)current.TotalSeconds : 300,
            IsEnabled = custom, Width = 120, FormatString = "0" };
        Avalonia.Automation.AutomationProperties.SetName(input, name + " in seconds");
        input.ValueChanged += (_, _) => { if (input.IsEnabled) Store(); };
        var mode = Kit.Combo([("unlimited", "Unlimited"), ("custom", "Custom")], custom ? "custom" : "unlimited", value =>
        {
            input.IsEnabled = value == "custom";
            Store();
        });
        return Kit.SettingRow(name, null, Kit.Wrap(mode, input));

        void Store() { accept(input.IsEnabled ? (int)(input.Value ?? 300) : 0); Save(); }
    }
}
