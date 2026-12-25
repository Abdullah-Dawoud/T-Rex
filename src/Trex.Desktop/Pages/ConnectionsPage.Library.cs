using Avalonia.Automation;
using Avalonia.Controls;
using Trex.Core.Integrations;
using Trex.Core.Teams;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The GitHub library inside Tools: 15 upstream projects, each shown for what it really is, with a verified source,
/// license, requirements and concerns. The user installs only what they choose. Recommendations come from the active
/// team, explain why, and can be declined for good. Nothing installs by itself.
/// </summary>
public sealed partial class ConnectionsPage
{
    private Control LibraryDetails(IntegrationView view, string? teamId, Action rebuild)
    {
        var entry = view.Entry;
        var state = Workspace.Settings.Integrations.GetValueOrDefault(entry.Id);
        var isRecommended = view.RecommendedReason is not null && state?.Declined != true && view.Status != IntegrationStatus.Installed;
        var details = Kit.Column(6);
        if (view.RecommendedReason is { } reason && teamId is not null)
            details.Children.Add(Kit.Text("Why it is suggested for this team: " + reason, "small", "AccentBrush"));
        details.Children.Add(Kit.Text($"Type: {KindText(entry.Kind)} · Interfaces: {entry.Interfaces}", "caption", "Text2Brush"));
        details.Children.Add(Kit.Text($"License: {entry.License} · {entry.Stars} stars · last push {entry.LastPush} · checked {entry.CheckedOn}", "caption", "Text2Brush"));
        details.Children.Add(Kit.Text("Needs: " + string.Join(", ", entry.Dependencies)
            + (entry.NeedsDocker ? " · Docker" : "") + (entry.NeedsApiKey ? " · an API key or account" : ""), "caption", "Text2Brush"));
        details.Children.Add(Kit.Text(entry.Requirements, "small"));
        if (view.Status != IntegrationStatus.Installed && ToolFits.For(entry, Computer) is var fit)
        {
            details.Children.Add(Kit.Text("Size: " + fit.Line, "small", FitBrush(fit)));
            details.Children.Add(Kit.Text("This computer: " + Computer.Describe(), "caption", "Text2Brush"));
        }
        if (entry.IdentityNote.Length > 0) details.Children.Add(Kit.Text("Identity: " + entry.IdentityNote, "caption", "Text2Brush"));
        details.Children.Add(Kit.Text("Before installing: " + entry.Concerns, "small", "WarningBrush"));
        if (entry.Install == IntegrationInstall.Command)
            details.Children.Add(Kit.Text("Install step: " + entry.InstallCommandText + " (installs for your user account only; no administrator rights)", "caption", "Text2Brush"));
        details.Children.Add(Kit.Text(view.Detail, "caption", "Text3Brush"));

        var status = Kit.Text("", "small");
        var actions = Kit.Wrap();
        void Add(Button button) { button.Margin = new Avalonia.Thickness(0, 0, 8, 6); actions.Children.Add(button); }
        void Open(string url) => Workspace.Core.Platform.OpenUrl(new Uri(url));
        if (view.Status == IntegrationStatus.Installed)
        {
            if (entry.IsMcpServer)
                Add(Kit.Button("Link in T-Rex", () =>
                {
                    status.Text = Workspace.Core.Integrations.LinkMcp(entry) ? entry.Name + " is in T-Rex's connected tools." : "T-Rex has no command to start " + entry.Name + " yet. Install it first.";
                    Workspace.NotifyConnectionsChanged(); rebuild();
                }, "subtle", null, "Adds the tool to T-Rex's own connected tools. T-Rex asks before each use."));
            Add(Kit.Button(entry.CanUninstall ? "Uninstall" : "Stop tracking", () => _ = UninstallAsync(entry, status, rebuild), "subtle"));
            Add(Kit.Button("Open repository", () => Open(entry.RepositoryUrl), "link", Icons.External));
        }
        else if (view.Status != IntegrationStatus.Installing)
        {
            if (entry.Install == IntegrationInstall.Command)
                Add(Kit.Button(view.Status == IntegrationStatus.Failed ? "Retry install" : "Install", () => StartInstall(entry), "primary", null, null));
            else
            {
                Add(Kit.Button(entry.Kind == IntegrationKind.DesktopApp ? "Open download page" : "Open official install steps", () => Open(entry.InstallUrl), "primary", Icons.External));
                Add(Kit.Button("I installed it", () => { Workspace.Core.Integrations.MarkInstalled(entry.Id); rebuild(); }, "subtle"));
            }
            Add(Kit.Button("View source", () => Open(entry.RepositoryUrl), "link", Icons.External));
            if (isRecommended) Add(Kit.Button("Not for me", () => { Workspace.Core.Integrations.Decline(entry.Id); rebuild(); }, "subtle"));
        }
        else Add(Kit.Button("Cancel installation", () => CancelInstall(entry), "subtle", Icons.Stop));
        details.Children.Add(actions);
        details.Children.Add(status);
        if (Workspace.Core.Integrations.Jobs.Get(entry.Id) is { } job && (job.Active || job.State != InstallJobState.Succeeded))
        {
            status.Text = job.Message;
            if (job.Active) _jobLines[entry.Id + ":details"] = status;
            var tail = job.Lines().TakeLast(12).ToArray();
            if (tail.Length > 0)
            {
                var log = Kit.Selectable(string.Join("\n", tail), "caption");
                log.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                details.Children.Add(new Expander { Header = job.Active ? "Live output" : "Output of the last attempt", Content = log, IsExpanded = job.Active || job.State == InstallJobState.Failed });
            }
        }

        return details;
    }

    private static string KindText(IntegrationKind kind) => kind switch
    {
        IntegrationKind.AgentPlugin => "Agent plugin or skills",
        IntegrationKind.CliTool => "Command-line tool for agents",
        IntegrationKind.ModelGateway => "Local model gateway (OpenAI-compatible endpoint)",
        IntegrationKind.DesktopApp => "Desktop application",
        _ => "Self-hosted web service",
    };

    private async Task UninstallAsync(IntegrationEntry entry, TextBlock status, Action rebuild)
    {
        // Uninstalling deletes skills, their folders and the keys saved for them, so it is confirmed first, naming what is lost.
        if (entry.CanUninstall)
        {
            var plan = Workspace.Core.Integrations.RemovalPlan(entry);
            if (!await Window.ConfirmAsync("Uninstall " + entry.Name + "?", plan.Describe(), "Uninstall", "Cancel")) return;
        }
        var result = await Workspace.Core.Integrations.UninstallAsync(entry, CancellationToken.None);
        status.Text = result.Message;
        if (result.Succeeded) rebuild();
    }
}
