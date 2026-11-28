using Trex.Core.Sessions;
using Trex.Core.Orchestration;
using Trex.Core.Agents;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    private static readonly TimeSpan UsageMaxAge = TimeSpan.FromMinutes(5);
    private readonly HashSet<string> _usageRefreshing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Usage lives on each agent card. The roster signature includes usage, so only real changes redraw cards.</summary>
    private void RefreshUsageStrip() => RefreshAgentRosterSoon();

    private AgentUsageSummary SummaryFor(string id) =>
        AgentUsageSummary.Build(id, Workspace.AccountUsage.GetValueOrDefault(id), Workspace.Session?.Runs ?? []);

    private void MaybeRefreshUsage(string id, bool force = false)
    {
        var current = Workspace.AccountUsage.GetValueOrDefault(id);
        if (!force && current is not null && DateTimeOffset.UtcNow - current.RefreshedAt < UsageMaxAge) return;
        if (!_usageRefreshing.Add(id)) return;
        _ = Task.Run(async () =>
        {
            try { await Workspace.RefreshAccountUsageAsync(id); }
            finally { Avalonia.Threading.Dispatcher.UIThread.Post(() => { _usageRefreshing.Remove(id); RefreshAgentRosterSoon(); }); }
        });
    }

    /// <summary>
    /// Text in the middle of the ring: percent used when a limit is known, a token count when only tokens are
    /// reported, "L" for local models, and "–" when nothing is reported.
    /// </summary>
    internal static string RingText(AgentUsageSummary summary) => summary switch
    {
        { UsedFraction: { } used } => Math.Round(used * 100).ToString("0"),
        { WeeklyTokens: { } tokens } => LocalUsageReaders.Compact(tokens),
        { Evidence: UsageEvidence.LocalRuntime } => "L",
        _ => "–",
    };

    internal Control UsageRing(TeamMember member, AgentUsageSummary summary, double size = 24)
    {
        var brush = summary.UsedFraction switch { null => "Text3Brush", >= .9 => "DangerBrush", >= .7 => "WarningBrush", _ => "AccentBrush" };
        var track = new Ellipse { Width = size, Height = size, StrokeThickness = 2.5, Opacity = .45 };
        track.Res(Shape.StrokeProperty, "BorderBrush");
        if (summary.Evidence is UsageEvidence.ProviderTokens or UsageEvidence.LocalTokens && summary.UsedFraction is null)
            track.StrokeDashArray = [2, 2]; // tokens without a limit: dashed, never a fake percentage
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(track);
        if (summary.UsedFraction is { } used && used > 0)
        {
            var arc = new Arc { Width = size, Height = size, StrokeThickness = 2.5, StartAngle = -90, SweepAngle = Math.Min(359.9, used * 360), StrokeLineCap = PenLineCap.Round };
            arc.Res(Shape.StrokeProperty, brush);
            grid.Children.Add(arc);
        }
        var label = Kit.Text(RingText(summary), "caption");
        label.FontSize = size <= 24 ? 8 : 10;
        label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        var button = new Button { Content = grid, Name = "UsageRing" };
        button.Classes.Add("inline");
        ToolTip.SetTip(button, summary.Tooltip(member.Adapter.Name));
        Avalonia.Automation.AutomationProperties.SetName(button, "Usage for " + member.Adapter.Name);
        Avalonia.Automation.AutomationProperties.SetHelpText(button, summary.Tooltip(member.Adapter.Name));
        button.Flyout = new Flyout { Content = UsageDetails(member, summary), Placement = PlacementMode.BottomEdgeAlignedRight };
        return button;
    }

    private Control UsageDetails(TeamMember member, AgentUsageSummary summary)
    {
        var column = Kit.Column(6, Kit.Text(member.Adapter.Name + " usage", "body"));
        column.Children.Add(Kit.Text($"{member.Provider?.Name ?? member.Adapter.Provider} · {CardModelLabel(member)}", "small", "Text2Brush"));
        column.Children.Add(Kit.Badge(summary.Evidence switch
        {
            UsageEvidence.Reported => summary.RefreshedAt is { } seen && DateTimeOffset.UtcNow - seen > UsageMaxAge * 2
                ? "Last known quota, may be out of date" : "Live quota reported by provider",
            UsageEvidence.ProviderTokens => "Tokens reported by the agent",
            UsageEvidence.LocalTokens => "Counted locally from transcripts",
            UsageEvidence.LocalRuntime => "Local model, no quota",
            UsageEvidence.SessionReported => "Per-run tokens only",
            _ => "Usage not reported",
        }, summary.Evidence is UsageEvidence.Reported or UsageEvidence.ProviderTokens or UsageEvidence.LocalRuntime ? Tone.Success
            : summary.Evidence == UsageEvidence.LocalTokens ? Tone.Info : Tone.Warning));
        foreach (var line in summary.Tooltip(member.Adapter.Name).Split('\n').Skip(1))
            column.Children.Add(Wrapped(line, "small"));
        if (summary.CostUsd is { } cost) column.Children.Add(Kit.Text($"Cost reported for 7 days: ${cost:0.####}", "small"));
        if (summary.Models.Count > 0)
        {
            column.Children.Add(Kit.Text("This conversation", "caption", "Text2Brush"));
            foreach (var row in summary.Models)
            {
                static string Tokens(long? value) => value?.ToString("N0") ?? "not reported";
                var line = $"{row.Model}: {row.Runs} run{(row.Runs == 1 ? "" : "s")} · in {Tokens(row.InputTokens)} · out {Tokens(row.OutputTokens)}"
                    + (row.CostUsd is { } runCost ? $" · ${runCost:0.####} reported" : "") + (row.Complete ? "" : " (partial)");
                column.Children.Add(Wrapped(line, "small"));
            }
        }
        if (summary.Evidence is not UsageEvidence.Reported && summary.Note.Length > 0) column.Children.Add(Wrapped(summary.Note, "caption"));
        if (summary.Source.Length > 0) column.Children.Add(Wrapped("Source: " + summary.Source, "caption"));
        if (summary.RefreshedAt is { } at) column.Children.Add(Kit.Text("Updated " + Kit.Ago(at), "caption", "Text3Brush"));
        if (Workspace.Core.Registry.Get(member.Id) is IAccountUsageSource)
            column.Children.Add(Kit.Button("Refresh usage", () => MaybeRefreshUsage(member.Id, force: true), "subtle", Icons.Refresh));
        column.Width = 320;
        return column;
    }
}
