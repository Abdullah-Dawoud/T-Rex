using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

/// <summary>
/// Home's side list, like a chat app: New chat, the project, and recent
/// conversations (a follow-up joins its conversation). Click one to reopen it;
/// typing then continues it.
/// </summary>
public sealed class ConversationList : UserControl
{
    private readonly MainWindow _window;
    private readonly StackPanel _items = new() { Spacing = 2 };
    private readonly TextBox _search = new() { PlaceholderText = "Search chats", MinHeight = 28, Padding = new Thickness(8, 2), IsVisible = false };
    private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
    private const string PinKey = "pinned_sessions";

    public event Action? Picked;

    public ConversationList(MainWindow window)
    {
        _window = window;
        AutomationProperties.SetName(this, "Chats");
        AutomationProperties.SetName(_search, "Search chats");
        _search.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Refresh(); };
        var header = Kit.Column(6, _search);
        // The list can be longer than the sidebar, and "Show more" is not a pager: without a visible bar the only way to the rest was the mouse wheel.
        var scroll = new ScrollViewer
        {
            Content = _items, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Margin = new Thickness(0, 0, 0, 4);
        layout.Children.Add(header);
        layout.Children.Add(scroll);
        // Part of the always-open sidebar: no frame of its own.
        Content = layout;
        Workspace.SessionChanged += RefreshSoon;
        Workspace.ProjectChanged += () => Refresh();
        Refresh();
    }

    /// <summary>Shows the compact search box under the header, or hides it (and clears the filter).</summary>
    public void ToggleSearch()
    {
        _search.IsVisible = !_search.IsVisible;
        if (_search.IsVisible) Dispatcher.UIThread.Post(() => _search.Focus(), DispatcherPriority.Input);
        else _search.Text = "";
    }

    internal bool SearchVisible => _search.IsVisible;

    /// <summary>Starts a new conversation (the button sits beside Home in the navigation).</summary>
    // The sidebar's "+" goes through the window's one New request path, so it clears the project like the command and Ctrl+N do. It used to
    // open an empty chat that still carried the previous folder, chip and "Working in <project>" heading.
    public void NewChat() { _window.NewRequest(); Picked?.Invoke(); }

    private Workspace Workspace => _window.Workspace;

    private bool _pending;
    private string _signature = "";
    private int _generation;

    private void RefreshSoon()
    {
        if (_pending) return;
        _pending = true;
        // Streaming raises SessionChanged constantly; one rebuild a second is plenty for a list.
        Avalonia.Threading.DispatcherTimer.RunOnce(() => { _pending = false; Refresh(); }, TimeSpan.FromMilliseconds(900));
    }

    /// <summary>
    /// Reads the session index off the UI thread and rebuilds the rows only when something that shows in them changed
    /// (a title, a time, the running or open chat, a pin, a folder state, the search text).
    /// </summary>
    public void Refresh(bool force = false) => _ = RefreshAsync(force);

    /// <summary>For tests: one refresh, awaited, so a test needn't guess how long reading the index takes.</summary>
    internal Task RefreshNowAsync() => RefreshAsync(force: true);

    private async Task RefreshAsync(bool force)
    {
        var generation = ++_generation;
        var all = await Task.Run(() => Workspace.Core.Sessions.List(null)).ConfigureAwait(true);
        if (generation != _generation) return; // a newer refresh is already on its way
        var running = Workspace.RunningSessionIds;
        var signature = string.Join('|', _search.Text, Workspace.Session?.Id, Workspace.Project?.Path, string.Join(',', running.Order()), "u:" + string.Join(',', Workspace.UnreadSessionIds.Order()),
            string.Join(',', Pinned().Order()), string.Join(',', _collapsed.Order()), string.Join(',', _showAll.Order()))
            + "#" + string.Join(';', all.Select(item => item.Id + item.UpdatedAt.Ticks + item.Title + item.Status));
        if (!force && signature == _signature) return;
        _signature = signature;
        Rebuild(all);
    }

    /// <summary>Chats whose threads are shown under them. Closed by default: the arrow opens them.</summary>
    private readonly HashSet<string> _threadsOpen = new(StringComparer.Ordinal);

    private void Rebuild(IReadOnlyList<SessionSummary> all)
    {
        using var perfTiming = PerfDiagnostics.Time("conversations.refresh");
        PerfDiagnostics.Mark("conversations.refresh");
        _items.Children.Clear();
        // A conversation is shown by its latest turn; turns continued by a later one are folded into it.
        var continued = all.Select(item => item.ContinuedFrom).Where(id => id.Length > 0).ToHashSet();
        var query = (_search.Text ?? "").Trim();
        // A thread is listed under the chat it was opened from, never as a chat of its own.
        var heads = all.Where(item => !continued.Contains(item.Id) && !SessionThreads.IsThread(item))
            .Where(item => query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(item.Project.TrimEnd('/', '\\')).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (heads.Count == 0) { _items.Children.Add(Kit.Text(query.Length > 0 ? "No chat matches." : "No chats yet.", "small")); return; }
        var pinned = Pinned();
        var pins = heads.Where(item => pinned.Contains(item.Id)).ToList();
        if (pins.Count > 0) AddFolder("Pinned", Icons.Star, pins, all, "*pinned");
        // One collapsible folder per project; the open project comes first and chats without a project sit under "Chats".
        var currentPath = Workspace.Project?.Path ?? "";
        foreach (var group in heads.Where(item => !pinned.Contains(item.Id))
                     .GroupBy(item => item.Projectless || item.Project.Length == 0 ? "" : Path.GetFullPath(item.Project).TrimEnd('/', '\\'), StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(group => group.Key.Length > 0 && IsFolderPinned(group.Key))
                     .ThenByDescending(group => group.Key.Length > 0 && SessionStore.SamePath(group.Key, currentPath))
                     .ThenByDescending(group => group.Max(item => item.UpdatedAt)))
        {
            var name = group.Key.Length == 0 ? "Chats" : FolderAlias(group.Key) ?? Kit.ProjectName(Path.GetFileName(group.Key));
            // Newest first, by the same time the row prints: the rows used to arrive in whatever order the index was read, so a row reading
            // "1 h ago" could sit under one reading "2 h ago".
            AddFolder(name, group.Key.Length == 0 ? Icons.Send : Icons.Folder,
                group.OrderByDescending(item => item.UpdatedAt).Take(40).ToList(), all, group.Key.Length == 0 ? "*chats" : group.Key);
        }
    }

    private void AddFolder(string name, string icon, List<SessionSummary> chats, IReadOnlyList<SessionSummary> all, string key)
    {
        var searching = !string.IsNullOrWhiteSpace(_search.Text);
        var open = searching || !_collapsed.Contains(key);
        var chevron = Kit.Icon(Icons.ChevronDown, 12, "Text3Brush");
        chevron.RenderTransform = new RotateTransform(open ? 0 : -90);
        var count = Kit.Text(chats.Count.ToString(), "caption");
        var title = Kit.Text(name, "small"); title.FontWeight = FontWeight.SemiBold; title.TextTrimming = TextTrimming.CharacterEllipsis; title.TextWrapping = TextWrapping.NoWrap;
        var isFolder = !key.StartsWith('*');
        var pinnedFolder = isFolder && IsFolderPinned(key);
        // Icon and title flush left; the count, the actions and the expand chevron sit on the right.
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        var glyph = Kit.Icon(pinnedFolder ? Icons.Star : icon, 14, pinnedFolder ? "AccentBrush" : "Text3Brush"); row.Children.Add(glyph);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(title, 1); row.Children.Add(title);
        Grid.SetColumn(count, 2); row.Children.Add(count);
        Grid.SetColumn(chevron, 4); row.Children.Add(chevron);
        var folder = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6) };
        folder.Classes.Add("subtle");
        if (isFolder)
        {
            // Pin, rename and remove, from the "..." button (shown on hover or keyboard focus) or the right-click menu.
            var actions = new Button { Content = new TextBlock { Text = "•••", FontSize = 11, LetterSpacing = 1 }, Padding = new Thickness(6, 2), MinHeight = 24, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
            actions.Classes.Add("subtle");
            AutomationProperties.SetName(actions, "More actions for folder " + name);
            ToolTip.SetTip(actions, "Pin, rename or remove this folder");
            Grid.SetColumn(actions, 3); row.Children.Add(actions);
            var menu = new ContextMenu();
            MenuItem Item(string text, Action action) { var item = new MenuItem { Header = text }; item.Click += (_, _) => action(); return item; }
            menu.Items.Add(Item(pinnedFolder ? "Unpin folder" : "Pin folder", () => ToggleFolderPin(key)));
            menu.Items.Add(Item("Rename folder...", () => _ = RenameFolderAsync(key, name)));
            menu.Items.Add(Item("Remove folder...", () => _ = RemoveFolderAsync(key, name, all)));
            folder.ContextMenu = menu;
            void Reveal() => actions.Opacity = folder.IsPointerOver || actions.IsKeyboardFocusWithin || actions.IsPointerOver ? 1 : 0;
            folder.PointerEntered += (_, _) => Reveal();
            folder.PointerExited += (_, _) => Dispatcher.UIThread.Post(Reveal);
            actions.GotFocus += (_, _) => Reveal();
            actions.LostFocus += (_, _) => Reveal();
            actions.Click += (_, e) => { e.Handled = true; menu.Open(folder); };
            menu.Closed += (_, _) => Reveal();
        }
        ToolTip.SetTip(folder, key.StartsWith('*') ? name : Trex.Core.Runtime.Redactor.ForReading(key));
        AutomationProperties.SetName(folder, $"{name} folder, {chats.Count} chat{(chats.Count == 1 ? "" : "s")}, {(open ? "expanded" : "collapsed")}");
        folder.Click += (_, _) => { if (!_collapsed.Remove(key)) _collapsed.Add(key); Refresh(true); };
        _items.Children.Add(folder);
        if (!open) return;
        var inner = Kit.Column(2);
        inner.Margin = new Thickness(4, 0, 0, 4);
        // Four recent chats per folder; "Show more..." reveals the rest. A search shows every match.
        var showAll = searching || _showAll.Contains(key);
        var byId = all.ToDictionary(item => item.Id, StringComparer.Ordinal);
        foreach (var head in showAll ? chats : chats.Take(RecentChatsShown))
        {
            var threads = SessionThreads.HeadsOf(SessionThreads.RootId(head.Id, byId), all);
            var headRow = Row(head, all);
            if (threads.Count == 0) { inner.Children.Add(headRow); continue; }
            // A chat with threads gets an arrow: closed, only the chat shows; open, its threads sit under it. The thread on screen keeps its chat open.
            var shownId = Workspace.Session?.Id ?? "";
            var threadOpen = _threadsOpen.Contains(head.Id) || searching || threads.Any(thread => thread.Id == shownId);
            var arrow = Kit.Icon(Icons.ChevronDown, 12, "Text3Brush");
            arrow.RenderTransform = new RotateTransform(threadOpen ? 0 : -90);
            var toggle = new Button { Content = Kit.Row(4, arrow, Kit.Text(threads.Count.ToString(), "caption")), Padding = new Thickness(6, 2), MinHeight = 24, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 6) };
            toggle.Classes.Add("subtle");
            AutomationProperties.SetName(toggle, $"{(threadOpen ? "Hide" : "Show")} {threads.Count} thread{(threads.Count == 1 ? "" : "s")} of {head.Title}");
            ToolTip.SetTip(toggle, threadOpen ? "Hide threads" : "Show threads");
            var headId = head.Id;
            toggle.Click += (_, e) => { e.Handled = true; if (!_threadsOpen.Remove(headId)) _threadsOpen.Add(headId); Refresh(true); };
            inner.Children.Add(new Grid { Children = { headRow, toggle } });
            if (!threadOpen) continue;
            foreach (var thread in threads)
            {
                var threadRow = Row(thread, all);
                threadRow.Margin = new Thickness(14, 0, 0, 0);
                inner.Children.Add(threadRow);
            }
        }
        if (!searching && chats.Count > RecentChatsShown)
        {
            var more = new Button { Content = Kit.Text(showAll ? "Show less" : "Show more...", "caption"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4) };
            more.Classes.Add("subtle");
            AutomationProperties.SetName(more, showAll ? $"Show fewer chats in {name}" : $"Show {chats.Count - RecentChatsShown} more chats in {name}");
            more.Click += (_, _) => { if (!_showAll.Remove(key)) _showAll.Add(key); Refresh(true); };
            inner.Children.Add(more);
        }
        _items.Children.Add(inner);
    }

    // ---- folders: pin, display name and removal. The pin list and the names are saved with the app settings (AdditionalData).
    private const string FolderPinKey = "pinned_folders", FolderAliasKey = "folder_aliases";

    private List<string> FolderPins()
    {
        var result = new List<string>();
        if (Workspace.Settings.AdditionalData?.TryGetValue(FolderPinKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) if (item.ValueKind == System.Text.Json.JsonValueKind.String && item.GetString() is { Length: > 0 } path) result.Add(path);
        return result;
    }

    private bool IsFolderPinned(string path) => FolderPins().Any(pin => SessionStore.SamePath(pin, path));

    private Dictionary<string, string> FolderAliases()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Workspace.Settings.AdditionalData?.TryGetValue(FolderAliasKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Object)
            foreach (var item in value.EnumerateObject()) if (item.Value.ValueKind == System.Text.Json.JsonValueKind.String && item.Value.GetString() is { Length: > 0 } alias) result[item.Name] = alias;
        return result;
    }

    private string? FolderAlias(string path) => FolderAliases().FirstOrDefault(pair => SessionStore.SamePath(pair.Key, path)) is { Value: { Length: > 0 } alias } ? alias : null;

    private void ToggleFolderPin(string path)
    {
        var pins = FolderPins();
        if (pins.RemoveAll(pin => SessionStore.SamePath(pin, path)) == 0) pins.Add(path);
        Workspace.Settings.AdditionalData ??= new();
        Workspace.Settings.AdditionalData[FolderPinKey] = System.Text.Json.JsonSerializer.SerializeToElement(pins.Take(100).ToArray());
        Workspace.SaveSettings();
        Refresh(true);
    }

    private async Task RenameFolderAsync(string path, string current)
    {
        var box = new TextBox { Text = current, MinWidth = 320, PlaceholderText = Path.GetFileName(path) };
        AutomationProperties.SetName(box, "Folder name");
        var note = Kit.Text("Only the name shown in this list changes. The folder on disk keeps its name. Leave it empty to use the folder's own name.", "caption");
        note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        if (await _window.Dialogs.ShowAsync("Rename folder", Kit.Column(8, box, note), ["Rename", "Cancel"], 0, 1) != 0) return;
        var name = (box.Text ?? "").Trim();
        var aliases = FolderAliases();
        foreach (var key in aliases.Keys.Where(key => SessionStore.SamePath(key, path)).ToList()) aliases.Remove(key);
        if (name.Length > 0 && name != Path.GetFileName(path)) aliases[path] = name.Length > 80 ? name[..80] : name;
        Workspace.Settings.AdditionalData ??= new();
        Workspace.Settings.AdditionalData[FolderAliasKey] = System.Text.Json.JsonSerializer.SerializeToElement(aliases);
        Workspace.SaveSettings();
        Refresh(true);
    }

    private async Task RemoveFolderAsync(string path, string name, IReadOnlyList<SessionSummary> all)
    {
        var turns = all.Where(item => !item.Projectless && SessionStore.SamePath(item.Project, path)).ToList();
        if (turns.Any(turn => Workspace.RunningSessionIds.Contains(turn.Id))) { _window.Toast("A chat is working here", "Stop it before removing this folder.", ToastKind.Info); return; }
        var detail = $"\"{name}\" and its {turns.Count} recorded turn{(turns.Count == 1 ? "" : "s")} are removed from T-Rex on this computer. The folder and its files on disk are not touched. This cannot be undone.";
        if (!await _window.ConfirmAsync("Remove folder from T-Rex?", detail, "Remove", "Cancel")) return;
        if (!await DeleteChainAsync(turns)) return;
        var settings = Workspace.Settings;
        settings.RecentProjects.RemoveAll(item => SessionStore.SamePath(item, path));
        if (settings.AdditionalData is { } extra)
        {
            extra[FolderPinKey] = System.Text.Json.JsonSerializer.SerializeToElement(FolderPins().Where(pin => !SessionStore.SamePath(pin, path)).ToArray());
            extra[FolderAliasKey] = System.Text.Json.JsonSerializer.SerializeToElement(FolderAliases().Where(pair => !SessionStore.SamePath(pair.Key, path)).ToDictionary(pair => pair.Key, pair => pair.Value));
        }
        Workspace.SaveSettings();
        Refresh(true);
    }

    internal const int RecentChatsShown = 4;
    private readonly HashSet<string> _showAll = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> Pinned()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (Workspace.Settings.AdditionalData?.TryGetValue(PinKey, out var value) == true && value.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) if (item.ValueKind == System.Text.Json.JsonValueKind.String && item.GetString() is { Length: > 0 } id) result.Add(id);
        return result;
    }

    private void TogglePin(string id)
    {
        var pinned = Pinned();
        if (!pinned.Remove(id)) pinned.Add(id);
        Workspace.Settings.AdditionalData ??= new();
        Workspace.Settings.AdditionalData[PinKey] = System.Text.Json.JsonSerializer.SerializeToElement(pinned.Take(200).ToArray());
        Workspace.SaveSettings();
        Refresh();
    }

    /// <summary>The turns of one conversation, latest first. The list shows the first turn's title and folds the later turns into one row.</summary>
    internal static List<SessionSummary> ChainOf(SessionSummary head, IReadOnlyList<SessionSummary> all)
    {
        var chain = new List<SessionSummary> { head };
        var id = head.ContinuedFrom;
        while (id.Length > 0 && chain.Count < 200 && all.FirstOrDefault(item => item.Id == id) is { } earlier) { chain.Add(earlier); id = earlier.ContinuedFrom; }
        return chain;
    }

    private async Task RenameAsync(SessionSummary head, IReadOnlyList<SessionSummary> chain, string currentTitle)
    {
        var box = new TextBox { Text = currentTitle, MinWidth = 320 };
        AutomationProperties.SetName(box, "Chat name");
        if (await _window.Dialogs.ShowAsync("Rename chat", box, ["Rename", "Cancel"], 0, 1) != 0) return;
        var name = (box.Text ?? "").Trim();
        if (name.Length == 0 || name == currentTitle) return;
        name = name.Length > 120 ? name[..120] : name;
        // Every turn carries the new name (the row shows the first turn's title, search matches the latest turn's), and the chat on screen keeps it too.
        var failed = 0;
        foreach (var turn in chain)
        {
            if (Workspace.Core.Sessions.Load(turn.Id) is not { } session) { failed++; continue; }
            session.Title = name;
            if (!Workspace.Core.Sessions.Save(session)) failed++;
        }
        Workspace.RenameOpenConversation(chain.Select(turn => turn.Id), name);
        if (failed > 0) _window.Toast("Rename was not fully saved", "Check free storage and history-folder access, then try again.", ToastKind.Error);
        Refresh(true);
    }

    private async Task DeleteAsync(SessionSummary head, IReadOnlyList<SessionSummary> chain, string title)
    {
        if (chain.Any(turn => Workspace.RunningSessionIds.Contains(turn.Id))) { _window.Toast("This chat is working", "Stop it before deleting this chat.", ToastKind.Info); return; }
        if (!await _window.ConfirmAsync("Delete chat?", $"\"{title}\" and its recorded work are removed from this computer ({chain.Count} turn{(chain.Count == 1 ? "" : "s")}). Files the agents wrote stay where they are. This cannot be undone.", "Delete", "Cancel")) return;
        await DeleteChainAsync(chain);
    }

    /// <summary>Removes every turn of the conversations from storage, clears the chat on screen when it is one of them, and redraws the list at once.</summary>
    private async Task<bool> DeleteChainAsync(IEnumerable<SessionSummary> turns)
    {
        var ids = turns.Select(turn => turn.Id).ToList();
        var deleted = new List<string>();
        try
        {
            // History deletes wait for another T-Rex process that is updating the index: off the UI thread.
            foreach (var id in ids) { await Workspace.Core.Sessions.DeleteAsync(id); deleted.Add(id); }
            return true;
        }
        catch (IOException ex)
        {
            _window.Toast("Not deleted", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error);
            return false;
        }
        finally
        {
            Workspace.ForgetDeletedConversations(deleted);
            Refresh(true);
        }
    }

    private Control Row(SessionSummary head, IReadOnlyList<SessionSummary> all)
    {
        var turns = 1;
        var id = head.ContinuedFrom;
        var root = head;
        while (id.Length > 0 && turns < 50 && all.FirstOrDefault(item => item.Id == id) is { } earlier) { turns++; root = earlier; id = earlier.ContinuedFrom; }
        // The row describes the whole chain by its newest turn: the head is the newest session in it (nothing continues it), so its words and its
        // time are what the person is looking for. Titling the row with the root's request made a revision look like the chat that started hours earlier.
        var title = Kit.Text(head.Title, "small");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        // Each title starts where its language starts. Forced left to right, a long Arabic title lost its beginning and kept its end.
        title.HorizontalAlignment = HorizontalAlignment.Stretch;
        title.FlowDirection = RtlText.IsRtl(head.Title) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        title.TextWrapping = TextWrapping.NoWrap;
        title.Res(TextBlock.ForegroundProperty, "TextBrush");
        // A summary read back from a file that recorded no updated_at carries the default, which printed a row with no time at all. The created time
        // is recorded, so the row says that rather than nothing; a file written without an updated_at is still a write-path fault to find.
        var when = head.UpdatedAt > head.CreatedAt ? head.UpdatedAt : head.CreatedAt;
        var meta = Kit.Text($"{Kit.Ago(when)}{(turns > 1 ? $" · {turns} turns" : "")}", "caption");
        meta.HorizontalAlignment = HorizontalAlignment.Left;
        meta.TextAlignment = TextAlignment.Left;
        var current = Workspace.Session is { } session && (session.Id == head.Id || Workspace.Thread.Any(turn => turn.Id == head.Id));
        // One indicator only: a pulsing blue dot while this conversation is working. No status glyphs.
        var running = Workspace.RunningSessionIds.Contains(head.Id);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        var text = Kit.Column(1, title, meta);
        text.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(text);
        // Blue while working in the background, green once it finished there and has not been opened since. Opening the chat clears the green dot.
        var unread = !running && Workspace.UnreadSessionIds.Contains(head.Id);
        // A parked run keeps its question, so the row it left says so instead of looking like ordinary work in the background.
        var waiting = Workspace.WaitingSessionIds.Contains(head.Id);
        if (waiting)
        {
            meta.Text = $"{Kit.Ago(when)}{(turns > 1 ? $" · {turns} turns" : "")} · waiting for your answer";
            meta.Foreground = new SolidColorBrush(Color.Parse("#D6A34A"));
        }
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.Parse(unread ? "#3FB950" : waiting ? "#D6A34A" : "#4C9AFF")), IsVisible = running || unread || waiting, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        AutomationProperties.SetName(dot, waiting ? "Waiting for your answer" : unread ? "Finished, not opened yet" : "Running");
        ToolTip.SetTip(dot, waiting ? "This chat is waiting for your answer. Open it to answer and carry on." : unread ? "Finished. Open the chat to read the answer." : "Running");
        if (running) Pulse(dot);
        Grid.SetColumn(dot, 1);
        grid.Children.Add(dot);
        var more = new Button { Content = new TextBlock { Text = "•••", FontSize = 11, LetterSpacing = 1 }, Padding = new Thickness(6, 2), MinHeight = 24, MinWidth = 28, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
        more.Classes.Add("subtle");
        AutomationProperties.SetName(more, "More actions for " + head.Title);
        ToolTip.SetTip(more, "Pin, rename or delete");
        Grid.SetColumn(more, 2);
        grid.Children.Add(more);
        var button = new Button { Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 9, 6, 9), MinHeight = 46 };
        button.Classes.Add("subtle");
        if (current) button.Classes.Add("active");
        // The actions button shows on hover or keyboard focus (and stays while its menu is open).
        void Reveal() => more.Opacity = button.IsPointerOver || more.IsKeyboardFocusWithin || more.IsPointerOver ? 1 : 0;
        button.PointerEntered += (_, _) => Reveal();
        button.PointerExited += (_, _) => Dispatcher.UIThread.Post(Reveal);
        more.GotFocus += (_, _) => Reveal();
        more.LostFocus += (_, _) => Reveal();
        ToolTip.SetTip(button, $"{head.Title}\n{SessionStatusText.Label(head.Status, head.ProductionReady, head.ReviewStatus, head.EndedByDenial)} · {ModeName(head.Mode)}");
        AutomationProperties.SetName(button, $"{head.Title}, {Kit.Ago(head.UpdatedAt)}, {SessionStatusText.Label(head.Status, head.ProductionReady, head.ReviewStatus, head.EndedByDenial)}");
        var menu = new ContextMenu();
        MenuItem Item(string text, Action action) { var item = new MenuItem { Header = text }; item.Click += (_, _) => action(); return item; }
        var isPinned = Pinned().Contains(head.Id);
        menu.Items.Add(Item(isPinned ? "Unpin" : "Pin to top", () => TogglePin(head.Id)));
        menu.Items.Add(Item("Rename...", () => _ = RenameAsync(head, ChainOf(head, all), head.Title)));
        menu.Items.Add(Item("Delete...", () => _ = DeleteAsync(head, ChainOf(head, all), head.Title)));
        button.ContextMenu = menu;
        more.Click += (_, e) => { e.Handled = true; menu.Open(button); };  // Avalonia only opens a ContextMenu on the control it is attached to (button), never on a child.
        menu.Closed += (_, _) => Reveal();
        button.Click += (_, _) =>
        {
            // A click that opens nothing has to say so. Both of the early returns below used to be silent, and a row that only highlights
            // reads as broken: this is the main way a person gets back to their own work.
            if (Workspace.Core.Sessions.Load(head.Id) is not { } loaded)
            {
                _window.Toast("This chat could not be opened", "Its saved file could not be read. It is left on disk and still listed; check free storage and history-folder access, then restart T-Rex.", ToastKind.Error);
                return;
            }
            // A running chat stays running in the background when another one opens. A chat of a different project opens in that project's own
            // window so this window's run is never disturbed, and the row says where it went.
            if (Workspace.IsRunning && !loaded.Projectless && !SessionStore.SamePath(loaded.Project, Workspace.Project?.Path ?? "") && Directory.Exists(loaded.Project))
            {
                App.OpenProjectWindow(loaded.Project);
                _window.Toast("Opened in its own window", "A chat is working in this window, so \"" + head.Title + "\" opens in the window for "
                    + Path.GetFileName(loaded.Project.TrimEnd('/', '\\')) + ".", ToastKind.Info);
                return;
            }
            if (loaded.Projectless) Workspace.ClearProject();
            else if (!SessionStore.SamePath(loaded.Project, Workspace.Project?.Path ?? "") && Directory.Exists(loaded.Project)) Workspace.OpenProject(loaded.Project);
            // A thread is a chat inside its chat: it opens here, in the main chat, like any other row. Nothing opens beside it.
            Workspace.ShowSession(loaded);
            _window.Navigate("home");
            Picked?.Invoke();
        };
        return button;
    }

    /// <summary>
    /// A slow fade in and out on the running dot. An opacity transition driven by one timer: Avalonia refuses to run an endless
    /// keyframe animation with RunAsync ("Looping animations must not use the Run method"), which failed on every running chat.
    /// The timer stops when the dot leaves the screen.
    /// </summary>
    private static void Pulse(Border dot)
    {
        dot.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(550) }];
        var timer = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(550), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => dot.Opacity = dot.Opacity > 0.7 ? 0.35 : 1.0);
        dot.AttachedToVisualTree += (_, _) => timer.Start();
        dot.DetachedFromVisualTree += (_, _) => timer.Stop();
        if (TopLevel.GetTopLevel(dot) is not null) timer.Start();
    }

    public static string ModeName(string mode) => mode switch { "chat" => "Chat", "ask" => "Ask", "plan" => "Plan", "build" => "Build", _ => "Request" };

    public static string ModeIcon(string mode) => mode switch { "chat" => Icons.Send, "ask" => Icons.Question, "plan" => Icons.Graph, _ => Icons.Tool };
}
