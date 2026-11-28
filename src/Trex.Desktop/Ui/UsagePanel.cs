using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Trex.Core.Agents;

namespace Trex.Desktop.Ui;

/// <summary>
/// The one usage and quota view, the same for every provider. Quota windows are percentage bars named by their window
/// (5-hour rolling, daily, weekly, monthly, or a model). When a provider does not report quota, the panel says so plainly,
/// shows what T-Rex measured itself, and offers the one action that can fix it. Nothing is estimated.
/// </summary>
public static class UsagePanel
{
    public static Control Build(string provider, AccountUsage? usage, IReadOnlyList<(string Label, string Value)> measured, Action? refresh, bool canReport, string unavailableReason)
    {
        var panel = Kit.Column(10);
        var header = Kit.Row(8, Kit.Text("Usage and limits", "subtitle"));
        if (usage is { Reported: true } && usage.Plan.Length > 0) header.Children.Add(Kit.Badge(usage.Plan, Tone.Info));
        if (canReport && refresh is not null)
        {
            var button = Kit.Button(usage is null ? "Check usage" : "Refresh", refresh, "link", Icons.Refresh, "Asks the provider for its limits. Uses no model quota.");
            AutomationProperties.SetName(button, "Usage: " + provider);
            header.Children.Add(button);
        }
        panel.Children.Add(header);

        if (usage is { Reported: true, Windows.Count: > 0 })
        {
            foreach (var window in usage.Windows) panel.Children.Add(Bar(window));
            panel.Children.Add(Kit.Text($"Source: {usage.Source} · checked {Kit.Ago(usage.RefreshedAt)}", "caption", "Text3Brush"));
        }
        else if (usage is { TokenWindows.Count: > 0 })
        {
            panel.Children.Add(Kit.Text("This provider reports token totals, not a limit, so there is no percentage to show.", "small"));
            foreach (var window in usage.TokenWindows) panel.Children.Add(Kit.Row(8, Kit.Text(window.Label, "small"), Kit.Text(window.Tokens.ToString("N0") + " tokens", "small", "Text2Brush")));
        }
        else
        {
            var reason = usage is not null ? usage.Message : canReport ? "Quota has not been checked yet." : unavailableReason;
            var tone = Kit.Card(Kit.Column(4, Kit.Row(6, Kit.Icon(Icons.Info, 14, "Text3Brush"), Kit.Text("Limit not available", "small")), Wrapped(reason, "caption")), 10);
            panel.Children.Add(tone);
        }
        if (measured.Count > 0)
        {
            panel.Children.Add(Kit.Text("Measured by T-Rex on this computer", "small"));
            foreach (var (label, value) in measured) panel.Children.Add(Kit.Row(8, Kit.Text(label, "small", "Text2Brush"), Kit.Text(value, "small")));
        }
        return panel;
    }

    private static Control Bar(UsageWindow window)
    {
        var used = Math.Clamp(window.UsedPercent, 0, 100);
        var level = UsageWindowText.Level(used);
        var name = UsageWindowText.Describe(window.Label);
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = used, Height = 8, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (level == 2) bar.Res(ProgressBar.ForegroundProperty, "DangerBrush"); else if (level == 1) bar.Res(ProgressBar.ForegroundProperty, "WarningBrush");
        AutomationProperties.SetName(bar, $"{name}: {used:0}% used, {100 - used:0}% left");
        var reset = UsageWindowText.ResetText(window.ResetsAt, DateTimeOffset.UtcNow);
        return Kit.Column(3,
            Kit.Row(8, Kit.Text(name, "small"), Kit.Text($"{used:0}% used · {100 - used:0}% left", "small", level == 2 ? "DangerBrush" : level == 1 ? "WarningBrush" : "Text2Brush")),
            bar,
            reset.Length > 0 ? Kit.Text(reset, "caption", "Text3Brush") : null);
    }

    private static TextBlock Wrapped(string text, string style)
    {
        var block = Kit.Text(text, style, "Text2Brush");
        block.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        return block;
    }
}
