using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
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
    private readonly Button _settings, _newChat, _contacts, _routines, _tasks;
    private readonly TextBlock _chatsTitle;
    private bool _rail;

    public SpinoSidebar(SpinoPage page)
    {
        _page = page;
        _newChat = Row(Icons.Plus, "New chat", "New Spino chat", page.NewChat);
        _contacts = Row(Icons.Person, "Contacts", "Contacts", () => _ = page.OpenContactsAsync());
        _routines = Row(Icons.Repeat, "Routines", "Routines", () => _ = page.OpenRoutinesAsync());
        _tasks = Row(Icons.Calendar, "Tasks", "Tasks", () => _ = page.OpenTasksAsync());
        _settings = Row(Icons.Gear, "Settings", "Spino settings", () => page.ShowSection("Settings"));
        _chatsTitle = Kit.Text("Chats", "caption", "Text3Brush");
        _chatsTitle.Margin = new Thickness(9, 12, 0, 4);
        _scroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var line = new Border { Height = 1, Margin = new Thickness(6, 6) };
        line.Res(Border.BackgroundProperty, "BorderBrush");
        var top = new StackPanel { Spacing = 4, Children = { _newChat, line, _contacts, _routines, _tasks } };
        var bottom = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0), Children = { _settings } };
        SetDock(top, Dock.Top);
        SetDock(bottom, Dock.Bottom);
        Children.Add(top);
        Children.Add(bottom);
        Children.Add(_scroll);
        page.ChatsChanged += Refresh;
        page.SectionChanged += Mark;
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
        _chatsTitle.IsVisible = !rail;
        _scroll.IsVisible = !rail;
    }

    public void Refresh()
    {
        _list.Children.Clear();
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

        // Folders first ("Applications" with its CV), each with its references and its chats.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(9, 4, 0, 2) };
        head.Children.Add(Kit.Text("Folders", "caption", "Text3Brush"));
        var add = Kit.IconButton(Icons.Plus, "New folder", () => _ = _page.NewFolderAsync());
        add.Classes.Add("inline");
        head.Children[0].VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        _list.Children.Add(head);
        foreach (var folder in folders)
        {
            _list.Children.Add(FolderButton(folder));
            if (_collapsed.Contains(folder.Name)) continue;
            foreach (var reference in folder.References) _list.Children.Add(ReferenceRow(folder.Name, reference));
            foreach (var id in folder.Chats)
                if (byId.TryGetValue(id, out var chat)) _list.Children.Add(Indented(ChatButton(chat, saved: true)));
                else if (id == current) _list.Children.Add(Indented(ChatButton(new SpinoChat(current, "New chat", DateTimeOffset.Now), saved: false)));
        }

        var chatsTitle = Kit.Text("Chats", "caption", "Text3Brush");
        chatsTitle.Margin = new Thickness(9, 10, 0, 2);
        _list.Children.Add(chatsTitle);
        if (chats.All(chat => chat.Id != current) && !inFolder.Contains(current))
            _list.Children.Add(ChatButton(new SpinoChat(current, "New chat", DateTimeOffset.Now), saved: false));
        foreach (var chat in chats.Where(chat => !inFolder.Contains(chat.Id))) _list.Children.Add(ChatButton(chat, saved: true));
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

    private Button FolderButton(SpinoProject folder)
    {
        var label = new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button { Content = Kit.Row(8, Kit.Icon(Icons.Folder, 15), label), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 5) };
        button.Classes.Add("nav");
        AutomationProperties.SetName(button, "Folder " + folder.Name);
        ToolTip.SetTip(button, folder.References.Count == 0 ? folder.Name + " (no references yet: right-click to add your CV or documents)" : folder.Name + "\n" + string.Join("\n", folder.References));
        button.Click += (_, _) => { if (!_collapsed.Remove(folder.Name)) _collapsed.Add(folder.Name); Refresh(); };
        var menu = new ContextMenu();
        void Item(string header, Action click) { var item = new MenuItem { Header = header }; item.Click += (_, _) => click(); menu.Items.Add(item); }
        Item("New chat in this folder", () => _page.NewChatIn(folder.Name));
        Item("Add reference files…", () => _ = _page.AddReferenceAsync(folder.Name, files: true));
        Item("Add a reference folder…", () => _ = _page.AddReferenceAsync(folder.Name, files: false));
        Item("Delete folder (chats stay)", () => _page.DeleteFolder(folder.Name));
        button.ContextMenu = menu;
        return button;
    }

    private Control ReferenceRow(string folder, string path)
    {
        var name = Path.GetFileName(path.TrimEnd('/', '\\'));
        var text = Kit.Text("• " + (name.Length > 0 ? name : path), "small", "Text2Brush");
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        var row = new Border { Child = text, Padding = new Thickness(30, 2, 6, 2), Background = Brushes.Transparent };
        ToolTip.SetTip(row, path);
        AutomationProperties.SetName(row, "Reference " + name);
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = "Remove reference" };
        remove.Click += (_, _) => _page.RemoveReference(folder, path);
        menu.Items.Add(remove);
        row.ContextMenu = menu;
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
    }

    private Button ChatButton(SpinoChat chat, bool saved)
    {
        var title = new TextBlock { Text = chat.Title, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        title.FlowDirection = SpinoEngine.IsArabic(chat.Title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        title.HorizontalAlignment = HorizontalAlignment.Stretch;
        var button = new Button { Content = title, Tag = chat.Id, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 5) };
        button.Classes.Add("nav");
        button.Click += (_, _) => _page.OpenChat(chat.Id);
        AutomationProperties.SetName(button, chat.Title);
        ToolTip.SetTip(button, chat.Title);
        if (saved)
        {
            var menu = new ContextMenu();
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
            button.ContextMenu = menu;
        }
        return button;
    }

    private Button Row(string icon, string label, string name, Action action)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        _labels.Add(text);
        var button = new Button { Content = Kit.Row(12, Kit.Icon(icon, 18), text) };
        button.Classes.Add("nav");
        button.Click += (_, _) => action();
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, label);
        _buttons.Add(button);
        return button;
    }
}
