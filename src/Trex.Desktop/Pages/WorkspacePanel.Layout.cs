using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Split view and detached views for the workspace panel. Split shows two different views at once, one above the other.
/// Detach moves one view into its own window; the docked slot keeps a placeholder, so the panel is never lost. Any number of
/// views can be detached at the same time, and closing a window brings its view back.
/// </summary>
public sealed partial class WorkspacePanel
{
    private sealed record Detached(Window Window, List<WorkspaceSurface> Surfaces, Control Placeholder);

    private readonly Dictionary<Control, Detached> _detached = new();
    private readonly ContentControl _host2 = new();
    private readonly Grid _body = new() { RowDefinitions = new RowDefinitions("*,0,0"), ClipToBounds = true };
    private readonly GridSplitter _rowSplitter = new() { Height = 5, ResizeDirection = GridResizeDirection.Rows, Background = Brushes.Transparent, IsVisible = false };
    private readonly Button _splitButton;
    private DockPanel? _pane2;
    private Button? _pane2Picker;
    private bool _split;
    private WorkspaceSurface _selected2 = WorkspaceSurface.Preview;

    public bool IsSplit => _split;
    public WorkspaceSurface SecondarySurface => _selected2;
    public int DetachedCount => _detached.Count;

    /// <summary>The panel body: the main view and, when split, a second view below a draggable divider.</summary>
    private Control BuildBody()
    {
        var picker = Kit.Button("Choose a view", () => { }, "subtle");
        picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        picker.MinHeight = 26; picker.Padding = new Thickness(8, 1);
        AutomationProperties.SetName(picker, "Choose the lower view");
        picker.Click += (_, _) => ShowSecondaryMenu(picker);
        _pane2Picker = picker;
        var close = Kit.IconButton(Icons.Close, "Close the lower view", () => SetSplit(false));
        close.MinHeight = 26; close.MinWidth = 26; close.Padding = new Thickness(4);
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(4, 2, 2, 0) };
        bar.Children.Add(picker); Grid.SetColumn(close, 1); bar.Children.Add(close);
        var pane = _pane2 = new DockPanel { IsVisible = false, ClipToBounds = true };
        DockPanel.SetDock(bar, Dock.Top);
        pane.Children.Add(bar); pane.Children.Add(_host2);
        _rowSplitter.Res(BackgroundProperty, "BorderBrush");
        Grid.SetRow(_rowSplitter, 1); Grid.SetRow(pane, 2);
        AutomationProperties.SetName(_rowSplitter, "Resize the split views");
        _body.Children.Add(_host); _body.Children.Add(_rowSplitter); _body.Children.Add(pane);
        return _body;
    }

    private IEnumerable<WorkspaceSurface> SecondaryChoices() =>
        _surfaces.Keys.Where(surface => !ReferenceEquals(_surfaces[surface], _surfaces[_selected])).OrderBy(surface => surface.ToString());

    private void ShowSecondaryMenu(Button anchor)
    {
        var menu = new ContextMenu();
        foreach (var surface in SecondaryChoices())
        {
            var captured = surface;
            var item = new MenuItem { Header = SurfaceName(surface) };
            item.Click += (_, _) => { _selected2 = captured; SyncSecondary(); };
            menu.Items.Add(item);
        }
        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    public void SetSplit(bool on)
    {
        if (_split == on) return;
        _split = on;
        if (!on) _host2.Content = null;
        SyncSecondary();
        _splitButton.Classes.Set("active", on);
        _workspace.Settings.AdditionalData ??= new();
        _workspace.Settings.AdditionalData["workspace_split"] = System.Text.Json.JsonSerializer.SerializeToElement(on ? _selected2.ToString() : "");
        _workspace.SaveSettings();
    }

    /// <summary>Opens the split with a chosen lower view (used by the graph and preview shortcuts).</summary>
    public void ShowSplit(WorkspaceSurface lower)
    {
        _selected2 = lower;
        if (_split) SyncSecondary(); else SetSplit(true);
    }

    /// <summary>Keeps the lower view valid: never the same control as the upper one, never a detached one, never in two places.</summary>
    private void SyncSecondary()
    {
        _rowSplitter.IsVisible = _split;
        if (_pane2 is not null) _pane2.IsVisible = _split;
        _body.RowDefinitions[1].Height = _split ? GridLength.Auto : new GridLength(0);
        _body.RowDefinitions[2].Height = _split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (_split && _body.RowDefinitions[0].Height != new GridLength(1, GridUnitType.Star)) _body.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        if (!_split) return;
        var main = _surfaces[_selected];
        if (!_surfaces.TryGetValue(_selected2, out var lower) || ReferenceEquals(lower, main))
        {
            var preferred = new[] { WorkspaceSurface.Preview, WorkspaceSurface.Graph, WorkspaceSurface.Changes, WorkspaceSurface.Files, WorkspaceSurface.Terminal, WorkspaceSurface.Activity };
            _selected2 = preferred.FirstOrDefault(surface => _surfaces.TryGetValue(surface, out var candidate) && !ReferenceEquals(candidate, main) && !_detached.ContainsKey(candidate), SecondaryChoices().FirstOrDefault());
            lower = _surfaces[_selected2];
        }
        if (_surfaces[_selected2] is RuntimeActivityView runtime) runtime.SetTab(_selected2.ToString());
        if (_selected2 == WorkspaceSurface.Files) BuildTree();
        if (_selected2 == WorkspaceSurface.Connections) BuildConnections();
        if (!ReferenceEquals(_host2.Content, lower)) _host2.Content = lower;
        if (_pane2Picker is not null)
        {
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
            content.Children.Add(Kit.Icon(SurfaceIcon(_selected2), 14));
            var name = Kit.Text(SurfaceName(_selected2), "small"); Grid.SetColumn(name, 1); content.Children.Add(name);
            var arrow = Kit.Icon(Icons.ChevronDown, 12); Grid.SetColumn(arrow, 2); content.Children.Add(arrow);
            _pane2Picker.Content = content;
        }
    }

    /// <summary>Moves the current view into its own window. The docked slot keeps a placeholder with a way back.</summary>
    public void DetachSelected() => Detach(_selected);

    public void Detach(WorkspaceSurface surface)
    {
        if (!_surfaces.TryGetValue(surface, out var control)) return;
        if (_detached.TryGetValue(control, out var existing)) { existing.Window.Activate(); return; }
        if (_detached.Values.Any(item => ReferenceEquals(item.Placeholder, control))) return;
        var users = _surfaces.Where(pair => ReferenceEquals(pair.Value, control)).Select(pair => pair.Key).ToList();
        if (ReferenceEquals(_host.Content, control)) _host.Content = null;
        if (ReferenceEquals(_host2.Content, control)) _host2.Content = null;
        var (label, heading) = DetachedLabels(users);
        var holder = new Border { Background = Brushes.Transparent };
        holder.Res(Border.BackgroundProperty, "SurfaceBrush");
        holder.Child = control;
        var window = new Window
        {
            Title = $"{Trex.Core.TrexInfo.DisplayName} · {label}", Width = 820, Height = 760, MinWidth = 360, MinHeight = 300, Icon = _window.Icon,
            Content = holder, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        Window? opened = window;
        var placeholder = new ContentControl
        {
            Content = Kit.EmptyState(Icons.External, heading, "It stays live there. Close that window to bring it back.",
                Kit.Row(6, Kit.Button("Bring back", () => opened?.Close(), "primary"), Kit.Button("Show window", () => opened?.Activate(), "subtle"))),
        };
        foreach (var user in users) _surfaces[user] = placeholder;
        _detached[control] = new Detached(window, users, placeholder);
        window.Closed += (_, _) => Reattach(control);
        window.Show(_window);
        if (ReferenceEquals(_host2.Content, null)) SyncSecondary();
        BuildStrip();
    }

    /// <summary>
    /// The window title and placeholder heading for a detached control. Several surfaces can
    /// share one control, and every one of them shows the placeholder, so all their names are used.
    /// </summary>
    internal static (string Title, string Heading) DetachedLabels(IReadOnlyList<WorkspaceSurface> surfaces)
    {
        var names = surfaces.Select(SurfaceName).Distinct().ToList();
        var label = names.Count switch
        {
            0 => "Workspace",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
        return (label, label + (names.Count > 1 ? " are in their own window" : " is in its own window"));
    }

    private void Reattach(Control control)
    {
        if (!_detached.Remove(control, out var info)) return;
        if (info.Window.Content is Border border) border.Child = null;
        foreach (var surface in info.Surfaces) _surfaces[surface] = control;
        if (ReferenceEquals(_host.Content, info.Placeholder)) _host.Content = null;
        if (ReferenceEquals(_host2.Content, info.Placeholder)) _host2.Content = null;
        SyncSecondary();
        BuildStrip();
    }

    /// <summary>Closes every detached view (the window is closing).</summary>
    public void CloseDetached()
    {
        foreach (var info in _detached.Values.ToArray()) info.Window.Close();
    }
}
