using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Agents;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The model card, the way T-Rex shows one: pressing Spino's model chip opens a small card with the model, where it runs, how fast it
/// answered in this chat, what it used (the provider's own token counts for a direct model, the agent's quota for an agent), and a
/// button to change the model.
/// </summary>
public sealed partial class SpinoPage
{
    private Flyout? _modelCard;

    private void ShowModelCard()
    {
        _modelCard = new Flyout { Content = ModelCard(), Placement = PlacementMode.BottomEdgeAlignedRight };
        _modelCard.ShowAt(_modelChip);
    }

    /// <summary>The card's lines, for tests.</summary>
    internal IReadOnlyList<string> ModelCardLines() =>
        ModelCard() is Panel panel ? panel.Children.OfType<TextBlock>().Select(text => text.Text ?? "").ToList() : [];

    private Control ModelCard()
    {
        var core = Workspace.Core;
        var brain = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
        var column = Kit.Column(6);
        column.Width = 330;
        AutomationProperties.SetName(column, "Spino model details");
        if (brain.Length == 0)
        {
            column.Children.Add(Kit.Text("No model ready for Spino yet", "body"));
            column.Children.Add(Kit.Button("Choose a model", () => { _modelCard?.Hide(); _ = ShowModelPickerAsync(); }, "primary"));
            return column;
        }
        var source = SourceOf(brain);
        var (owner, model) = SpinoBrains.Split(brain[(brain.IndexOf(':') + 1)..]);
        if (source == "opencode") model = brain;
        column.Children.Add(Kit.Text(SpinoBrains.Describe(brain), "body"));
        var route = source.StartsWith("api:", StringComparison.Ordinal) ? "Direct API · " + ProviderName(owner) + " · fastest route"
            : source.StartsWith("agent:", StringComparison.Ordinal) ? "T-Rex agent · " + AgentName(owner) + " · each request is an agent turn"
            : "OpenCode";
        column.Children.Add(Kit.Text(route, "small", "Text2Brush"));

        // Speed, from this chat's own timings.
        var timed = LoadedTimings();
        if (timed.Count > 0)
        {
            static string Seconds(double ms) => ms < 1000 ? $"{ms:0} ms" : $"{ms / 1000:0.0} s";
            var starts = timed.Where(t => t.FirstActionMs >= 0 || t.FirstWordMs >= 0)
                .Select(t => (double)(t.FirstActionMs >= 0 && (t.FirstWordMs < 0 || t.FirstActionMs < t.FirstWordMs) ? t.FirstActionMs : t.FirstWordMs)).ToList();
            column.Children.Add(Kit.Text("Speed in this chat", "caption", "Text2Brush"));
            if (starts.Count > 0) column.Children.Add(Kit.Text($"Starts in {Seconds(starts.Average())} on average (last {starts.Count})", "small"));
            var totals = timed.Where(t => t.TotalMs >= 0).Select(t => (double)t.TotalMs).ToList();
            if (totals.Count > 0) column.Children.Add(Kit.Text($"Done in {Seconds(totals.Average())} on average", "small"));
            if (starts.Count > 0 && starts.Average() > 4000 && !source.StartsWith("api:", StringComparison.Ordinal))
                column.Children.Add(Wrapped("An agent thinks before every step. For starts in a fraction of a second, choose a direct fast model (for example Groq) in Change model.", "caption"));
        }

        // Use: the provider's own counts for a direct model, the agent's quota for an agent.
        column.Children.Add(Kit.Text("Usage", "caption", "Text2Brush"));
        if (source.StartsWith("agent:", StringComparison.Ordinal))
        {
            var summary = AgentUsageSummary.Build(owner, Workspace.AccountUsage.GetValueOrDefault(owner), []);
            var lines = summary.Tooltip(AgentName(owner)).Split('\n').Skip(1).Where(line => line.Trim().Length > 0).ToList();
            if (lines.Count == 0) lines.Add("The agent hasn't reported its usage yet.");
            foreach (var line in lines) column.Children.Add(Wrapped(line, "small"));
            if (core.Registry.Get(owner) is IAccountUsageSource)
                column.Children.Add(Kit.Button("Refresh usage", () =>
                {
                    _ = Task.Run(async () =>
                    {
                        try { await Workspace.RefreshAccountUsageAsync(owner); }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException) { }
                    });
                }, "subtle", Icons.Refresh));
        }
        else if (source == "opencode")
            column.Children.Add(Wrapped("OpenCode answers through its own server and doesn't report tokens to Spino; its free models have no quota here.", "small"));
        else
        {
            var used = SpinoUsage.For(model);
            column.Children.Add(Kit.Text(used.Requests == 0 ? "No tokens counted yet (the provider reports them after each answer)."
                : $"Today: {used.RequestsToday:N0} answers · in {used.InputToday:N0} · out {used.OutputToday:N0} tokens", "small"));
            if (used.Requests > 0) column.Children.Add(Kit.Text($"In all: {used.Requests:N0} answers · in {used.Input:N0} · out {used.Output:N0} tokens", "small"));
        }
        column.Children.Add(Kit.Button("Change model", () => { _modelCard?.Hide(); _ = ShowModelPickerAsync(); }, "primary"));
        return column;
    }

    private IReadOnlyList<SpinoTimings> LoadedTimings()
    {
        try { return CurrentHistory().Load(60).Where(e => !e.FromPerson && e.Timings is not null).Select(e => e.Timings!).TakeLast(10).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private string ProviderName(string id) =>
        SpinoProviders.All(Workspace.Core.Settings.Providers).FirstOrDefault(p => p.Id == id)?.Name ?? id;

    private string AgentName(string id) => Workspace.Core.Registry.Get(id)?.Name ?? id;

    private static TextBlock Wrapped(string text, string style)
    {
        var block = Kit.Text(text, style);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
