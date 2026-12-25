using Trex.Core.Agents;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls.Templates;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

/// <summary>Edits a draft. Only Apply writes agent settings, including provider and model preferences.</summary>
internal sealed class ModelPicker
{
    private readonly MainWindow _window;
    private readonly Workspace _workspace;
    private readonly IReadOnlyList<IAgentAdapter> _agents;
    private readonly ProjectProfile? _project;
    private readonly Dictionary<string, AgentOptions> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBox _search = new() { PlaceholderText = "Search models" };
    private readonly ListBox _models = new() { MaxHeight = 255, MinHeight = 84, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _status = Kit.Text("", "small");
    private readonly TextBlock _notice = Kit.Text("", "small", "WarningBrush");
    private Button? _tryAgain;
    private readonly TextBlock _selection = Kit.Text("", "body");
    private readonly StackPanel _provider = Kit.Column(4);
    private readonly StackPanel _effort = Kit.Column(4);
    private readonly StackPanel _advanced = Kit.Column(8);
    private readonly TextBlock _searchHint = Kit.Text("", "caption");
    private readonly Button _refresh;
    private IAgentAdapter _agent;
    private string _filter = "";
    private bool _updating;
    private (string Agent, string Search, string Filter) _shownFor;

    private ModelPicker(MainWindow window, Workspace workspace, IReadOnlyList<IAgentAdapter> agents, ProjectProfile? project)
    {
        _window = window;
        _workspace = workspace;
        _agents = agents;
        _project = project;
        _agent = agents[0];
        _refresh = Kit.Button("Refresh models", () => _ = RefreshAsync(force: true), "subtle", Icons.Refresh);
        AutomationProperties.SetName(_search, "Search models");
        AutomationProperties.SetName(_models, "Model");
        AutomationProperties.SetName(_refresh, "Refresh models");
        _models.Classes.Add("model-options");
        _models.ItemTemplate = new FuncDataTemplate<ModelChoice>((choice, _) => choice is null ? null : ModelRow(choice));
        _search.TextChanged += (_, _) => RefreshView();
        _models.SelectionChanged += (_, _) =>
        {
            if (_updating || _models.SelectedItem is not ModelChoice choice) return;
            SelectModel(choice.Id, choice.Custom);
        };
    }

    /// <summary>One model: its name and facts, then a star (the main model) and a shield (the backup model of the same agent).</summary>
    private Control ModelRow(ModelChoice choice)
    {
        Control name = Kit.Text(choice.Label, "body");
        if (choice.IsNew) name = Kit.Row(8, name, Kit.Badge("New", Tone.Accent, ""));
        var text = Kit.Column(3, name, string.IsNullOrWhiteSpace(choice.Detail) ? null : Kit.Text(choice.Detail, "caption"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 2 };
        grid.Children.Add(text);
        if (choice.Id.Length == 0) return grid; // "Auto" has no star or shield
        var (main, backup) = (choice.Main, choice.Backup);
        Button Mark(string icon, bool on, Avalonia.Media.IBrush brush, string name, int column, Action click)
        {
            var button = new Button { Content = Icons.Icon(icon, 16, on ? brush : null, on ? 2.2 : 1.5), Padding = new Avalonia.Thickness(5), MinWidth = 30, MinHeight = 30, VerticalAlignment = VerticalAlignment.Center };
            button.Classes.Add("subtle");
            ToolTip.SetTip(button, name);
            AutomationProperties.SetName(button, name + ": " + choice.Label);
            button.Click += (_, e) => { e.Handled = true; click(); };
            Grid.SetColumn(button, column);
            return button;
        }
        grid.Children.Add(Mark(Icons.Star, main, HomePage.LeaderGold, main ? "Main model for every chat (starred)" : "Star: make this the main model for every chat", 1, () => MakeMain(choice)));
        grid.Children.Add(Mark(Icons.Shield, backup, HomePage.BackupAmber, backup ? "Backup model (tried first if the main model fails)" : "Use as the backup model", 2, () => ToggleBackup(choice)));
        return grid;
    }

    private bool IsMain(string id) => id.Length > 0
        && (_starred.TryGetValue(_agent.Id, out var starred) ? starred.Model : _originals.GetValueOrDefault(_agent.Id, (Options.Model, false)).Model) == id;

    private void MakeMain(ModelChoice choice)
    {
        if (Options.BackupModel == choice.Id) { Options.BackupModel = ""; _changed.Add(_agent.Id); }
        _starred[_agent.Id] = (choice.Id, choice.Custom);
        SelectModel(choice.Id, choice.Custom);
        RefreshView();
    }

    private void ToggleBackup(ModelChoice choice)
    {
        if (Options.Model == choice.Id)
        {
            _window.Toast("Choose a different model", "The main model cannot also be its own backup.", ToastKind.Info);
            return;
        }
        Options.BackupModel = Options.BackupModel == choice.Id ? "" : choice.Id;
        _changed.Add(_agent.Id);
        RefreshView();
    }

    // The saved (project or app) model of each agent before this dialog, and the models the user starred here as the new saved main model.
    private readonly Dictionary<string, (string Model, bool Custom)> _originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Model, bool Custom)> _starred = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The draft starts from the model this chat uses: the one chosen for this chat, otherwise the saved one.</summary>
    private AgentOptions Options => _drafts.GetValueOrDefault(_agent.Id) ?? (_drafts[_agent.Id] = NewDraft(_agent.Id));

    private AgentOptions NewDraft(string id)
    {
        var draft = _workspace.ModelOptions(id, _project).Clone();
        _originals[id] = (draft.Model, draft.CustomModel);
        if (_workspace.ChatModels.GetValueOrDefault(id) is { Length: > 0 } chosen && chosen != draft.Model) { draft.Model = chosen; draft.CustomModel = false; }
        return draft;
    }

    private string ProviderId => _workspace.ModelProviderId(_agent.Id, Options);
    private ModelDiscovery? Discovery => _workspace.Core.Models.Cached(_agent.Id, ProviderId, _project?.Path);

    public static async Task ShowAsync(MainWindow window, Workspace workspace, IReadOnlyList<IAgentAdapter> agents, ProjectProfile? project)
    {
        if (agents.Count == 0)
        {
            await window.Dialogs.MessageAsync("Models", "Enable an agent to choose its provider, model, and supported reasoning options.");
            return;
        }
        var picker = new ModelPicker(window, workspace, agents, project);
        var dialog = window.Dialogs.ShowAsync("Models", picker.Build(), ["Apply", "Cancel"], maxWidth: 680);
        picker._workspace.ScanChanged += picker.RefreshView;
        try
        {
            picker.LoadIfMissing();
            if (await dialog != 0 || picker._changed.Count == 0) return;
            // Clicking a model chooses it for this chat only. Only the star saves a model as the agent's main model for every chat; the backup and the
            // other settings are saved as before.
            foreach (var id in picker._changed)
            {
                var draft = picker._drafts[id];
                var inChat = draft.Model;
                var (savedModel, savedCustom) = picker._starred.TryGetValue(id, out var star) ? star : picker._originals.GetValueOrDefault(id, (draft.Model, draft.CustomModel));
                draft.Model = savedModel; draft.CustomModel = savedCustom;
                workspace.SetChatModel(id, inChat == savedModel ? "" : inChat);
            }
            workspace.SaveModelOptions(project, picker._changed.ToDictionary(id => id, id => picker._drafts[id]));
        }
        finally { picker._workspace.ScanChanged -= picker.RefreshView; }
    }

    private Control Build()
    {
        var agentPicker = Kit.Combo(_agents.Select(agent => (agent.Id, agent.Name)), _agent.Id, id =>
        {
            _agent = _agents.First(agent => agent.Id == id);
            _filter = "";
            _search.Text = "";
            RefreshView();
            LoadIfMissing();
        }, 250);
        AutomationProperties.SetName(agentPicker, "Agent");
        // The provider's own words are the information here, so the line they sit on wraps instead of being cut off,
        // and the next step sits beside it rather than in a toast that disappears.
        _status.TextWrapping = TextWrapping.Wrap;
        _notice.TextWrapping = TextWrapping.Wrap;
        _tryAgain = Kit.Button("Try again", () => _ = RefreshAsync(force: true), "subtle");
        AutomationProperties.SetName(_tryAgain, "Try again");
        RefreshView();
        return Kit.Column(10,
            _agents.Count > 1 ? Kit.SettingRow("Agent", null, agentPicker) : Kit.Text(_agent.Name, "subtitle"),
            _provider,
            Kit.Wrap(_status, _tryAgain, _refresh),
            _notice,
            Kit.Text("Model", "subtitle"),
            _search,
            _models,
            _searchHint,
            _selection,
            _effort,
            new Expander { Header = "Advanced model settings", Content = _advanced, HorizontalAlignment = HorizontalAlignment.Stretch });
    }

    private void LoadIfMissing()
    {
        // The first list of a project's own OpenCode configuration is loaded by the button; after that it is kept current like any other.
        if (ModelCatalog.NativeProject(_agent.Id, _project?.Path) is not null && Discovery is null) return;
        if ((ProviderId.Length > 0 || _agent.PassiveAuthCheck || _workspace.Auth.GetValueOrDefault(_agent.Id)?.State == AuthState.SignedIn)
            && _workspace.Core.Models.IsStale(_agent.Id, ProviderId, _project?.Path, ModelCatalog.OpenAge)
            && !_workspace.IsRefreshingModels(_agent.Id, ProviderId, _project?.Path))
            _ = RefreshAsync(force: false);
    }

    private async Task RefreshAsync(bool force)
    {
        var id = _agent.Id;
        var provider = ProviderId;
        if (_workspace.IsRefreshingModels(id, provider, _project?.Path))
        {
            if (force) _workspace.CancelModelRefresh(id, provider, _project?.Path);
            return;
        }
        var pending = _workspace.RefreshModelsAsync(id, provider, force, _project?.Path, ModelCatalog.OpenAge);
        RefreshView();
        await pending;
        RefreshView();
    }

    private void SelectModel(string id, bool custom, string? pinnedEffort = null)
    {
        if (pinnedEffort is null && Options.Model == id && Options.CustomModel == custom) return;
        if (pinnedEffort is not null) Options.SetEffort(ProviderId, id, pinnedEffort);
        Options.RememberModel(ProviderId, id, custom);
        Options.Model = id;
        Options.CustomModel = custom;
        _changed.Add(_agent.Id);
        RefreshView();
    }

    private void SelectProvider(string id)
    {
        if (Options.ProviderId == id) return;
        Options.RememberModel(ProviderId, Options.Model, Options.CustomModel);
        var providerKey = _agent is ProviderAdapter && id.Length == 0
            ? _workspace.Settings.Providers.FirstOrDefault()?.Id ?? "" : id;
        var previous = Options.GetModel(providerKey);
        Options.ProviderId = id;
        (Options.Model, Options.CustomModel) = previous;
        _changed.Add(_agent.Id);
        _filter = "";
        _search.Text = "";
        RefreshView();
        LoadIfMissing();
    }

    private void RefreshView()
    {
        using var perfTiming = PerfDiagnostics.Time("picker.refresh");
        if (_updating) return;
        _updating = true;
        try
        {
            var options = Options;
            var discovery = Discovery;
            var all = discovery?.Models ?? [];
            var loading = _workspace.IsRefreshingModels(_agent.Id, ProviderId, _project?.Path);
            var projectCatalog = ModelCatalog.NativeProject(_agent.Id, _project?.Path) is not null;
            var count = ModelCount(_agent, all);
            _notice.Text = _workspace.ModelOptions(_agent.Id, _project) is var saved && discovery is not null && !loading
                && Workspace.MissingModelText(_agent.Name, saved, discovery with { IsCached = false }) is { Length: > 0 } missing
                ? missing : discovery?.Notice is { Length: > 0 } said ? said
                : _workspace.Core.Registry.LastDetection(_agent.Id) is { } detected ? _workspace.Core.AgentUpdates.Notice(_agent, detected) : "";
            _notice.IsVisible = _notice.Text.Length > 0;
            _status.Text = projectCatalog && discovery is null && !loading
                ? "Load models from this project's OpenCode configuration. OpenCode may initialize its configured plugins."
                : StatusText(discovery, loading, _workspace.Auth.GetValueOrDefault(_agent.Id), ProviderId.Length > 0, count);
            if (_tryAgain is not null)
                _tryAgain.IsVisible = discovery is
                {
                    Status: ModelDiscoveryStatus.Failed or ModelDiscoveryStatus.Offline or ModelDiscoveryStatus.AuthenticationRequired
                        or ModelDiscoveryStatus.NotReady or ModelDiscoveryStatus.Unavailable,
                };
            _refresh.Content = loading ? "Cancel model refresh" : projectCatalog && discovery is null ? "Load project models" : "Refresh models";
            AutomationProperties.SetName(_refresh, _refresh.Content.ToString());
            var endpoint = _workspace.Settings.Providers.FirstOrDefault(provider => provider.Id == ProviderId);
            RenderProvider(all, endpoint);

            var search = (_search.Text ?? "").Trim();
            var filtered = FilterModels(all, _filter, search);
            var current = ModelSelection.Find(all, options.Model);
            var choices = new List<ModelChoice>();
            if (search.Length == 0 && _filter.Length == 0)
            {
                choices.Add(new("", "Auto", Detail: "Agent or provider default"));
                if (options.Model.Length > 0 && current is null)
                    choices.Add(new(options.Model, options.Model, options.CustomModel, options.CustomModel ? "Custom ID" : "Saved selection"));
                // The exact version behind an alias row, kept on purpose.
                else if (current is not null && current.Id != options.Model)
                    choices.Add(new(options.Model, $"{DisplayName(current)} ({options.Model})", options.CustomModel, "This exact version"));
            }
            if (_agent is AntigravityAdapter)
            {
                var matching = filtered.Select(ModelFamily).ToHashSet();
                choices.AddRange(all.GroupBy(ModelFamily).Where(family => matching.Contains(family.Key)).Select(family =>
                {
                    var chosen = family.FirstOrDefault(model => model.Id == options.Model);
                    var model = chosen ?? family.FirstOrDefault(item => item.DefaultEffort is null) ?? family.First();
                    return new ModelChoice(model.Id, DisplayName(model), chosen is not null && options.CustomModel, model.Facts, family.Any(item => item.IsNew));
                }));
            }
            else choices.AddRange(filtered.Select(model => new ModelChoice(model.Id, model.Label, Detail: model.Facts, IsNew: model.IsNew)));
            choices = choices.Select(item => item with { Main = IsMain(item.Id), Backup = item.Id.Length > 0 && options.BackupModel == item.Id }).ToList();
            // Status changes redraw this view often. The rows are replaced only when one of them changed, and the list then stays where the
            // person had scrolled it, so a fresh list arrives in place.
            if (_models.ItemsSource is not List<ModelChoice> shown || !shown.SequenceEqual(choices))
            {
                var scroll = (_models.Scroll as ScrollViewer)?.Offset;
                _models.ItemsSource = choices;
                if (scroll is { } offset && _shownFor == (_agent.Id, search, _filter))
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_models.Scroll is ScrollViewer viewer) viewer.Offset = offset; }, Avalonia.Threading.DispatcherPriority.Loaded);
                _shownFor = (_agent.Id, search, _filter);
            }
            _models.SelectedItem = choices.FirstOrDefault(item => item.Id == options.Model);
            _searchHint.Text = filtered.Count == 0 && (search.Length > 0 || _filter.Length > 0)
                ? "No models match this search." : "";
            _searchHint.IsVisible = _searchHint.Text.Length > 0;

            var effort = options.GetEffort(ProviderId, options.Model);
            var configuration = ModelSelection.Configure(_agent, options.Model, effort, all);
            // A level without a native setting is still a valid choice: T-Rex states the depth in the prompt.
            if (effort.Length > 0 && configuration.Problem.Length > 0 && GenericEfforts.Any(item => item.Value == effort)
                && ModelSelection.Configure(_agent, options.Model, "", all) is { Problem.Length: 0 } plainConfiguration)
                configuration = (plainConfiguration.Model, null, "");
            var effortIsSupported = effort.Length > 0 && configuration.Problem.Length == 0;
            var label = endpoint?.Name ?? _agent.Provider;
            var selected = _agent is AntigravityAdapter ? all.FirstOrDefault(model => model.Id == configuration.Model) : null;
            _selection.Text = $"Selected: {selected?.DisplayName ?? (string.IsNullOrEmpty(configuration.Model) ? "Auto" : configuration.Model)} · {label}";
            var selectedEffort = effortIsSupported ? effort : selected?.DefaultEffort;
            if (selectedEffort is { Length: > 0 }) _selection.Text += $" · {EffortText(selectedEffort)}";
            if (options.BackupModel.Length > 0) _selection.Text += $" · Backup model: {(all.FirstOrDefault(model => model.Id == options.BackupModel)?.DisplayName ?? options.BackupModel)}";
            if (options.Model.Length > 0 && current is null && !options.CustomModel && discovery is { Status: ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty, IsLastKnown: false, IsCached: false })
                _selection.Text += " · unavailable";
            RenderEffort(current, effort, configuration, all);
            RenderAdvanced(selected ?? current);
        }
        finally { _updating = false; }
    }

    private void RenderProvider(IReadOnlyList<ModelInfo> models, ProviderProfile? endpoint)
    {
        _provider.Children.Clear();
        if (_agent.ModelSettings.SupportsCustomEndpoint && _agent is CodexAdapter or ProviderAdapter)
        {
            var providers = new List<(string, string)> { ("", _agent is ProviderAdapter ? "First configured provider" : _agent.Provider) };
            providers.AddRange(_workspace.Settings.Providers.Select(item => (item.Id, item.Name)));
            if (Options.ProviderId.Length > 0 && endpoint is null)
                providers.Add((Options.ProviderId, Options.ProviderId + " · unavailable"));
            var picker = Kit.Combo(providers, Options.ProviderId, SelectProvider, 250);
            AutomationProperties.SetName(picker, "Model provider");
            _provider.Children.Add(Kit.SettingRow("Provider", null, picker));
        }
        else
        {
            var providerNames = models.Select(model => model.Provider).Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (providerNames.Length > 1)
            {
                var picker = Kit.Combo(new[] { ("", "All providers") }.Concat(providerNames.Select(name => (name, $"{name} ({models.Count(model => model.Provider.Equals(name, StringComparison.OrdinalIgnoreCase))} models)"))),
                    _filter, filter => { _filter = filter; RefreshView(); }, 250);
                AutomationProperties.SetName(picker, "Model provider");
                _provider.Children.Add(Kit.SettingRow("Provider", null, picker));
            }
            else _provider.Children.Add(Kit.Text(endpoint?.Name ?? _agent.Provider, "caption"));
        }
    }

    internal static readonly (string Value, string Label)[] GenericEfforts = [("", "Auto"), ("low", "Low"), ("medium", "Medium"), ("high", "High"), ("max", "Max")];

    private void RenderEffort(ModelInfo? model, string saved, (string? Model, string? Effort, string Problem) configuration,
        IReadOnlyList<ModelInfo> catalog)
    {
        _effort.Children.Clear();
        var problem = configuration.Problem;
        void SetEffort(string value)
        {
            Options.SetEffort(ProviderId, Options.Model, value);
            _changed.Add(_agent.Id);
            RefreshView();
        }
        if (model is not { Efforts.Count: > 0 })
        {
            // No native levels: the same five choices are still offered. T-Rex then adds one short depth instruction to the prompt.
            _effort.Children.Add(Kit.SettingRow("Reasoning effort", "This model has no native setting, so T-Rex tells it the depth in the prompt.",
                Kit.Combo(GenericEfforts, GenericEfforts.Any(item => item.Value == saved) ? saved : "", SetEffort, 200)));
            return;
        }
        if (_agent is AntigravityAdapter)
        {
            var family = ModelFamily(model);
            var order = model.Efforts.ToList();
            var variants = catalog.Where(item => ModelFamily(item) == family)
                .OrderBy(item => item.DefaultEffort is { } level ? order.IndexOf(level) : -1).ToArray();
            var variantsPicker = new ComboBox
            {
                MinWidth = 200,
                ItemsSource = variants.Select(item => EffortText(item.DefaultEffort ?? "")).ToArray(),
                SelectedIndex = problem.Length == 0 ? Array.FindIndex(variants, item => item.Id == configuration.Model) : -1,
            };
            variantsPicker.SelectionChanged += (_, _) =>
            {
                if (_updating || variantsPicker.SelectedIndex < 0) return;
                var variant = variants[variantsPicker.SelectedIndex];
                // Pin the exact catalog row and replace any legacy override stored for that row.
                SelectModel(variant.Id, custom: false, pinnedEffort: variant.DefaultEffort ?? "");
            };
            AutomationProperties.SetName(variantsPicker, model.EffortLabel);
            _effort.Children.Add(Kit.SettingRow(model.EffortLabel, problem.Length > 0 ? problem : null, variantsPicker));
            return;
        }
        var defaultLabel = model.DefaultEffort is { Length: > 0 } defaultEffort
            ? $"Default ({EffortText(defaultEffort)})" : "Default";
        var native = model.Efforts.Where(value =>
            ModelSelection.Configure(_agent, model.Id, value, Discovery?.Models ?? []).Problem.Length == 0).ToList();
        var values = new[] { ("", defaultLabel) }.Concat(native.Select(value => (value, EffortText(value))))
            // Low, Medium, High and Max are always offered. A level the model has no native setting for becomes a prompt instruction.
            .Concat(new[] { "low", "medium", "high", "max" }.Where(level => !native.Contains(level) && !(level == "max" && native.Contains("xhigh"))).Select(level => (level, EffortText(level))));
        var picker = Kit.Combo(values, problem.Length == 0 ? saved : "", SetEffort, 200);
        AutomationProperties.SetName(picker, model.EffortLabel);
        _effort.Children.Add(Kit.SettingRow(model.EffortLabel, problem.Length > 0 ? problem : null,
            Kit.Wrap(picker, saved.Length > 0 && problem.Length > 0 ? Kit.Button("Use default", () => SetEffort(""), "subtle") : null)));
    }

    private void RenderAdvanced(ModelInfo? model)
    {
        _advanced.Children.Clear();
        if (_agent is AntigravityAdapter && model is not null)
        {
            _advanced.Children.Add(Kit.SettingRow("Provider model ID", null, Kit.Selectable(model.Id, "small")));
            if (model.ProviderDisplayName is { Length: > 0 } providerLabel)
                _advanced.Children.Add(Kit.SettingRow("Provider label", null, Kit.Selectable(providerLabel, "small")));
        }
        var facts = new List<string>();
        if (model?.ContextWindow is { } context) facts.Add($"{context:N0} context tokens");
        if (model?.MaxOutputTokens is { } output) facts.Add($"{output:N0} output tokens");
        if (model?.CostHint is { Length: > 0 } cost) facts.Add(cost);
        if (facts.Count > 0) _advanced.Children.Add(Kit.Text(string.Join(" · ", facts), "caption"));
        if (model?.Description is { Length: > 0 } description) _advanced.Children.Add(Kit.Text(description, "small"));
        if (model is { ResolvedId: { Length: > 0 } exact } && Options.Model == model.Id && ModelSelection.Find(Discovery?.Models ?? [], exact)?.Id == model.Id)
            _advanced.Children.Add(Kit.SettingRow("Exact version", $"\"{model.Id}\" moves to the newest version by itself. Choose this to stay on {exact}.",
                Kit.Button("Keep " + exact, () => SelectModel(exact, custom: false), "subtle")));
        if (_agent.ModelSettings.SupportsTemperature)
        {
            var temperature = new NumericUpDown { Minimum = 0, Maximum = 2, Increment = 0.1m, FormatString = "0.0",
                Value = Options.Temperature is { } t ? (decimal)t : null, PlaceholderText = "Model default", MinWidth = 140 };
            temperature.ValueChanged += (_, change) =>
            {
                Options.Temperature = change.NewValue is { } value ? (double)value : null;
                _changed.Add(_agent.Id);
            };
            _advanced.Children.Add(Kit.SettingRow("Temperature", null, temperature));
        }
        if (_agent.ModelSettings.SupportsContextWindowSelection)
        {
            var sizes = new[] { 0, 4096, 8192, 16384, 32768, 65536, 131072 };
            var saved = Options.ContextWindow ?? 0;
            var choices = sizes.Append(saved).Distinct().Order().Select(size => (size, size == 0 ? "Model default" : $"{size:N0} tokens"));
            _advanced.Children.Add(Kit.SettingRow("Context window", null, Kit.Combo(choices, saved, value =>
            {
                Options.ContextWindow = value == 0 ? null : value;
                _changed.Add(_agent.Id);
            }, 180)));
        }
        var custom = new TextBox { Text = Options.CustomModel ? Options.Model : "", PlaceholderText = "Exact model ID", MinWidth = 180 };
        AutomationProperties.SetName(custom, "Custom model ID");
        _advanced.Children.Add(Kit.SettingRow("Custom model ID", null, Kit.Row(6, custom, Kit.Button("Use ID", () =>
        {
            var id = (custom.Text ?? "").Trim();
            if (_agent is OpenCodeAdapter ? !ModelName.IsValidRoute(id) : !ModelName.IsValid(id))
            {
                _window.Toast("Model ID is invalid", "Use the exact ID supplied by your provider.", ToastKind.Error);
                return;
            }
            SelectModel(id, custom: true);
        }, "subtle"))));
    }

    internal static IReadOnlyList<ModelInfo> FilterModels(IReadOnlyList<ModelInfo> models, string provider, string search) =>
        models.Where(model => provider.Length == 0 || model.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase))
            .Where(model => search.Length == 0 || model.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
                || model.ResolvedId?.Contains(search, StringComparison.OrdinalIgnoreCase) == true
                || model.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || model.Provider.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static string DisplayName(ModelInfo model) => ModelLabels.Complete(model);

    private static (string Id, string Name) ModelFamily(ModelInfo model) =>
        (model.ReasoningFamilyId ?? model.Id, model.DisplayName);

    internal static int ModelCount(IAgentAdapter agent, IReadOnlyList<ModelInfo> models) => agent is AntigravityAdapter
        ? models.Select(ModelFamily).Distinct().Count() : models.Count;

    internal static string StatusText(ModelDiscovery? discovery, bool loading, AuthCheck? auth = null, bool customProvider = false,
        int? modelCount = null)
    {
        var count = modelCount ?? discovery?.Models.Count ?? 0;
        if (loading) return count > 0 ? $"{count} models · checking for newer ones…" : "Loading models…";
        var historical = discovery is not null && (discovery.IsCached || DateTimeOffset.UtcNow - discovery.RetrievedAt > ModelCatalog.Lifetime);
        var openCodeCatalog = discovery?.Source.StartsWith("opencode ", StringComparison.Ordinal) == true;
        var status = discovery?.Status switch
        {
            ModelDiscoveryStatus.Ok when historical && openCodeCatalog => $"Cached catalog · {count} models · {discovery.RetrievedAt.ToLocalTime():g}",
            ModelDiscoveryStatus.Ok when historical => $"Last checked catalog · {count} models · {discovery.RetrievedAt.ToLocalTime():g}",
            ModelDiscoveryStatus.Ok when openCodeCatalog => $"{count} models discovered · route not tested",
            ModelDiscoveryStatus.Ok => $"{count} models checked",
            ModelDiscoveryStatus.Empty when historical => $"Last checked catalog was empty · {discovery.RetrievedAt.ToLocalTime():g}",
            ModelDiscoveryStatus.Empty => "No models",
            ModelDiscoveryStatus.AuthenticationRequired => "Authentication required",
            ModelDiscoveryStatus.Offline => "Provider offline",
            ModelDiscoveryStatus.Failed => "Refresh failed",
            ModelDiscoveryStatus.NotReady => "Agent unavailable",
            ModelDiscoveryStatus.Unavailable => "Model list unavailable",
            _ when !customProvider && auth?.State == AuthState.SignedOut => "Authentication required",
            _ => "Models not loaded",
        };
        if (discovery?.IsLastKnown == true) status += $" · {count} last known models · {(discovery.LastKnownAt ?? discovery.RetrievedAt).ToLocalTime():g}";
        if (discovery is { Status: not ModelDiscoveryStatus.Ok, Message.Length: > 0 }) status += " · " + discovery.Message;
        return status;
    }

    internal static string EffortText(string effort) => effort.ToLowerInvariant() switch
    {
        "xhigh" => "Extra high",
        "" => "Default",
        _ => char.ToUpperInvariant(effort[0]) + effort[1..],
    };

    private sealed record ModelChoice(string Id, string Label, bool Custom = false, string Detail = "", bool IsNew = false, bool Main = false, bool Backup = false)
    {
        public override string ToString() => Label;
    }
}
