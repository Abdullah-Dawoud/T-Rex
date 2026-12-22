using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Spino's model picker, the way T-Rex picks: a chip at the top of Spino's page with the model's name; pressing it opens a window
/// with the agent the model comes from (every agent ready in T-Rex, or a provider with a key), a provider filter, a search box and the
/// list. Spino sends the chosen model only its own short prompt: never T-Rex's prompts, tools, or plan and build modes.
/// </summary>
public sealed partial class SpinoPage
{
    private readonly Button _modelChip = new();

    private Button BuildModelChip()
    {
        _modelChip.Classes.Add("chip");
        _modelChip.VerticalAlignment = VerticalAlignment.Center;
        _modelChip.Click += (_, _) => ShowModelCard();
        AutomationProperties.SetName(_modelChip, "Spino model");
        ToolTip.SetTip(_modelChip, "The model Spino answers with. Click to change it.");
        RefreshModelChip();
        return _modelChip;
    }

    private readonly StackPanel _agentCircles = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _refreshAgents = new();

    /// <summary>The same row T-Rex shows over its composer: "Agents", a refresh button, and a circle for each agent.</summary>
    private Control BuildAgentsRow()
    {
        _refreshAgents.Classes.Add("inline");
        _refreshAgents.Content = Kit.Icon(Icons.Refresh, 14);
        ToolTip.SetTip(_refreshAgents, "Refresh models");
        AutomationProperties.SetName(_refreshAgents, "Refresh models");
        _refreshAgents.Click += async (_, _) =>
        {
            _refreshAgents.IsEnabled = false;
            try
            {
                var ids = ModelSources().Select(s => s.Id == "opencode" ? "opencode" : s.Id.StartsWith("agent:", StringComparison.Ordinal) ? s.Id[6..] : "")
                    .Where(id => id.Length > 0).ToList();
                await Task.WhenAll(ids.Select(id => Workspace.Core.Models.RefreshAsync(id, true, CancellationToken.None)));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
            { Workspace.Core.Log.Error("spino_models_refresh_failed", ex); }
            finally { _refreshAgents.IsEnabled = true; RefreshAgentCircles(); }
        };
        _refreshAgents.VerticalAlignment = VerticalAlignment.Center;
        var row = Kit.Row(4, _agentCircles, _refreshAgents);
        RefreshAgentCircles();
        return row;
    }

    /// <summary>Draws one circle per source, exactly like T-Rex's agent circles. Clicking one opens its models.</summary>
    internal void RefreshAgentCircles()
    {
        _agentCircles.Children.Clear();
        var core = Workspace.Core;
        var inUse = SourceOf(SpinoBrains.Resolve(core, core.Settings.SpinoBrain));
        // The agents turned on in T-Rex, like T-Rex's own row; a direct provider shows only while Spino is using it.
        foreach (var (id, name) in ModelSources().Where(source => !source.Id.StartsWith("api:", StringComparison.Ordinal) || source.Id == inUse))
        {
            const double size = 34;
            var used = id == inUse;
            var face = new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(2),
                Child = new TextBlock
                {
                    Text = HomePage.Initials(name.Split(" (")[0]), FontSize = 12, FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            face.Res(Border.BackgroundProperty, "SurfaceBrush");
            face.Res(Border.BorderBrushProperty, used ? "AccentBrush" : "SuccessBrush");
            ((TextBlock)face.Child).Res(TextBlock.ForegroundProperty, "TextBrush");
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 9, Height = 9, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
            dot.Res(Avalonia.Controls.Shapes.Shape.FillProperty, "SuccessBrush");
            dot.Res(Avalonia.Controls.Shapes.Shape.StrokeProperty, "AppBgBrush");
            var stack = new Grid { Width = size, Height = size };
            stack.Children.Add(face);
            stack.Children.Add(dot);
            if (used)
            {
                var star = Icons.Icon(Icons.Star, 12, HomePage.LeaderGold, 2.2);
                star.HorizontalAlignment = HorizontalAlignment.Right; star.VerticalAlignment = VerticalAlignment.Top;
                star.Margin = new Thickness(0, -4, -4, 0);
                stack.Children.Add(star);
            }
            var orb = new Button { Content = stack, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(size / 2), Tag = id };
            orb.Classes.Add("agent-orb");
            var model = used ? SpinoBrains.Describe(SpinoBrains.Resolve(core, core.Settings.SpinoBrain)) : "";
            ToolTip.SetTip(orb, name + (used ? " · " + model + "\nSpino answers with this one." : "\nClick to pick one of its models for Spino."));
            AutomationProperties.SetName(orb, name + " agent");
            var source = id;
            orb.Click += (_, _) => _ = ShowModelPickerAsync(source);
            _agentCircles.Children.Add(orb);
        }
    }

    /// <summary>The circles' names, for tests.</summary>
    internal IReadOnlyList<string> AgentCircleNames => _agentCircles.Children.OfType<Button>().Select(b => AutomationProperties.GetName(b) ?? "").ToList();

    private void RefreshModelChip()
    {
        var core = Workspace.Core;
        var brain = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
        var name = brain.Length == 0 ? "Choose a model" : SpinoBrains.Describe(brain);
        if (name.Length > 30) name = name[..30] + "…";
        _modelChip.Content = Kit.Row(6, Kit.Text(name, "small"), Kit.Icon(Icons.ChevronDown, 12));
        ToolTip.SetTip(_modelChip, brain.Length == 0 ? "No model ready. Click to choose one." : "Spino answers with " + name + ". Click to change it.");
    }

    /// <summary>The model chip's text, for tests.</summary>
    internal string ModelChipText => _modelChip.Content is Panel panel ? panel.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "" : "";

    /// <summary>
    /// Where a model can come from, like T-Rex's agent list: OpenCode (Spino's own fast route), every other T-Rex agent that is ready on
    /// this computer (Claude Code, Codex, Gemini…), and each provider Spino can call directly.
    /// </summary>
    internal IReadOnlyList<(string Id, string Name)> ModelSources()
    {
        var core = Workspace.Core;
        var sources = new List<(string, string)>();
        if (SpinoBrains.OpenCodePath(core) is not null && SpinoBrains.Enabled(core, "opencode")) sources.Add(("opencode", "OpenCode"));
        foreach (var (id, name) in SpinoBrains.ReadyAgents(core)) sources.Add(("agent:" + id, name));
        // Direct providers with a key saved. Ollama and LM Studio show as agents above when T-Rex finds them, so they aren't listed twice.
        foreach (var provider in SpinoBrains.DirectProviders(core).Where(provider => provider.NeedsKey)) sources.Add(("api:" + provider.Id, provider.Name));
        return sources;
    }

    /// <summary>The source a setting belongs to ("opencode", "agent:codex", "api:groq").</summary>
    internal static string SourceOf(string setting) =>
        setting.StartsWith(SpinoBrains.Api, StringComparison.Ordinal) ? "api:" + SpinoBrains.Split(setting[SpinoBrains.Api.Length..]).Item1
        : setting.StartsWith(SpinoBrains.Agent, StringComparison.Ordinal) ? "agent:" + SpinoBrains.Split(setting[SpinoBrains.Agent.Length..]).Item1
        : "opencode";

    /// <summary>Test seam: the list the picker shows for a source, and how to choose one (so tests don't need the dialog).</summary>
    internal IReadOnlyList<SpinoBrains.Choice> ModelsFor(string source)
    {
        var core = Workspace.Core;
        if (source == "opencode") return SpinoBrains.OpenCodeModels(core);
        if (source.StartsWith("agent:", StringComparison.Ordinal)) return SpinoBrains.AgentModels(core, source[6..]);
        if (!source.StartsWith("api:", StringComparison.Ordinal)) return [];
        var id = source[4..];
        if (SpinoProviders.Find(id, core.Settings.Providers) is not { } provider) return [];
        var names = new List<string>();
        if (provider.ChatModel.Length > 0) names.Add(provider.ChatModel);
        if (_listed.TryGetValue(id, out var listed)) names.AddRange(listed.Where(model => !names.Contains(model)));
        return names.Select(model => new SpinoBrains.Choice(SpinoBrains.Api + id + "|" + model, provider.Name, model)).ToList();
    }

    /// <summary>The provider part of an OpenCode model ("opencode", "anthropic"…), for the provider filter.</summary>
    private static string ProviderOf(SpinoBrains.Choice choice)
    {
        var value = choice.Value.StartsWith(SpinoBrains.OpenCode, StringComparison.Ordinal) ? choice.Value[SpinoBrains.OpenCode.Length..] : "";
        var slash = value.IndexOf('/');
        return slash > 0 ? value[..slash] : "";
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _listed = new(StringComparer.OrdinalIgnoreCase);

    internal void ChooseModel(string value)
    {
        var core = Workspace.Core;
        core.Settings.SpinoBrain = value;
        core.SaveSettings(core.Settings);
        SpinoHost.ApplySettings();
        RefreshModelChip();
        RefreshAgentCircles();
        if (_section == "Settings") RefreshSettings();
    }

    internal async Task ShowModelPickerAsync(string? startSource = null)
    {
        var core = Workspace.Core;
        var sources = ModelSources();
        if (sources.Count == 0)
        {
            await Window.Dialogs.ShowAsync("Spino model", Kit.Column(10,
                Kit.Text("No model is ready for Spino yet.", "body"),
                Kit.Text("Set up an agent in T-Rex (OpenCode has free models that need no key), or add a provider key in Spino's settings.", "small")), ["OK"], maxWidth: 560);
            ShowSection("Settings");
            return;
        }
        var current = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
        var chosen = current;
        var source = startSource ?? SourceOf(current);
        if (sources.All(s => s.Id != source)) source = sources[0].Id;
        var provider = "";

        var search = new TextBox { PlaceholderText = "Search models" };
        AutomationProperties.SetName(search, "Search models");
        var list = new ListBox { MaxHeight = 300, MinHeight = 120, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(list, "Models");
        list.Classes.Add("model-options");
        list.ItemTemplate = new FuncDataTemplate<SpinoBrains.Choice>((choice, _) => choice is null ? null
            : Kit.Column(2, Kit.Text(choice.Label, "body"), ProviderOf(choice) is { Length: > 0 } from ? Kit.Text(from, "caption") : null));
        var status = Kit.Text("", "small");
        status.TextWrapping = TextWrapping.Wrap;
        var picked = Kit.Text("", "body");
        var providerRow = Kit.Column(4);
        var filling = false;

        void ShowPicked() => picked.Text = chosen.Length == 0 ? "No model chosen" : "Chosen: " + SpinoBrains.Describe(chosen)
            + " (" + (sources.FirstOrDefault(s => s.Id == SourceOf(chosen)).Name ?? SourceOf(chosen)) + ")";

        void Fill()
        {
            filling = true;
            var query = (search.Text ?? "").Trim();
            var all = ModelsFor(source);
            // OpenCode serves models from many providers: a provider filter like T-Rex's.
            providerRow.Children.Clear();
            var providers = all.Select(ProviderOf).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p).ToList();
            if (provider.Length > 0 && !providers.Contains(provider)) provider = "";
            if (providers.Count > 1)
            {
                var box = Kit.Combo(new[] { ("", "All providers") }.Concat(providers.Select(p => (p, p + " (" + all.Count(c => ProviderOf(c) == p) + ")"))),
                    provider, value => { provider = value; Dispatcher.UIThread.Post(Fill); }, 260);
                AutomationProperties.SetName(box, "Provider");
                providerRow.Children.Add(Kit.SettingRow("Provider", null, box));
            }
            var shown = all.Where(choice => (provider.Length == 0 || ProviderOf(choice) == provider)
                && (query.Length == 0 || choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || choice.Value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
            list.ItemsSource = shown;
            list.SelectedItem = shown.FirstOrDefault(choice => choice.Value == chosen);
            ShowPicked();
            if (shown.Count == 0 && query.Length == 0)
                status.Text = source == "opencode" ? "Loading OpenCode's models…" : source.StartsWith("agent:", StringComparison.Ordinal) ? "Loading this agent's models…" : "Loading the provider's models…";
            else if (shown.Count == 0) status.Text = "No model matches your search.";
            else status.Text = "";
            filling = false;
        }

        async Task LoadAsync(bool force = false)
        {
            try
            {
                if (source == "opencode")
                {
                    if (force || SpinoBrains.OpenCodeModels(core).Count == 0) await core.Models.RefreshAsync("opencode", force, CancellationToken.None);
                }
                else if (source.StartsWith("agent:", StringComparison.Ordinal))
                {
                    if (force || core.Models.Cached(source[6..]) is null) await core.Models.RefreshAsync(source[6..], force, CancellationToken.None);
                }
                else if ((force || !_listed.ContainsKey(source[4..])) && SpinoProviders.Find(source[4..], core.Settings.Providers) is { } direct)
                    _listed[direct.Id] = await SpinoProviders.ModelsAsync(core.Platform, direct, CancellationToken.None);
                Dispatcher.UIThread.Post(Fill);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException or System.Text.Json.JsonException or ArgumentException)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Fill();
                    status.Text = "Couldn't load every model right now; you can pick from the ones shown.";
                });
            }
        }

        var sourceBox = Kit.Combo(sources.Select(s => (s.Id, s.Name)), source, id =>
        {
            source = id;
            provider = "";
            search.Text = "";
            Dispatcher.UIThread.Post(Fill);
            _ = LoadAsync();
        }, 250);
        AutomationProperties.SetName(sourceBox, "Agent");
        // Picking a model only marks it: the list stays as it is, so the next click works at once.
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedItem is not SpinoBrains.Choice choice) return;
            chosen = choice.Value;
            ShowPicked();
        };
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is SpinoBrains.Choice) Window.Dialogs.Close(0); };
        search.TextChanged += (_, _) => Fill();
        Fill();
        _ = LoadAsync();

        var note = Kit.Text("Spino sends the model only its own short instructions: no plan mode and no T-Rex prompts or tools. OpenCode and direct providers are the fastest; other agents start their own program for each request. If the model can't answer, Spino tells you why and never switches to another one.", "caption");
        note.TextWrapping = TextWrapping.Wrap;
        var refresh = Kit.Button("Refresh models", () => _ = LoadAsync(force: true), "subtle", Icons.Refresh);
        var addKey = Kit.Button("Add a provider key", () => { Window.Dialogs.Close(1); ShowSection("Settings"); }, "subtle", Icons.Plus);
        var body = Kit.Column(10, Kit.SettingRow("Agent", null, sourceBox), providerRow, search, list, status, picked, note, Kit.Row(8, refresh, addKey));
        body.FlowDirection = FlowDirection.LeftToRight;
        var answer = await Window.Dialogs.ShowAsync("Spino model", body, ["Choose", "Cancel"], maxWidth: 680);
        if (answer == 0 && chosen.Length > 0 && chosen != core.Settings.SpinoBrain) ChooseModel(chosen);
    }
}
