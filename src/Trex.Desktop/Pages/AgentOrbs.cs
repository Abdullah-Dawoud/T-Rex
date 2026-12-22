using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>What one agent shows in its circle and in the card that opens from it.</summary>
/// <param name="Id">Names the circle in its row.</param>
/// <param name="AgentId">The agent in T-Rex's registry; empty for a provider that is called directly.</param>
internal sealed record AgentOrbItem(string Id, string AgentId, string Name, string Provider, AgentStatusDot.Look Look, string Label, AgentUsageSummary Usage, bool SignIn = false)
{
    public string Initials { get; init; } = HomePage.Initials(Name);
}

/// <summary>One answer in the card's role box.</summary>
internal sealed record AgentOrbRole(string Key, string Label, string Detail, Func<Control> Icon);

/// <summary>The card's role box: a small icon that says the agent's role, and the explicit choice behind it.</summary>
internal sealed record AgentOrbRoleBox(string Title, string Name, string Current, Control Icon, string Tip, IReadOnlyList<AgentOrbRole> Choices, Action<string> Pick)
{
    /// <summary>Under the choices: a warning, or one more field.</summary>
    public Control? Foot { get; init; }
}

/// <summary>What differs between the two sides that show agents this way: T-Rex (a team) and Spino (one model at a time).</summary>
internal sealed class AgentOrbOptions
{
    /// <summary>The tick's words: "In this chat".</summary>
    public required string UseText { get; init; }
    public required string UseTip { get; init; }
    public required Func<AgentOrbItem, string> UseName { get; init; }
    /// <summary>What a dimmed circle says about itself.</summary>
    public required string OffText { get; init; }
    public required Func<string, bool> IsUsed { get; init; }
    public required Action<string, bool> Use { get; init; }
    public required Func<AgentOrbItem, AgentOrbRoleBox> Role { get; init; }
    /// <summary>The small mark on the circle's corner (T-Rex's Leader star, Spino's backup shield), if any.</summary>
    public required Func<AgentOrbItem, Control?> Mark { get; init; }
    /// <summary>The card's border when it isn't the usual one.</summary>
    public Func<AgentOrbItem, IBrush?>? CardBorder { get; init; }
    public required Func<AgentOrbItem, (string Tip, Control Panel)> Settings { get; init; }
    public required string ModelTip { get; init; }
    /// <summary>Opens the model picker; the answer is the circle whose card opens again afterwards.</summary>
    public required Func<AgentOrbItem, Task<string>> ChooseModel { get; init; }
    /// <summary>More lines in the usage details.</summary>
    public Func<AgentOrbItem, IEnumerable<string>>? MoreUsage { get; init; }
    /// <summary>The agents whose model lists the refresh button reads again.</summary>
    public required Func<IEnumerable<string>> ModelAgents { get; init; }
    /// <summary>Draws the row again: now, or in a moment with whatever else changes until then.</summary>
    public required Action Redraw { get; init; }
    public required Action RedrawSoon { get; init; }
    /// <summary>Ticking one takes the tick off the others, so the other circles follow while a card is still open.</summary>
    public bool OneAtATime { get; init; }
    public Thickness RosterMargin { get; init; } = new(16, 4, 16, 6);
}

/// <summary>
/// The agents as small circles in a row with a button that refreshes their models, and the card that opens from a circle: the agent's
/// state, its role, the tick that uses it, its usage, its model and its settings. One control for T-Rex's Home and for Spino's chat.
/// </summary>
internal sealed class AgentOrbStrip : StackPanel
{
    private static readonly TimeSpan UsageMaxAge = TimeSpan.FromMinutes(5);
    private readonly MainWindow _window;
    private readonly Workspace _workspace;   // a side chat has its own
    private readonly AgentOrbOptions _options;
    private readonly WrapPanel _roster;
    private readonly Button _refresh = new();
    private readonly HashSet<string> _usageRefreshing = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AgentOrbItem> _items = [];
    private string _signature = "";
    private string _cardSignature = "";
    private bool _refreshing;
    private (Flyout Card, string Id)? _elsewhere;

    public AgentOrbStrip(MainWindow window, Workspace workspace, AgentOrbOptions options)
    {
        _window = window;
        _workspace = workspace;
        _options = options;
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        _roster = new WrapPanel { Margin = options.RosterMargin, VerticalAlignment = VerticalAlignment.Center };
        _refresh.Classes.Add("inline");
        _refresh.Content = Kit.Icon(Icons.Refresh, 14);
        _refresh.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(_refresh, "Refresh models");
        AutomationProperties.SetName(_refresh, "Refresh models");
        _refresh.Click += (_, _) => _ = RefreshModelsAsync();
        Children.AddRange([_roster, _refresh]);
        AutomationProperties.SetName(this, "Agents");
    }

    /// <summary>The circles, in order.</summary>
    internal IReadOnlyList<Button> Orbs => _roster.Children.OfType<Button>().ToList();

    /// <summary>Makes the next <see cref="Show"/> draw even when nothing it shows has changed.</summary>
    public void Invalidate() => _signature = "";

    /// <summary>Draws the row when what it shows changed; <paramref name="state"/> is everything beside the items that the circles and cards read.</summary>
    public void Show(IReadOnlyList<AgentOrbItem> items, string state)
    {
        _items = items;
        var signature = string.Join("\n", items.Select(item => $"{item.Id}|{item.Label}|{item.Look}|{item.SignIn}|{item.Usage.Evidence}|{item.Usage.UsedFraction}|{item.Usage.WeeklyTokens}")) + "|" + state;
        if (signature == _signature && _roster.Children.Count > 0) return;
        // An open card stays open: rebuilding the row would destroy the circle it hangs from. Its content is redrawn in place
        // (unless one of its own menus is open) and the row is rebuilt when the card closes.
        if (OpenCard() is { } open && items.FirstOrDefault(item => item.Id == open.Id) is { } shown)
        {
            if (signature != _cardSignature && !(open.Card.Content as Control)!.GetLogicalDescendants().OfType<Button>().Any(button => button.Flyout is { IsOpen: true }))
            {
                _cardSignature = signature;
                open.Card.Content = Card(shown);
            }
            if (_options.OneAtATime)
                foreach (var orb in Orbs) orb.Opacity = _options.IsUsed((string)orb.Tag!) ? 1 : 0.45;
            return;
        }
        _signature = signature;
        _roster.Children.Clear();
        foreach (var item in items) _roster.Children.Add(Orb(item));
        // An empty roster is not a row. With no agent there is nothing to list and nothing to refresh, and the heading over an
        // empty line read as a hole between the run and the request. The row appears the moment an agent does.
        _roster.IsVisible = items.Count > 0;
        IsVisible = items.Count > 0;
        foreach (var item in items)
            if (item.AgentId.Length > 0 && _workspace.Core.Registry.Get(item.AgentId) is IAccountUsageSource) MaybeRefreshUsage(item.AgentId);
    }

    private (Flyout Card, string Id)? OpenCard() =>
        _elsewhere is { Card.IsOpen: true } other ? other
        : Orbs.FirstOrDefault(button => button.Flyout is { IsOpen: true }) is { Flyout: Flyout card, Tag: string id } ? (card, id) : null;

    /// <summary>
    /// One agent as a small circle in a row: its initials, a ring in its status colour, its mark, and a dimmed face when the agent is
    /// off. A click opens the agent's full card beside the circle, so the row stays small and every control the card had is still one
    /// click away.
    /// </summary>
    private Button Orb(AgentOrbItem item)
    {
        const double size = 34;
        var used = _options.IsUsed(item.Id);
        var face = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(2),
            Child = new TextBlock
            {
                Text = item.Initials, FontSize = 12, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        face.Res(Border.BackgroundProperty, "SurfaceBrush");
        face.Res(Border.BorderBrushProperty, item.Look.BrushKey);
        ((TextBlock)face.Child).Res(TextBlock.ForegroundProperty, "TextBrush");
        // The status dot keeps its name, so automation that asks an agent's state still finds it.
        var dot = new Ellipse { Width = 9, Height = 9, StrokeThickness = 2, Name = "StatusDot", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        dot.Res(Shape.FillProperty, item.Look.BrushKey);
        dot.Res(Shape.StrokeProperty, "AppBgBrush");
        var stack = new Grid { Width = size, Height = size };
        stack.Children.Add(face);
        stack.Children.Add(dot);
        if (_options.Mark(item) is { } mark)
        {
            mark.HorizontalAlignment = HorizontalAlignment.Right; mark.VerticalAlignment = VerticalAlignment.Top;
            // A dimmed circle is drawn as one layer that ends at its own edge, so the mark stays inside it there.
            mark.Margin = used ? new Thickness(0, -4, -4, 0) : default;
            stack.Children.Add(mark);
        }
        var orb = new Button { Content = stack, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(size / 2) };
        orb.Classes.Add("agent-orb");
        orb.Opacity = used ? 1 : 0.45;
        ToolTip.SetTip(orb, item.Name + " · " + item.Label + "\n" + item.Look.Tooltip + (used ? "" : "\n" + _options.OffText));
        AutomationProperties.SetName(orb, item.Name + " agent");
        AutomationProperties.SetHelpText(orb, item.Look.State.ToString());
        // The card opens beside the circle, to its right. The roster redraws the circles whenever an agent's state
        // changes, so the card built here is the one for the state on screen.
        var flyout = new Flyout { Placement = PlacementMode.RightEdgeAlignedTop, ShowMode = FlyoutShowMode.Standard, Content = Card(item) };
        flyout.Closed += (_, _) => _options.RedrawSoon();
        orb.Tag = item.Id;
        orb.Flyout = flyout;
        return orb;
    }

    /// <summary>Opens an agent's card from its circle, or from <paramref name="anchor"/> when the circles aren't on screen or something else asked for it.</summary>
    public void OpenCard(string id, Control? anchor = null)
    {
        if (anchor is null)
        {
            if (Orbs.FirstOrDefault(button => id.Equals(button.Tag as string, StringComparison.Ordinal)) is { } orb) orb.Flyout?.ShowAt(orb);
            return;
        }
        if (_items.FirstOrDefault(item => item.Id == id) is not { } shown) return;
        var card = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, ShowMode = FlyoutShowMode.Standard, Content = Card(shown) };
        card.Closed += (_, _) => { if (ReferenceEquals(_elsewhere?.Card, card)) _elsewhere = null; _options.RedrawSoon(); };
        _elsewhere = (card, id);
        card.ShowAt(anchor);
    }

    /// <summary>The picker covers the card, so the card is reopened when the picker closes.</summary>
    private async Task ChooseModelAsync(AgentOrbItem item)
    {
        OpenCard()?.Card.Hide();   // the list opens in its place, never under it
        var id = await _options.ChooseModel(item);
        _options.Redraw();
        if (IsEffectivelyVisible) OpenCard(id);
    }

    internal Control Card(AgentOrbItem item)
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        dot.Res(Shape.FillProperty, item.Look.BrushKey);
        // The dot is tiny; a transparent host gives the tooltip a usable hover target.
        var dotHost = new Border { Child = dot, Padding = new Thickness(4), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Name = "StatusDot" };
        ToolTip.SetTip(dotHost, item.Look.Tooltip);
        AutomationProperties.SetName(dotHost, item.Name + " status: " + item.Look.Tooltip);
        AutomationProperties.SetHelpText(dotHost, item.Look.State.ToString());

        var name = Kit.Text(item.Name, "small");
        name.FontWeight = FontWeight.SemiBold;
        name.VerticalAlignment = VerticalAlignment.Center;

        var model = new Button { Content = Kit.Row(4, Kit.Text(item.Label, "caption", "Text2Brush").Trimmed(200), Kit.Icon(Icons.ChevronDown, 11, "Text3Brush")), MaxWidth = 230 };
        model.Classes.Add("inline");
        model.Click += (_, _) => _ = ChooseModelAsync(item);
        ToolTip.SetTip(model, $"Model: {item.Label}\n{_options.ModelTip}");
        AutomationProperties.SetName(model, "Choose model for " + item.Name);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto") };
        void Put(Control control, int column) { Grid.SetColumn(control, column); header.Children.Add(control); }
        Put(dotHost, 0);
        Put(name, 1);
        Put(RoleButton(item), 2);
        Put(UseToggle(item), 3);
        Put(UsageRing(item, 24), 4);

        var content = Kit.Column(2, header, Kit.Row(2, model, SettingsButton(item)));
        if (item.SignIn && _workspace.Core.Registry.Get(item.AgentId) is { Setup.CanSignIn: true } && !_workspace.IsRunning)
            content.Children.Add(Kit.Button("Sign in", () => _ = _workspace.StartSignInAsync(item.AgentId), "link", Icons.Shield));
        var card = new Border { Child = content, Padding = new Thickness(10, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), MinWidth = 200 };
        card.Classes.Add("agent-card");
        card.Res(Border.BackgroundProperty, "SurfaceBrush");
        if (_options.CardBorder?.Invoke(item) is { } border) card.BorderBrush = border;
        else card.Res(Border.BorderBrushProperty, "BorderBrush");
        AutomationProperties.SetName(card, $"{item.Name} agent card");
        return card;
    }

    /// <summary>The tick that turns the agent on or off here. A refused change (the last one) snaps back.</summary>
    private Control UseToggle(AgentOrbItem item)
    {
        var use = new CheckBox { IsChecked = _options.IsUsed(item.Id), Content = Kit.Text(_options.UseText, "caption", "Text2Brush"), HorizontalAlignment = HorizontalAlignment.Right,
            MinHeight = 24, Margin = new Thickness(6, 0, 4, 0) };
        ToolTip.SetTip(use, _options.UseTip);
        AutomationProperties.SetName(use, _options.UseName(item));
        use.IsCheckedChanged += (_, _) =>
        {
            if ((use.IsChecked == true) == _options.IsUsed(item.Id)) return;
            _options.Use(item.Id, use.IsChecked == true);
            if (use.IsChecked != _options.IsUsed(item.Id)) use.IsChecked = _options.IsUsed(item.Id);
        };
        return use;
    }

    /// <summary>One role control per card. It opens an explicit choice, so choosing one role never sets another by accident.</summary>
    private Button RoleButton(AgentOrbItem item)
    {
        var box = _options.Role(item);
        var button = new Button { Name = "RoleButton", Content = box.Icon };
        button.Classes.Add("inline");
        ToolTip.SetTip(button, box.Tip);
        AutomationProperties.SetName(button, box.Name);
        AutomationProperties.SetHelpText(button, box.Current);
        var panel = Kit.Column(8, Kit.Text(box.Title, "body"));
        foreach (var choice in box.Choices)
        {
            var radio = new RadioButton { GroupName = "role-" + item.Id, IsChecked = box.Current == choice.Key,
                Content = Kit.Column(0, Kit.Row(6, choice.Icon(), Kit.Text(choice.Label, "small")), Kit.Text(choice.Detail, "caption", "Text2Brush")) };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true && box.Current != choice.Key) { button.Flyout?.Hide(); box.Pick(choice.Key); } };
            AutomationProperties.SetName(radio, choice.Label);
            panel.Children.Add(radio);
        }
        if (box.Foot is not null) panel.Children.Add(box.Foot);
        panel.Width = 300;
        button.Flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        return button;
    }

    /// <summary>The agent's settings in a flyout behind one small icon.</summary>
    private Control SettingsButton(AgentOrbItem item)
    {
        var (tip, panel) = _options.Settings(item);
        panel.Width = 280;
        var tune = new Button { Content = Kit.Icon(Icons.Settings, 13, "Text3Brush"), Name = "TuneButton" };
        tune.Classes.Add("inline");
        ToolTip.SetTip(tune, tip);
        AutomationProperties.SetName(tune, "Work settings for " + item.Name);
        tune.Flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        return tune;
    }

    /// <summary>A role or mark icon: an outline in the role's colour, filled for the one that leads, with a letter where two share a shape.</summary>
    internal static Control Glyph(string icon, IBrush brush, bool filled, string? text = null)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(icon), Stroke = brush, StrokeThickness = 1.7, Fill = filled ? brush : Brushes.Transparent, StrokeJoin = PenLineJoin.Round };
        var grid = new Grid { Width = 15, Height = 15 };
        grid.Children.Add(new Viewbox { Child = new Canvas { Width = 24, Height = 24, Children = { path } }, Width = 15, Height = 15 });
        if (text is not null)
        {
            var letter = new TextBlock { Text = text, FontSize = 7.5, FontWeight = FontWeight.Bold, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1) };
            grid.Children.Add(letter);
        }
        return grid;
    }

    /// <summary>Complete model label (family and version) for an agent card. The provider model ID stays unchanged.</summary>
    internal static string ModelLabel(TrexCore core, string agentId, string? modelId, string providerId = "", string? effort = null, bool showEffort = true)
    {
        var catalog = core.Models.Cached(agentId, providerId)?.Models ?? core.Models.Cached(agentId)?.Models ?? [];
        var model = modelId is { Length: > 0 } id ? catalog.FirstOrDefault(item => item.Id == id) : null;
        var label = model is not null ? ModelLabels.Complete(model) : modelId is { Length: > 0 } raw ? ModelLabels.FromId(raw) ?? raw : "Auto model";
        if (showEffort && (effort ?? model?.DefaultEffort) is { Length: > 0 } level) label += " · " + ModelPicker.EffortText(level);
        return label;
    }

    // ── models and usage ────────────────────────────────────────────────

    /// <summary>Refreshes model discovery for every agent in the row, then redraws the cards.</summary>
    internal async Task RefreshModelsAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        _refresh.IsEnabled = false;
        ToolTip.SetTip(_refresh, "Refreshing models...");
        try
        {
            var ids = _options.ModelAgents().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var results = await Task.WhenAll(ids.Select(id => _workspace.RefreshModelsAsync(id)));
            var failed = ids.Zip(results).Where(pair => pair.Second is null or { Status: not (ModelDiscoveryStatus.Ok or ModelDiscoveryStatus.Empty) }).ToArray();
            if (failed.Length > 0)
                _window.Toast("Some model lists did not refresh", string.Join("\n", failed.Select(pair =>
                    $"{_workspace.Core.Registry.Get(pair.First)?.Name ?? pair.First}: {pair.Second?.Message ?? "no answer"}")), ToastKind.Info);
        }
        finally
        {
            _refreshing = false;
            _refresh.IsEnabled = true;
            ToolTip.SetTip(_refresh, "Refresh models");
            Invalidate();
            _options.Redraw();
        }
    }

    private void MaybeRefreshUsage(string id, bool force = false)
    {
        var current = _workspace.AccountUsage.GetValueOrDefault(id);
        if (!force && current is not null && DateTimeOffset.UtcNow - current.RefreshedAt < UsageMaxAge) return;
        if (!_usageRefreshing.Add(id)) return;
        _ = Task.Run(async () =>
        {
            try { await _workspace.RefreshAccountUsageAsync(id); }
            finally { Avalonia.Threading.Dispatcher.UIThread.Post(() => { _usageRefreshing.Remove(id); _options.RedrawSoon(); }); }
        });
    }

    private Control UsageRing(AgentOrbItem item, double size)
    {
        var summary = item.Usage;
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
        var label = Kit.Text(HomePage.RingText(summary), "caption");
        label.FontSize = size <= 24 ? 8 : 10;
        label.HorizontalAlignment = HorizontalAlignment.Center; label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        var button = new Button { Content = grid, Name = "UsageRing" };
        button.Classes.Add("inline");
        ToolTip.SetTip(button, summary.Tooltip(item.Name));
        AutomationProperties.SetName(button, "Usage for " + item.Name);
        AutomationProperties.SetHelpText(button, summary.Tooltip(item.Name));
        button.Flyout = new Flyout { Content = UsageDetails(item), Placement = PlacementMode.BottomEdgeAlignedRight };
        return button;
    }

    private Control UsageDetails(AgentOrbItem item)
    {
        var summary = item.Usage;
        var column = Kit.Column(6, Kit.Text(item.Name + " usage", "body"));
        column.Children.Add(Kit.Text($"{item.Provider} · {item.Label}", "small", "Text2Brush"));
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
        foreach (var line in summary.Tooltip(item.Name).Split('\n').Skip(1))
            column.Children.Add(Wrapped(line, "small"));
        foreach (var line in _options.MoreUsage?.Invoke(item) ?? []) column.Children.Add(Wrapped(line, "small"));
        if (summary.CostUsd is { } cost) column.Children.Add(Kit.Text($"Cost reported for 7 days: ${cost:0.####}", "small"));
        if (summary.Models.Count > 0)
        {
            column.Children.Add(Kit.Text("This chat", "caption", "Text2Brush"));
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
        if (item.AgentId.Length > 0 && _workspace.Core.Registry.Get(item.AgentId) is IAccountUsageSource)
            column.Children.Add(Kit.Button("Refresh usage", () => MaybeRefreshUsage(item.AgentId, force: true), "subtle", Icons.Refresh));
        column.Width = 320;
        return column;
    }

    private static TextBlock Wrapped(string text, string style)
    {
        var block = Kit.Selectable(text, style);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
