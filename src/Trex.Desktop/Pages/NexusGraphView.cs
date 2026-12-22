using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>The single Nexus presentation used by Graph, History and expanded workspaces.</summary>
public sealed class NexusGraphView : UserControl
{
    private Session? _session;
    private RuntimeEvent[] _events;
    private IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? _turns;
    private bool _live;
    private Action<string> _select;
    private readonly Action<string>? _open;
    private readonly CollaborationGraphState _state;
    private readonly Action? _save;
    private readonly Func<CancellationToken, Task<NexusContext>>? _loadContext;
    private readonly NexusLayout _layout = new();
    private readonly NexusCanvas _canvas = new();
    private NexusSnapshot _snapshot = new([], [], "");
    private NexusContext? _context;
    private CancellationTokenSource? _contextCancellation;
    private readonly TextBox _search = new() { PlaceholderText = "Find...", MinWidth = 100 };
    private readonly TextBlock _status = Kit.Text("", "caption");
    private readonly TextBlock _scope = Kit.Text("", "caption");
    private readonly StackPanel _inspector = Kit.Column(12);
    private readonly ScrollViewer _inspection;
    private readonly Grid _body = new() { ColumnDefinitions = new ColumnDefinitions("*,300"), ColumnSpacing = 1, ClipToBounds = true };
    private readonly StackPanel _results = Kit.Column(3);
    private readonly WrapPanel _legend = Kit.Wrap();
    private readonly ListBox _navigator = new() { MaxHeight = 220 };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { "All entities" }.Concat(Enum.GetNames<NexusKind>()).ToArray(), SelectedIndex = 0, MinWidth = 110 };
    private readonly Avalonia.Threading.DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private string _selected = "";
    /// <summary>The last selection handed in by the page, so a repeat of it on the next update changes nothing.</summary>
    private string _external = "";
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);
    private int _depth;
    private bool _ready;
    private Window? _expandedWindow;
    private NexusGraphView? _expanded;
    public NexusEntity? SelectedEntity => _snapshot.Entities.FirstOrDefault(n => n.Id == _selected);
    public bool IsNeighborhoodFocused => _depth > 0;
    public NexusSnapshot Snapshot => _snapshot;

    public NexusGraphView(Session? session, RuntimeEvent[] events, Action<string> select, string selected, bool live,
        CollaborationGraphState? state = null, Action? save = null, Action<string>? open = null,
        IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? turns = null,
        Func<CancellationToken, Task<NexusContext>>? loadContext = null, bool expandable = true)
    {
        using var perfTiming = PerfDiagnostics.Time("nexus.ctor");
        _session = session; _events = events; _turns = turns; _live = live; _select = select; _open = open;
        _state = state ?? new(); _save = save; _loadContext = loadContext;
        _kind.SelectedItem = Enum.TryParse<NexusKind>(_state.NexusKindFilter, out _) ? _state.NexusKindFilter : "All entities";
        _inspection = new ScrollViewer { Content = new Border { Padding = new Thickness(18), Child = _inspector },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _inspection.Res(BackgroundProperty, "SurfaceBrush");
        // One slim toolbar above the atlas: search plus icon buttons. Filters live in a flyout, the legend and status share one footer line.
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        AutomationProperties.SetName(_search, "Search Nexus"); searchRow.Children.Add(_search);
        _search.MinHeight = 28; _search.Padding = new Thickness(8, 3);
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Find(_search.Text ?? ""); e.Handled = true; } else if (e.Key == Key.Escape) _search.Text = ""; };
        _search.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) SearchResults(); };
        Button Tool(string icon, string name, Action action, string tip)
        {
            var button = Kit.IconButton(icon, name, action);
            button.MinHeight = 28; button.MinWidth = 28; button.Padding = new Thickness(5);
            ToolTip.SetTip(button, tip);
            return button;
        }
        var optionsButton = Tool(Icons.Settings, "Explore & filter", () => { }, "Filter by kind, zoom, and browse entities");
        optionsButton.Flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new Border { MaxWidth = 340, Child = Kit.Column(8, _kind,
                Kit.Wrap(Kit.Button("Zoom in", () => _canvas.Scale(1.2), "subtle"), Kit.Button("Zoom out", () => _canvas.Scale(1 / 1.2), "subtle"),
                    Kit.Button("Reset", () => { ShowAll(); Fit(); }, "subtle"),
                    loadContext is not null ? Kit.Button("Refresh knowledge", () => _ = LoadContext(), "subtle") : null),
                Kit.Text("Arrow keys explore · wheel zooms · drag background pans · Home fits", "caption"),
                new Expander { Header = "Entity navigator", Content = _navigator }) },
        };
        var actions = Kit.Row(0, Tool(Icons.Expand, "Fit atlas", Fit, "Fit the whole atlas in view"),
            Tool(Icons.Eye, "Neighborhood", FocusNeighborhood, "Show only the selected entity and its neighbors"),
            Tool(Icons.Graph, "All", ShowAll, "Show every entity"),
            expandable ? Tool(Icons.External, "Expand", Expand, "Open the atlas in its own window") : null, optionsButton);
        Grid.SetColumn(actions, 1); searchRow.Children.Add(actions);
        AutomationProperties.SetName(_navigator, "Nexus entity navigator");
        _navigator.SelectionChanged += (_, _) => { if (_navigator.SelectedItem is NexusChoice choice) Open(choice.Id); };
        _kind.SelectionChanged += (_, _) => { if (_ready) { _state.NexusKindFilter = _kind.SelectedItem as string ?? "All entities"; ApplyVisibility(); } };
        _body.Children.Add(_canvas); Grid.SetColumn(_inspection, 1); _body.Children.Add(_inspection);
        var chrome = Kit.Column(2, searchRow, _results);
        chrome.Margin = new Thickness(6, 4, 6, 2);
        _status.TextWrapping = TextWrapping.NoWrap; _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _legend.Orientation = Orientation.Horizontal;
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(8, 1) };
        footer.Children.Add(_legend); Grid.SetColumn(_status, 1); _status.VerticalAlignment = VerticalAlignment.Center; footer.Children.Add(_status);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), ClipToBounds = true };
        root.Children.Add(chrome); Grid.SetRow(_body, 1); root.Children.Add(_body); Grid.SetRow(footer, 2); root.Children.Add(footer);
        Content = root;
        _canvas.Picked += id =>
        {
            if (!id.StartsWith(NexusGrouping.Prefix, StringComparison.Ordinal)) { Open(id); return; }
            _expandedGroups.Add(id); ApplyVisibility();
        };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _save?.Invoke(); };
        _canvas.ViewChanged += () =>
        {
            if (!_ready) return;
            _state.NexusZoom = _canvas.Zoom; _state.NexusPanX = _canvas.Pan.X; _state.NexusPanY = _canvas.Pan.Y; _state.HasNexusViewport = true;
            _saveTimer.Stop(); _saveTimer.Start(); UpdateStatus();
        };
        SizeChanged += (_, _) => { Adapt(); if (!_state.HasNexusViewport) _canvas.Fit(); };
        // The canvas is measured after the view: the atlas is arranged for its real shape, not the shape it was born with.
        _canvas.PropertyChanged += (_, args) => { if (args.Property == BoundsProperty) Reflow(); };
        Loaded += (_, _) =>
        {
            Adapt();
            if (_state.HasNexusViewport) _canvas.Restore(_state.NexusZoom, new(_state.NexusPanX, _state.NexusPanY)); else Fit();
            if (_loadContext is not null && _context is null) _ = LoadContext();
        };
        Unloaded += (_, _) => { _contextCancellation?.Cancel(); _saveTimer.Stop(); };
        Rebuild(); _ready = true;
        _external = selected;
        Select(selected.Length > 0 ? selected : _state.Selected);
    }

    private void Adapt()
    {
        var wide = Bounds.Width >= 850;
        var shown = !_state.InspectorClosed && (wide || SelectedEntity is not null);
        _body.ColumnDefinitions = new ColumnDefinitions(wide && shown ? "*,300" : "*");
        _body.RowDefinitions = new RowDefinitions(wide ? "*" : "*,Auto");
        Grid.SetColumn(_inspection, wide && shown ? 1 : 0); Grid.SetRow(_inspection, wide ? 0 : 1);
        _inspection.MaxHeight = wide ? double.PositiveInfinity : Math.Clamp(Bounds.Height * .25, 120, 230);
        _inspection.IsVisible = shown;
        Reflow();
    }

    /// <summary>
    /// Arranges the atlas for the shape of the canvas it is drawn in, so the panel fills instead of leaving a band of empty
    /// canvas above and below the nodes. Runs when the canvas is first measured and whenever its shape changes.
    /// </summary>
    private void Reflow()
    {
        var aspect = _canvas.Bounds.Height / Math.Max(1, _canvas.Bounds.Width);

        if (_snapshot.Entities.Count == 0 || Math.Abs(aspect - _aspect) < .05) return;
        _aspect = aspect;
        ApplyVisibility();
        if (!_state.HasNexusViewport) _canvas.Fit();
    }

    /// <summary>The canvas shape the current arrangement was made for.</summary>
    private double _aspect;
    public void Update(Session? session, RuntimeEvent[] events, Action<string> select, string selected, bool live,
        IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? turns = null)
    {
        if (!NexusAdapter.SameProject(_session?.Project ?? "", session?.Project ?? "")) { _contextCancellation?.Cancel(); _context = null; }
        _session = session; _events = events; _select = select; _live = live; _turns = turns;
        Rebuild();
        if (selected != _external) { _external = selected; if (_selected.Length == 0 && selected.Length > 0) Select(selected); }
        _expanded?.Update(session, events, select, selected, live, turns);
    }
    private void Rebuild()
    {
        using var perfTiming = PerfDiagnostics.Time("nexus.rebuild");
        _snapshot = NexusAdapter.Build(_session, _events, _live, _selected, _turns, _context);
        if (!_snapshot.Entities.Any(n => n.Id == _selected)) { _selected = ""; _depth = 0; }
        _scope.Text = _session is { Project.Length: > 0 } session ? Path.GetFileName(Path.TrimEndingDirectorySeparator(session.Project)) + " · Recorded work + project knowledge" : "Recorded work · no project selected";
        _scope.MaxLines = 2; ToolTip.SetTip(_search, _scope.Text);
        if (_events.Any(e => e.Source == RuntimeEventSource.Synthetic)) _scope.Text += " · Includes synthetic demo evidence";
        _navigator.ItemsSource = _snapshot.Entities.Select(n => new NexusChoice(n.Id, n.Kind + " · " + n.Label)).ToArray();
        _legend.Children.Clear();
        foreach (var group in _snapshot.Entities.GroupBy(n => n.Kind))
        {
            var kind = group.Key;
            var entry = Kit.Button("", () => { _kind.SelectedItem = (_kind.SelectedItem as string) == kind.ToString() ? "All entities" : kind.ToString(); }, "link");
            entry.Content = Kit.Row(5, new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center,
                Fill = NexusCanvas.KindBrush(kind, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark) }, Kit.Text(kind + " " + group.Count(), "caption"));
            AutomationProperties.SetName(entry, $"Show only {kind} ({group.Count()})");
            entry.Margin = new Thickness(0, 0, 10, 0);
            _legend.Children.Add(entry);
        }
        ApplyVisibility(); Inspect(); SearchResults();
    }
    private HashSet<string>? VisibleIds()
    {
        HashSet<string>? visible = null;
        if (_depth > 0 && _selected.Length > 0)
        {
            visible = [_selected];
            for (var i = 0; i < _depth; i++)
            {
                var next = _snapshot.Relationships.Where(e => visible.Contains(e.From) || visible.Contains(e.To)).SelectMany(e => new[] { e.From, e.To }).ToArray();
                visible.UnionWith(next);
            }
        }
        if (_kind.SelectedIndex > 0 && Enum.TryParse<NexusKind>(_kind.SelectedItem as string, out var kind))
        {
            var typed = _snapshot.Entities.Where(n => n.Kind == kind || n.Id == _selected).Select(n => n.Id).ToHashSet();
            if (visible is null) visible = typed; else visible.IntersectWith(typed);
        }
        return visible;
    }
    private void ApplyVisibility()
    {
        var visible = VisibleIds();
        // A filter or a focused neighborhood asks for exactly those items, so nothing is folded then.
        var shown = visible is null ? NexusGrouping.Collapse(_snapshot, _expandedGroups, _selected) : _snapshot;
        _canvas.Live = _live;
        _canvas.Set(shown, _layout.Arrange(shown.Entities, _aspect <= 0 ? 1 : _aspect, shown.Relationships), visible, _snapshot.Entities); _canvas.Highlight(_selected); UpdateStatus();
    }
    /// <summary>A press by the person: selects and opens the inspector.</summary>
    private void Open(string id) { _state.InspectorClosed = false; Select(id); Adapt(); }
    private void UpdateStatus()
    {
        var visible = VisibleIds()?.Count ?? _snapshot.Entities.Count;
        var all = _snapshot.Entities.Count;
        _status.Text = all == 0 ? "" : visible == all ? $"{all} items" : $"{visible} of {all}";
        ToolTip.SetTip(_status, $"{_snapshot.Relationships.Count} links between them");
    }
    public void Fit() => _canvas.Fit();
    public void FocusNeighborhood() { if (SelectedEntity is null) return; _depth = 1; _kind.SelectedIndex = 0; ApplyVisibility(); Inspect(); }
    public void ShowAll() { _expandedGroups.Clear(); _depth = 0; _kind.SelectedIndex = 0; ApplyVisibility(); Inspect(); }
    public bool Find(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        var matches = Matches(query); if (matches.Length == 0) { _status.Text = "No matching entities"; return false; }
        var index = Array.FindIndex(matches, n => n.Id == _selected);
        _depth = 0; _kind.SelectedIndex = 0;
        Open(matches[(index + 1) % matches.Length].Id); return true;
    }
    private NexusEntity[] Matches(string query) => _snapshot.Entities.Where(n => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(term => (n.Label + " " + n.Kind + " " + n.State + " " + n.Resource).Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
    private void SearchResults()
    {
        _results.Children.Clear(); if (string.IsNullOrWhiteSpace(_search.Text)) return;
        var matches = Matches(_search.Text);
        _results.Children.Add(Kit.Text(matches.Length == 0 ? "No matches" : $"{matches.Length} matches · Enter cycles results", "caption"));
        foreach (var node in matches.Take(3)) _results.Children.Add(Kit.Button(node.Kind + " · " + node.Label, () => { _depth = 0; _kind.SelectedIndex = 0; Open(node.Id); }, "link"));
    }
    public bool Select(string id)
    {
        var node = _snapshot.Entities.FirstOrDefault(n => n.Id == id || (n.EventId.Length > 0 && n.EventId == id))
            ?? _snapshot.Entities.FirstOrDefault(n => n.EvidenceIds?.Contains(id) == true);
        if (node is null) { if (_selected.Length == 0) Inspect(); return false; }
        var changed = _selected != node.Id;
        var eventId = node.EvidenceIds?.Contains(id) == true ? id : node.EventId;
        _selected = node.Id; _state.Selected = eventId.Length > 0 ? eventId : node.Id;
        ApplyVisibility(); Inspect(); Adapt();
        if (changed && eventId.Length > 0) _select(eventId);
        if (changed) { _saveTimer.Stop(); _saveTimer.Start(); }
        return true;
    }
    private void Inspect()
    {
        _inspector.Children.Clear();
        if (SelectedEntity is not { } node)
        {
            _inspector.Children.Add(Kit.Text("Explore your workspace", "subtitle"));
            _inspector.Children.Add(Kit.Text("Select a symbol to reveal its evidence and connections. Shapes identify entities; arrows identify recorded relationships.", "small"));
            _inspector.Children.Add(Kit.Text("Circles · agents\nDiamonds · work\nHexagons · tools, MCP servers and programs\nTriangles · skills\nLenses · memory\nPentagons · outputs", "small"));
            _inspector.Children.Add(Kit.Selectable(_snapshot.Notice, "caption")); return;
        }
        _inspector.Children.Add(Kit.Wrap(Kit.Badge(node.Kind.ToString(), Tone.Info), Kit.Badge(node.State, node.Failed ? Tone.Danger : node.Active ? Tone.Accent : Tone.Neutral)));
        _inspector.Children.Add(Kit.Selectable(node.Label, "subtitle"));
        _inspector.Children.Add(Kit.Button("Close inspector", () => { _state.InspectorClosed = true; _selected = ""; _state.Selected = ""; _depth = 0; ApplyVisibility(); Inspect(); Adapt(); _save?.Invoke(); }, "link"));
        if (node.Uses.Length > 0) _inspector.Children.Add(Kit.Selectable("Uses · " + node.Uses.Replace(" · ", "\n"), "small"));
        if (node.Detail.Length > 0) _inspector.Children.Add(Kit.Selectable(node.Detail[..Math.Min(node.Detail.Length, 4000)], "small"));
        _inspector.Children.Add(new Expander { Header = "Provenance & scope", Content = Kit.Selectable(node.Provenance + "\n" + _snapshot.Notice, "caption") });
        if (node.EvidenceText.Length > 0) _inspector.Children.Add(new Expander { Header = $"Recorded events · {node.EvidenceIds?.Count ?? 0} (latest 12)",
            Content = Kit.Selectable(node.EvidenceText, "small") });
        if (node.Resource.Length > 0 && _open is not null)
            _inspector.Children.Add(Kit.Button("Open resource", () => _open(node.Resource), "subtle", Icons.File));
        _inspector.Children.Add(Kit.Button(_depth > 0 ? "Expand neighborhood" : "Focus neighborhood", () =>
        { _depth = Math.Min(4, _depth + 1); _kind.SelectedIndex = 0; ApplyVisibility(); Inspect(); }, "subtle", Icons.Graph));
        var connections = _snapshot.Relationships.Where(e => e.From == node.Id || e.To == node.Id).ToArray();
        _inspector.Children.Add(Kit.Text($"Connections · {connections.Length}", "subtitle"));
        foreach (var edge in connections.Take(60))
        {
            var other = _snapshot.Entities.First(n => n.Id == (edge.From == node.Id ? edge.To : edge.From));
            _inspector.Children.Add(Kit.Column(3,
                Kit.Text((edge.From == node.Id ? "OUT  " : "IN  ") + edge.Label + " · " + edge.Confidence, "caption"),
                Kit.Button(other.Label, () => Open(other.Id), "link"), Kit.Selectable(edge.Evidence, "caption")));
        }
        if (connections.Length > 60) _inspector.Children.Add(Kit.Text($"{connections.Length - 60} additional relationships in the atlas", "caption"));
    }
    private async Task LoadContext()
    {
        if (_loadContext is null) return;
        _contextCancellation?.Cancel(); _contextCancellation?.Dispose(); _contextCancellation = new();
        var token = _contextCancellation.Token; _status.Text = "Loading permission-checked project knowledge…";
        try { var context = await _loadContext(token); token.ThrowIfCancellationRequested(); _context = context; Rebuild(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { if (!token.IsCancellationRequested) _status.Text = "Project knowledge unavailable: " + ex.Message; }
    }
    public void RefreshContext() { _contextCancellation?.Cancel(); _context = null; Rebuild(); _expanded?.RefreshContext(); _ = LoadContext(); }
    private void Expand()
    {
        if (_expandedWindow is not null) { _expandedWindow.Activate(); return; }
        _expanded = new NexusGraphView(_session, _events, _select, _state.Selected, _live, _state, _save, _open, _turns, _loadContext, false);
        _expandedWindow = new Window { Title = "Nexus · T-Rex", Width = 1400, Height = 920, MinWidth = 420, MinHeight = 540, Content = _expanded };
        _expandedWindow.Closed += (_, _) => { _expanded?.CloseWorkspace(); _expanded = null; _expandedWindow = null; };
        if (TopLevel.GetTopLevel(this) is Window owner) _expandedWindow.Show(owner); else _expandedWindow.Show();
    }
    public void CloseWorkspace() { _contextCancellation?.Cancel(); _saveTimer.Stop(); _save?.Invoke(); _expandedWindow?.Close(); }
    private sealed record NexusChoice(string Id, string Label) { public override string ToString() => Label; }
}
