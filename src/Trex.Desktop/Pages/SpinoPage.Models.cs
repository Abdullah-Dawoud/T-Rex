using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Agents;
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

    private void RefreshModelChip()
    {
        var core = Workspace.Core;
        var brain = SpinoBrains.Resolve(core, core.Settings.SpinoBrain);
        var name = brain.Length == 0 ? "Choose a model" : SpinoBrains.Describe(brain);
        if (core.Registry.Get(name) is { } agent) name = agent.Name;   // an agent with its own default model
        if (name.Length > 30) name = name[..30] + "…";
        _modelChip.Content = Kit.Row(6, Kit.Text(name, "small"), Kit.Icon(Icons.ChevronDown, 12));
        ToolTip.SetTip(_modelChip, brain.Length == 0 ? "No model ready. Click to choose one."
            : SpinoBrains.Withdrawn(core, brain) ? name + " is no longer offered. Click to choose another model." : "Spino answers with " + name + ". Click to change it.");
        if (brain.Length > 0 && SpinoBrains.Withdrawn(core, brain) && _toldWithdrawn != brain)
        {
            _toldWithdrawn = brain;
            Window.Toast("Spino's model is no longer offered", name + " was removed by its provider. Choose another model for Spino.", ToastKind.Info);
        }
    }

    private string _toldWithdrawn = "";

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
        if (core.Settings.SpinoBackupBrain == value) core.Settings.SpinoBackupBrain = "";   // the model in use can't be its own backup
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
        var status = Kit.Text("", "small");
        status.TextWrapping = TextWrapping.Wrap;
        var picked = Kit.Text("", "body");
        var providerRow = Kit.Column(4);
        var filling = false;
        var backup = core.Settings.SpinoBackupBrain;

        // One model: its name, then the shield that makes it the backup, as in T-Rex's picker.
        Control Row(SpinoBrains.Choice choice)
        {
            var on = choice.Value == backup;
            var name = on ? "Backup model (answers when the chosen one can't)" : "Use as the backup model";
            var shield = new Button { Content = Icons.Icon(Icons.Shield, 16, on ? HomePage.BackupAmber : null, on ? 2.2 : 1.5), Padding = new Thickness(5), MinWidth = 30, MinHeight = 30, VerticalAlignment = VerticalAlignment.Center };
            shield.Classes.Add("subtle");
            ToolTip.SetTip(shield, name);
            AutomationProperties.SetName(shield, name + ": " + choice.Label);
            shield.Click += (_, e) =>
            {
                e.Handled = true;
                if (choice.Value == chosen) { Window.Toast("Choose a different model", "The model Spino answers with cannot also be its own backup.", ToastKind.Info); return; }
                backup = on ? "" : choice.Value;
                Fill();
            };
            Grid.SetColumn(shield, 1);
            return new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 2,
                Children = { Kit.Column(2, Kit.Text(choice.Label, "body"), ProviderOf(choice) is { Length: > 0 } from ? Kit.Text(from, "caption") : null), shield },
            };
        }

        list.ItemTemplate = new FuncDataTemplate<SpinoBrains.Choice>((choice, _) => choice is null ? null : Row(choice));

        void ShowPicked() => picked.Text = chosen.Length == 0 ? "No model chosen" : "Chosen: " + SpinoBrains.Describe(chosen)
            + " (" + (sources.FirstOrDefault(s => s.Id == SourceOf(chosen)).Name ?? SourceOf(chosen)) + ")"
            + (backup.Length > 0 && backup != chosen ? " · Backup: " + SpinoBrains.Describe(backup) : "");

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
                if (!source.StartsWith("api:", StringComparison.Ordinal))
                {
                    // The same refresh as T-Rex's own picker, so both sides always read one list and say the same when it could not be read.
                    var agent = AgentOf(source);
                    if (force) Dispatcher.UIThread.Post(() => status.Text = "Asking " + (core.Registry.Get(agent)?.Name ?? agent) + " for its current models…");
                    var provider = Workspace.ModelProviderId(agent, core.Settings.AgentOptions.GetValueOrDefault(agent) ?? new());
                    var answer = await Workspace.RefreshModelsAsync(agent, provider, force, null, ModelCatalog.OpenAge);
                    var said = answer is { Status: not (ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty) } ? answer.Message
                        : core.Registry.Get(agent) is { } adapter && core.Registry.LastDetection(agent) is { } detected ? core.AgentUpdates.Notice(adapter, detected) : "";
                    Dispatcher.UIThread.Post(() => { Fill(); if (said.Length > 0) status.Text = said; else if (force) status.Text = "The list is current."; });
                    return;
                }
                if ((force || !_listed.ContainsKey(source[4..])) && SpinoProviders.Find(source[4..], core.Settings.Providers) is { } direct)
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

        var note = Kit.Text("Spino sends the model only its own short instructions: no plan mode and no T-Rex prompts or tools. Claude Code, Codex, OpenCode and direct providers stay ready between requests and are the fastest. If the model can't answer, Spino tells you why; only the backup you mark with the shield can answer in its place.", "caption");
        note.TextWrapping = TextWrapping.Wrap;
        var refresh = Kit.Button("Refresh models", () => _ = LoadAsync(force: true), "subtle", Icons.Refresh);
        var addKey = Kit.Button("Add a provider key", () => { Window.Dialogs.Close(1); ShowSection("Settings"); }, "subtle", Icons.Plus);
        var body = Kit.Column(10, Kit.SettingRow("Agent", null, sourceBox), providerRow, search, list, status, picked, note, Kit.Row(8, refresh, addKey));
        body.FlowDirection = FlowDirection.LeftToRight;
        var answer = await Window.Dialogs.ShowAsync("Spino model", body, ["Choose", "Cancel"], maxWidth: 680);
        if (answer != 0) return;
        if (chosen.Length > 0 && chosen != core.Settings.SpinoBrain) ChooseModel(chosen);
        if (backup != core.Settings.SpinoBackupBrain && backup != chosen) SetBackup(backup);
    }
}
