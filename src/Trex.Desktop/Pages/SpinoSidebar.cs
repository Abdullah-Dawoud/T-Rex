using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The left sidebar on the Spino side: a new chat, the voice chat, Spino's own chats (newest first, each titled by its first request),
/// and Spino's settings at the foot. Collapsed to the narrow rail, only the icons stay.
/// </summary>
public sealed class SpinoSidebar : DockPanel
{
    private readonly SpinoPage _page;
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly ScrollViewer _scroll;
    private readonly List<TextBlock> _labels = [];
    private readonly List<Button> _buttons = [];
    private readonly Button _settings, _newChat, _contacts, _routines, _tasks, _newFolder;
    private readonly Avalonia.Controls.Primitives.UniformGrid _pairs = new() { Columns = 2, ColumnSpacing = 4, RowSpacing = 2 };
    private readonly TextBlock _chatsTitle;
    private bool _rail;

    public SpinoSidebar(SpinoPage page)
    {
        _page = page;
        _newChat = Row(Icons.Plus, "New chat", "New Spino chat", page.NewChat);
        _contacts = Row(Icons.Person, "Contacts", "Contacts", () => _ = page.OpenContactsAsync());
        _routines = Row(Icons.Repeat, "Routines", "Routines", () => _ = page.OpenRoutinesAsync());
        _tasks = Row(Icons.Calendar, "Tasks", "Tasks", () => _ = page.OpenTasksAsync());
        _newFolder = Row(Icons.Folder, "New folder", "New folder", () => _ = page.NewFolderAsync());
        _settings = Row(Icons.Gear, "Settings", "Spino settings", () => page.ShowSection("Settings"));
        _chatsTitle = Kit.Text("Chats", "caption", "Text3Brush");
        _chatsTitle.Margin = new Thickness(9, 12, 0, 4);
        _scroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        // Two to a row, like T-Rex's side, so the chats get the room.
        _pairs.Children.AddRange([_contacts, _routines, _tasks, _newFolder]);
        var top = new StackPanel { Spacing = 2, Children = { _newChat, _pairs } };
        var bottom = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0), Children = { _settings } };
        SetDock(top, Dock.Top);
        SetDock(bottom, Dock.Bottom);
        Children.Add(top);
        Children.Add(bottom);
        Children.Add(_scroll);
        page.ChatsChanged += Refresh;
        page.SectionChanged += Mark;
        page.FolderRenamed += (from, to) => { if (_collapsed.Remove(from)) _collapsed.Add(to); };
        // A finger has no hover: once the list is touched, every folder keeps its options button on show.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_touched || e.Pointer.Type != PointerType.Touch) return;
            _touched = true;
            foreach (var reveal in _reveals) reveal();
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Refresh();
    }

    /// <summary>The chat titles listed, newest first, for tests.</summary>
    internal IReadOnlyList<string> Titles => _list.Children.OfType<Button>().Where(button => button.Tag is string)
        .Select(button => AutomationProperties.GetName(button) ?? "").ToList();

    public void SetRail(bool rail)
    {
        _rail = rail;
        foreach (var label in _labels) label.IsVisible = !rail;
        foreach (var button in _buttons)
        {
            button.HorizontalContentAlignment = rail ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            button.Padding = rail ? new Thickness(0, 5) : new Thickness(9, 5);
        }
        _pairs.Columns = rail ? 1 : 2;
        _chatsTitle.IsVisible = !rail;
        _scroll.IsVisible = !rail;
    }

    public void Refresh()
    {
        _list.Children.Clear();
        _reveals.Clear();
        IReadOnlyList<SpinoChat> chats;
        try { chats = _page.Chats.List(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { chats = []; }
        IReadOnlyList<SpinoProject> folders;
        try { folders = _page.Projects.List(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { folders = []; }
        _folders = folders;
        var current = _page.CurrentChatId;
        var byId = chats.ToDictionary(chat => chat.Id, StringComparer.Ordinal);
        var inFolder = folders.SelectMany(f => f.Chats).ToHashSet(StringComparer.Ordinal);

        // Folders first ("Applications" with its CV), each with its references and its chats. "New folder" stands with the buttons above.
        if (folders.Count > 0) _list.Children.Add(ChatRow.PeriodTitle("Folders", first: true));
        foreach (var folder in folders)
        {
            _list.Children.Add(FolderButton(folder));
            if (_collapsed.Contains(folder.Name)) continue;
            foreach (var reference in folder.References) _list.Children.Add(ReferenceRow(folder.Name, reference));
            foreach (var id in folder.Chats)
                if (byId.TryGetValue(id, out var chat)) _list.Children.Add(Indented(ChatButton(chat, saved: true)));
                else if (id == current) _list.Children.Add(Indented(ChatButton(new SpinoChat(current, "New chat", DateTimeOffset.Now), saved: false)));
        }

        var period = "";
        void Heading(DateTimeOffset when)
        {
            if (ChatRow.Period(when, DateTimeOffset.Now) is var heading && heading == period) return;
            _list.Children.Add(ChatRow.PeriodTitle(heading, first: _list.Children.Count == 0));
            period = heading;
        }
        if (chats.All(chat => chat.Id != current) && !inFolder.Contains(current))
        {
            Heading(DateTimeOffset.Now);
            _list.Children.Add(ChatButton(new SpinoChat(current, "New chat", DateTimeOffset.Now), saved: false));
        }
        foreach (var chat in chats.Where(chat => !inFolder.Contains(chat.Id)))
        {
            Heading(chat.Updated);
            _list.Children.Add(ChatButton(chat, saved: true));
        }
        if (chats.Count == 0)
        {
            var hint = Kit.Text("Your chats with Spino show here.", "small", "Text3Brush");
            hint.Margin = new Thickness(9, 6, 6, 0);
            hint.TextWrapping = TextWrapping.Wrap;
            _list.Children.Add(hint);
        }
        Mark();
    }

    private IReadOnlyList<SpinoProject> _folders = [];
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    /// <summary>The folder names listed, for tests.</summary>
    internal IReadOnlyList<string> FolderNames => _folders.Select(f => f.Name).ToList();

    private bool _touched;
    private readonly List<Action> _reveals = [];

    private Button FolderButton(SpinoProject folder)
    {
        var menu = new ContextMenu();
        Item(menu, "New chat in this folder", () => _page.NewChatIn(folder.Name));
        Item(menu, "Rename…", () => _ = _page.RenameFolderAsync(folder.Name));
        Item(menu, "Add files…", () => _ = _page.AddReferenceAsync(folder.Name, files: true));
        Item(menu, "Add a folder…", () => _ = _page.AddReferenceAsync(folder.Name, files: false));
        Item(menu, "Delete folder (chats stay)", () => _page.DeleteFolder(folder.Name));
        // The folder of the open chat is the selected one.
        var button = OptionsRow(Kit.Icon(Icons.Folder, 15), folder.Name, menu, "Options for folder " + folder.Name, selected: folder.Chats.Contains(_page.CurrentChatId));
        AutomationProperties.SetName(button, "Folder " + folder.Name);
        ToolTip.SetTip(button, folder.References.Count == 0 ? folder.Name + "\nNo references yet: drop your CV or documents here, or use •••" : folder.Name + "\n" + string.Join("\n", folder.References));
        button.Click += (_, _) =>
        {
            if (!_collapsed.Remove(folder.Name)) _collapsed.Add(folder.Name);
            Refresh();
            FolderRow(folder.Name)?.Focus();   // the list was drawn again: the keyboard stays on the folder
        };
        button.KeyDown += (_, e) => { if (e.Key == Key.F2) { e.Handled = true; _ = _page.RenameFolderAsync(folder.Name); } };
        DragDrop.SetAllowDrop(button, true);
        button.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        button.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            foreach (var path in (e.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath()).OfType<string>().ToList()) _page.AddReference(folder.Name, path);
            e.Handled = true;
        });
        return button;
    }

    private Button? FolderRow(string folder) => _list.Children.OfType<Button>().FirstOrDefault(row => AutomationProperties.GetName(row) == "Folder " + folder);

    private Button ReferenceRow(string folder, string path)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        if (name.Length == 0) name = path;
        var menu = new ContextMenu();
        Item(menu, "Open", () => _page.OpenReference(path));
        Item(menu, "Remove", () => _page.RemoveReference(folder, path));
        var row = OptionsRow(Kit.Icon(Path.HasExtension(path) ? Icons.File : Icons.Folder, 13, "Text3Brush"), name, menu, "Options for " + name);
        row.Margin = new Thickness(14, 0, 0, 0);
        row.MinHeight = 28;
        ToolTip.SetTip(row, path);
        AutomationProperties.SetName(row, "Reference " + name);
        row.Click += (_, _) => _page.OpenReference(path);
        return row;
    }

    private static void Item(ContextMenu menu, string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        menu.Items.Add(item);
    }

    /// <summary>
    /// A folder or a reference, laid out like a chat's row: an icon, the name on one line, and the ••• button at the right where a chat
    /// has its own. The button shows with the pointer or the keyboard on the row, and always when the row is selected or on touch.
    /// </summary>
    private Button OptionsRow(Control icon, string title, ContextMenu menu, string optionsName, bool selected = false)
    {
        var name = Kit.Text(title, "small");
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.VerticalAlignment = VerticalAlignment.Center;
        name.FlowDirection = RtlText.IsRtl(title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var more = new Button
        {
            Content = new TextBlock { Text = "•••", FontSize = 11, LetterSpacing = 1 }, Padding = new Thickness(6, 2), MinHeight = 24, MinWidth = 28,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        more.Classes.Add("subtle");
        AutomationProperties.SetName(more, optionsName);
        ToolTip.SetTip(more, "Options");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Children = { icon, name, more } };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(more, 2);
        var row = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 2, 2, 2), MinHeight = ChatRow.RowHeight, ContextMenu = menu,
        };
        row.Classes.Add("chatrow");
        void Reveal() => more.Opacity = selected || _touched || row.IsPointerOver || more.IsPointerOver || row.IsKeyboardFocusWithin || menu.IsOpen ? 1 : 0;
        row.PointerEntered += (_, _) => Reveal();
        row.PointerExited += (_, _) => Dispatcher.UIThread.Post(Reveal);
        row.GotFocus += (_, _) => Reveal();
        row.LostFocus += (_, _) => Dispatcher.UIThread.Post(Reveal);
        // Avalonia only opens a ContextMenu on the control it is attached to (the row), never on a child.
        // From the button it opens under the button, wherever the mouse is (it may be the keyboard); a right click opens it at the pointer.
        more.Click += (_, e) =>
        {
            e.Handled = true;
            menu.PlacementTarget = more;
            menu.Placement = PlacementMode.BottomEdgeAlignedRight;
            menu.Open(row);
        };
        menu.Closed += (_, _) => { menu.PlacementTarget = null; menu.Placement = PlacementMode.Pointer; Reveal(); };
        _reveals.Add(Reveal);
        Reveal();
        return row;
    }

    private static Button Indented(Button button)
    {
        button.Margin = new Thickness(14, 0, 0, 0);
        return button;
    }

    private void Mark()
    {
        var chat = _page.CurrentSection == "Chat";
        _settings.Classes.Set("active", _page.CurrentSection == "Settings");
        var current = _page.CurrentChatId;
        foreach (var button in _list.Children.OfType<Button>()) button.Classes.Set("active", chat && Equals(button.Tag, current));
        // A closed folder stands for the open chat inside it.
        if (_folders.FirstOrDefault(folder => folder.Chats.Contains(current)) is { } holder && _collapsed.Contains(holder.Name))
            FolderRow(holder.Name)?.Classes.Set("active", chat);
    }

    private Button ChatButton(SpinoChat chat, bool saved)
    {
        var menu = saved ? new ContextMenu() : null;
        if (menu is not null)
        {
            var move = new MenuItem { Header = "Move to folder" };
            foreach (var folder in _folders)
            {
                var into = new MenuItem { Header = folder.Name };
                into.Click += (_, _) => _page.MoveChat(chat.Id, folder.Name);
                move.Items.Add(into);
            }
            var newFolder = new MenuItem { Header = "New folder…" };
            newFolder.Click += (_, _) => { _page.OpenChat(chat.Id); _ = _page.NewFolderAsync(moveCurrent: true); };
            move.Items.Add(newFolder);
            if (_folders.Any(f => f.Chats.Contains(chat.Id)))
            {
                var outOf = new MenuItem { Header = "Out of the folder" };
                outOf.Click += (_, _) => _page.MoveChat(chat.Id, null);
                move.Items.Add(outOf);
            }
            menu.Items.Add(move);
            var delete = new MenuItem { Header = "Delete chat" };
            delete.Click += (_, _) => _page.DeleteChat(chat.Id);
            menu.Items.Add(delete);
        }
        var button = ChatRow.Create(chat.Title, saved ? ChatRow.Ago(chat.Updated) : "", menu);
        button.Tag = chat.Id;
        button.Click += (_, _) => _page.OpenChat(chat.Id);
        AutomationProperties.SetName(button, chat.Title);
        ToolTip.SetTip(button, chat.Title);
        return button;
    }

    private Button Row(string icon, string label, string name, Action action)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        _labels.Add(text);
        var button = new Button { Content = Kit.Row(label is "New chat" or "Settings" ? 12 : 8, Kit.Icon(icon, 18), text) };
        button.Classes.Add("nav");
        button.Click += (_, _) => action();
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, label);
        _buttons.Add(button);
        return button;
    }
}
