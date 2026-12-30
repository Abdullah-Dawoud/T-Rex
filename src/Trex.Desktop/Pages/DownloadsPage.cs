using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Downloads;
using Trex.Core.Integrations;
using Trex.Desktop.Ui;
using static Trex.Core.Downloads.DownloadManager;

namespace Trex.Desktop.Pages;

/// <summary>
/// Everything that is being fetched or installed, whoever started it: T-Rex, a tool's setup, or an agent through its own command. What runs
/// now stands first with its size, speed and time left; what ended follows by day.
/// </summary>
public sealed class DownloadsPage(MainWindow window) : AppPage(window)
{
    private enum Filter { All, Running, Finished, Attention }

    /// <summary>One line of the list: a file, a package with its files, or a tool's installation.</summary>
    private sealed record Entry(string Key, string Name, DateTimeOffset At, bool Active, bool Attention, string Layout, Func<Control> Build);

    private readonly StackPanel _items = Kit.Column(Kit.Space3);
    private readonly TextBlock _status = Kit.Text("", "small");
    private readonly Control _empty = Kit.EmptyState(Icons.Download, "Nothing downloaded yet",
        "Files your agents download, tools you install and updates appear here with their size, speed and time left.");
    // The empty page used to name a place to authorize a download and offer no way to get there.
    private readonly Button _emptyAction = Kit.Button("Open Updates", () => { }, "", Icons.Refresh);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly List<Action<Live>> _live = [];
    private readonly Dictionary<Filter, Button> _tabs = [];
    private readonly WrapPanel _tabRow = new();
    private readonly TextBlock _now = Tile(), _nowMore = TileNote(), _left = Tile(), _leftMore = TileNote(), _got = Tile(), _gotMore = TileNote(), _free = Tile(), _freeMore = TileNote();
    private readonly ProgressBar _disk = new() { Minimum = 0, Maximum = 1, Height = 4, MinWidth = 0, CornerRadius = new CornerRadius(2) };
    private readonly Button _clear = Kit.Button("Clear finished", () => { }, "subtle", Icons.Trash);
    private Control? _summary;
    private Filter _filter;
    private string? _layoutSignature;
    private bool _refreshPending;
    public override string Id => "downloads";
    public override string Title => "Downloads";
    public override string Icon => Icons.Download;
    public Task CurrentOperation { get; private set; } = Task.CompletedTask;

    /// <summary>One reading of everything the page shows, so each line does not ask for the whole list again.</summary>
    private sealed class Live(IReadOnlyList<DownloadSnapshot> downloads, IReadOnlyList<InstallJob> jobs)
    {
        public IReadOnlyList<DownloadSnapshot> Downloads { get; } = downloads;
        public IReadOnlyList<InstallJob> Jobs { get; } = jobs;
        private readonly Dictionary<string, DownloadSnapshot> _byId = downloads.ToDictionary(item => item.Id, StringComparer.Ordinal);
        public DownloadSnapshot? Get(string id) => _byId.GetValueOrDefault(id);
    }

    protected override Control Build()
    {
        AutomationProperties.SetName(_emptyAction, "Open Updates");
        _emptyAction.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyAction.Click += (_, _) => { Window.Navigate("settings"); Window.Page<SettingsPage>("settings").ShowSection("updates"); };
        _clear.Click += (_, _) => _ = ClearFinishedAsync();
        foreach (var filter in Enum.GetValues<Filter>())
        {
            var choice = filter;
            _tabs[filter] = Kit.Button(filter.ToString(), () => { _filter = choice; Refresh(); }, "tab");
            _tabRow.Children.Add(_tabs[filter]);
        }
        AutomationProperties.SetName(_disk, "Disk space used");
        var tiles = new ResponsiveTiles(TileCard(Icons.Download, "Now", _now, _nowMore), TileCard(Icons.History, "Time left", _left, _leftMore),
            TileCard(Icons.Check, "Downloaded", _got, _gotMore), TileCard(Icons.Computer, "Free space", _free, _freeMore, _disk));
        _summary = tiles;
        _status.IsVisible = false;
        var content = Kit.Column(Kit.Space4, Kit.PageHeader("Downloads", "What T-Rex and your agents are fetching and installing.", _clear),
            tiles, _tabRow, _status, _empty, _emptyAction, _items);
        ((Control)content.Children[0]).Margin = default;
        AutomationProperties.SetName(content, "Download manager");
        content.AttachedToVisualTree += (_, _) => { Workspace.Core.Downloads.Changed += Changed; Workspace.Core.Integrations.Jobs.Changed += Changed; Refresh(); };
        content.DetachedFromVisualTree += (_, _) => { Workspace.Core.Downloads.Changed -= Changed; Workspace.Core.Integrations.Jobs.Changed -= Changed; };
        return Kit.Page(content);
    }

    public override void OnShown() { Say(""); Refresh(); }

    private void Changed()
    {
        lock (_items) { if (_refreshPending) return; _refreshPending = true; }
        Dispatcher.UIThread.Post(() => { lock (_items) _refreshPending = false; Refresh(); }, DispatcherPriority.Background);
    }

    /// <summary>What an action could not do. It stays until the page is opened again or the next action.</summary>
    private void Say(string text) { _status.Text = text; _status.IsVisible = text.Length > 0; }

    public void Refresh()
    {
        var live = new Live(Workspace.Core.Downloads.GetAll(), Workspace.Core.Integrations.Jobs.All());
        var entries = Entries(live);
        Summarize(live, entries);
        var shown = entries.Where(entry => _filter switch
        {
            Filter.Running => entry.Active, Filter.Finished => !entry.Active && !entry.Attention, Filter.Attention => entry.Attention, _ => true,
        }).OrderByDescending(entry => entry.Active).ThenByDescending(entry => entry.At).ToArray();
        // An active line keeps its place while it moves; only what it is, not when it last moved, rebuilds the list.
        var signature = _filter + "\n" + DateTime.Today.ToString("d") + "\n" + string.Join("\n", shown.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Key + "|" + entry.Layout));
        if (signature != _layoutSignature)
        {
            _layoutSignature = signature;
            _live.Clear();
            _items.Children.Clear();
            string? section = null;
            StackPanel? rows = null;
            foreach (var entry in shown)
            {
                var heading = entry.Active ? "Now" : Day(entry.At);
                if (heading != section)
                {
                    section = heading;
                    var title = Kit.Text(heading, "small", "Text2Brush");
                    title.FontWeight = FontWeight.SemiBold;
                    title.Margin = new Thickness(2, _items.Children.Count == 0 ? 0 : Kit.Space2, 0, 0);
                    _items.Children.Add(title);
                    rows = null;
                }
                if (entry.Active) { _items.Children.Add(Kit.Card(entry.Build(), Kit.Space4)); continue; }
                if (rows is null)
                {
                    rows = Kit.Column(0);
                    var card = Kit.Card(rows, 0);
                    card.Padding = new Thickness(Kit.Space4, Kit.Space1);
                    _items.Children.Add(card);
                }
                else { var line = new Border { Height = 1 }; line.Res(Border.BackgroundProperty, "BorderBrush"); rows.Children.Add(line); }
                var view = entry.Build();
                view.Margin = new Thickness(0, Kit.Space3);
                rows.Children.Add(view);
            }
            if (shown.Length == 0 && entries.Count > 0) _items.Children.Add(Kit.Text(_filter switch
            {
                Filter.Running => "Nothing is downloading or installing now.", Filter.Attention => "Nothing needs your attention.", _ => "Nothing has finished yet.",
            }, "small"));
        }
        foreach (var update in _live) update(live);
    }

    private static string Day(DateTimeOffset at)
    {
        var day = at.ToLocalTime().Date;
        return day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : day.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- summary

    private static TextBlock Tile() { var text = Kit.Text("", "subtitle", "TextBrush"); text.TextWrapping = TextWrapping.NoWrap; return text; }
    private static TextBlock TileNote() { var text = Kit.Text("", "caption", "Text2Brush"); text.MaxLines = 2; return text; }

    private static Border TileCard(string icon, string label, TextBlock value, TextBlock note, Control? bar = null)
    {
        var name = Kit.Text(label, "caption", "Text2Brush");
        name.VerticalAlignment = VerticalAlignment.Center;
        return Kit.Card(Kit.Column(4, Kit.IconLabel(Kit.Icon(icon, 14), name, 6), value, bar, note), 14);
    }

    private void Summarize(Live live, IReadOnlyList<Entry> entries)
    {
        var active = entries.Count(entry => entry.Active);
        var attention = entries.Count(entry => entry.Attention);
        _empty.IsVisible = _emptyAction.IsVisible = entries.Count == 0;
        _summary!.IsVisible = _tabRow.IsVisible = entries.Count > 0;
        _clear.IsVisible = entries.Any(entry => !entry.Active);
        if (_filter == Filter.Attention && attention == 0) _filter = Filter.All;
        foreach (var (filter, tab) in _tabs)
        {
            var (name, count) = filter switch
            {
                Filter.Running => ("Running", active), Filter.Finished => ("Finished", entries.Count - active - attention),
                Filter.Attention => ("Needs attention", attention), _ => ("All", entries.Count),
            };
            ((TextBlock)tab.Content!).Text = $"{name} {count}";
            tab.IsVisible = filter != Filter.Attention || count > 0;
            tab.Classes.Set("active", _filter == filter);
        }
        var files = live.Downloads.Where(item => item.State == DownloadState.Downloading).ToArray();
        var speed = files.Sum(item => item.Speed ?? 0);
        _now.Text = active == 0 ? "Nothing running" : active + " running";
        _nowMore.Text = speed > 1024 ? DownloadText.Speed(speed) : active > 0 ? "Installing or preparing" : "New downloads show here";
        var known = files.Where(item => item.TotalBytes is > 0).ToArray();
        var remaining = known.Sum(item => Math.Max(0, item.TotalBytes!.Value - item.DownloadedBytes));
        _left.Text = files.Length == 0 ? "None" : known.Length < files.Length || speed <= 1024 ? "Not known yet" : Capital(DownloadText.Left(TimeSpan.FromSeconds(remaining / speed)).Replace(" left", ""));
        _leftMore.Text = files.Length == 0 ? "No file is on its way" : remaining > 0 ? DownloadText.Size(remaining) + " still to come" : "The size was not given";
        var arrived = live.Downloads.Where(item => item.State is DownloadState.Ready or DownloadState.Installed && item.DownloadedBytes > 0).ToArray();
        _got.Text = DownloadText.Size(arrived.Sum(item => item.DownloadedBytes));
        _gotMore.Text = arrived.Length == 1 ? "1 file in this list" : arrived.Length + " files in this list";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Workspace.Core.Platform.Paths.DataRoot))!);
            var free = drive.AvailableFreeSpace;
            _free.Text = DownloadText.Size(free);
            _disk.Value = drive.TotalSize > 0 ? 1 - free / (double)drive.TotalSize : 0;
            var tight = remaining > free;
            _freeMore.Text = tight ? $"Not enough: {DownloadText.Size(remaining - free)} more is needed" : $"of {DownloadText.Size(drive.TotalSize)} on {drive.Name.TrimEnd('\\')}";
            _freeMore.Res(TextBlock.ForegroundProperty, tight ? "DangerBrush" : "Text2Brush");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { _free.Text = "Not known"; _freeMore.Text = ""; }
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // ---------------------------------------------------------------- entries

    private List<Entry> Entries(Live live)
    {
        var entries = new List<Entry>();
        foreach (var job in live.Jobs)
            entries.Add(new("install:" + job.Id, job.Name, job.FinishedAt ?? job.StartedAt, job.Active, job.State == InstallJobState.Failed, job.State.ToString(), () => InstallView(job)));
        foreach (var group in live.Downloads.Where(item => item.Group is not null).GroupBy(item => item.Group!.Id))
        {
            var members = group.ToArray();
            var owner = members.FirstOrDefault(item => item.Group!.IsOwner) ?? members[0];
            var state = Aggregate(owner, members.Where(item => !item.Group!.IsOwner).ToArray());
            entries.Add(new("group:" + group.Key, owner.Group!.Title, members.Max(item => item.UpdatedAt), IsActive(state), state == DownloadState.Failed,
                string.Join("~", members.OrderBy(item => item.Id, StringComparer.Ordinal).Select(LayoutPart)), () => GroupView(members)));
        }
        foreach (var item in live.Downloads.Where(item => item.Group is null))
            entries.Add(new("item:" + item.Id, item.Name, item.UpdatedAt, IsActive(item.State), item.State == DownloadState.Failed, LayoutPart(item), () => ItemView(item)));
        return entries;
    }

    /// <summary>The one shape every line has: what it is, what for, how it stands, how far it is, what can be done, and the rest on request.</summary>
    private static Control Line(string icon, string name, string about, Control badge, Control? progress, TextBlock? numbers, IEnumerable<Control?> notes, Panel actions, Control? details, Action? remove = null)
    {
        var title = Kit.Text(name, "body", "TextBrush");
        title.FontWeight = FontWeight.SemiBold; title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, name);
        var purpose = Kit.Text(about, "small", "Text2Brush");
        purpose.MaxLines = 2; purpose.TextTrimming = TextTrimming.CharacterEllipsis;
        purpose.IsVisible = about.Length > 0;
        var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top, Child = Kit.Icon(icon, 18) };
        ((Control)tile.Child!).HorizontalAlignment = HorizontalAlignment.Center; ((Control)tile.Child!).VerticalAlignment = VerticalAlignment.Center;
        tile.Res(Border.BackgroundProperty, "Surface2Brush");
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        title.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(title); Grid.SetColumn(badge, 1); top.Children.Add(badge);
        if (remove is not null)
        {
            var button = Kit.IconButton(Icons.Close, "Remove from list", remove);
            Grid.SetColumn(button, 2); top.Children.Add(button);
        }
        var body = Kit.Column(6, top, purpose, progress, numbers);
        foreach (var note in notes) if (note is not null) body.Children.Add(note);
        if (actions.Children.Count > 0) { actions.Margin = new Thickness(0, 4, 0, -Kit.Space2); body.Children.Add(actions); }
        if (details is not null) body.Children.Add(details);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        line.Children.Add(tile); Grid.SetColumn(body, 1); line.Children.Add(body);
        return line;
    }

    /// <summary>Tool installations started from Tools (pip, npm, winget): live output while they run, the reason when they fail.</summary>
    private Control InstallView(InstallJob job)
    {
        var (label, tone) = job.State switch
        {
            InstallJobState.Installing => ("Installing…", Tone.Accent), InstallJobState.Succeeded => ("Installed", Tone.Success),
            InstallJobState.Failed => ("Failed", Tone.Danger), _ => ("Cancelled", Tone.Neutral),
        };
        var message = Kit.Text(job.Message, "small", job.State == InstallJobState.Failed ? "DangerBrush" : null);
        message.MaxLines = 3;
        var log = Kit.Selectable("", "caption");
        var output = Details("install:" + job.Id, "Output", Kit.Column(8, Kit.Text("Runs: " + job.Command, "caption", "Text2Brush"), log), job.State == InstallJobState.Failed);
        var actions = Kit.Wrap();
        if (job.Active) Add(actions, Kit.Button("Cancel", () => Workspace.Core.Integrations.CancelInstall(job.Id), "", Icons.Stop));
        if (!job.Active && job.State != InstallJobState.Succeeded && IntegrationCatalog.Get(job.Id) is { } entry)
            Add(actions, Kit.Button("Retry", () => _ = Workspace.Core.Integrations.InstallAsync(entry, null, CancellationToken.None), "primary"));
        _live.Add(live =>
        {
            if (live.Jobs.FirstOrDefault(item => item.Id == job.Id) is not { } latest) return;
            message.Text = latest.Message;
            var text = string.Join("\n", latest.Lines().TakeLast(30));
            if (log.Text != text) log.Text = text;
        });
        var view = Line(Icons.Tool, job.Name, "", Kit.Badge(label, tone, job.Active ? "" : null),
            job.Active ? Bar(job.Name, true) : null, null, [message], actions, output, job.Active ? null : () => Workspace.Core.Integrations.Jobs.Dismiss(job.Id));
        AutomationProperties.SetName(view, "Installation: " + job.Name + ", " + label);
        return view;
    }

    private Control GroupView(DownloadSnapshot[] members)
    {
        var owner = members.FirstOrDefault(item => item.Group?.IsOwner == true) ?? members[0];
        var group = owner.Group!;
        var children = members.Where(item => !item.Group!.IsOwner).ToArray();
        var state = Aggregate(owner, children);
        var active = IsActive(state);
        var actions = Kit.Wrap();
        if (members.Any(item => item.CanCancel)) Add(actions, Kit.Button("Cancel group", () => Workspace.Core.Downloads.CancelGroup(group.Id), "", Icons.Stop));
        if (children.Any(item => item.CanRetry)) Add(actions, Kit.Button("Retry failed files", () => RetryGroup(group.Id), "primary"));
        if (owner.IsExternal && !active)
        {
            var destination = group.Purpose is "Skill installation" or "Community skill import" ? "skills"
                : group.Purpose.Contains("Agent", StringComparison.OrdinalIgnoreCase) ? "agents" : "connections";
            Add(actions, Kit.Button(state is DownloadState.Failed or DownloadState.Cancelled ? "Open setup to retry" : "Manage installation", () => Window.Navigate(destination), "subtle"));
        }
        if (Workspace.Core.Downloads.CanRemoveDownloadedGroup(group.Id))
            Add(actions, Kit.Button("Delete these files…", () => _ = DeleteGroupFilesAsync(group.Id, group.Title), "danger"));
        var files = Kit.Column(Kit.Space3);
        if (owner.IsExternal) files.Children.Add(Facts(owner, null));
        foreach (var item in children)
        {
            var numbers = Kit.Text("", "caption", "Text2Brush");
            _live.Add(live => { if (live.Get(item.Id) is { } latest) numbers.Text = Label(latest.State) + " · " + Numbers(latest); });
            files.Children.Add(Facts(item, Kit.Column(2, Kit.Text(item.Name, "small", "TextBrush"), numbers)));
        }
        var bar = active || state is DownloadState.Paused ? Bar(group.Title) : null;
        var total = Kit.Text("", "small", "Text2Brush");
        _live.Add(live =>
        {
            var latest = live.Downloads.Where(item => item.Group?.Id == group.Id).ToArray();
            var parts = latest.Where(item => !item.Group!.IsOwner).ToArray();
            var bytes = parts.Sum(item => item.DownloadedBytes);
            var size = GroupTotal(group, parts);
            if (bar is not null) Move(bar, bytes, size);
            total.Text = GroupNumbers(bytes, size, parts, state, latest.Length == 0 ? owner.UpdatedAt : latest.Max(item => item.UpdatedAt));
        });
        return Line(Icons.Folder, group.Title, group.Purpose, StateBadge(state), bar, total, Notes(owner), actions,
            Details("group:" + group.Id, children.Length == 0 ? "Details" : $"{children.Length} file{(children.Length == 1 ? "" : "s")} and details", files), active ? null : () => _ = RemoveGroupHistoryAsync(group.Title, members));
    }

    private Control ItemView(DownloadSnapshot item)
    {
        var active = IsActive(item.State);
        var bar = active || item.State == DownloadState.Paused ? Bar(item.Name) : null;
        var about = AgentDownloads.Owns(item) ? $"{item.Publisher} · {item.Purpose}" : item.Purpose;
        var numbers = Kit.Text("", "small", "Text2Brush");
        _live.Add(live =>
        {
            if (live.Get(item.Id) is not { } latest) return;
            if (bar is not null) Move(bar, latest.DownloadedBytes, latest.TotalBytes);
            // What has ended needs one line, not two.
            numbers.Text = active ? Numbers(latest) : string.Join(" · ", new[] { about, Numbers(latest) }.Where(text => text.Length > 0));
        });
        return Line(AgentDownloads.Owns(item) ? Icons.Agent : Icons.File, item.Name, active ? about : "", StateBadge(item.State), bar, numbers, Notes(item), ItemActions(item),
            Details("item:" + item.Id, "Details", Facts(item, null)), active ? null : () => _ = RemoveHistoryAsync(item));
    }

    private static IEnumerable<Control?> Notes(DownloadSnapshot item) =>
    [
        string.IsNullOrWhiteSpace(item.Detail) ? null : Kit.Text(item.Detail, "small"),
        string.IsNullOrWhiteSpace(item.Error) ? null : Kit.Selectable(item.Error, "small", item.State == DownloadState.Failed ? "DangerBrush" : null),
    ];

    /// <summary>Where a file came from and went, in label and value pairs; a fact nobody gave is left out instead of printed as missing.</summary>
    private static Control Facts(DownloadSnapshot item, Control? heading)
    {
        var facts = Kit.Column(5);
        if (heading is not null) facts.Children.Add(heading);
        void Fact(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("84,*"), ColumnSpacing = 8 };
            row.Children.Add(Kit.Text(label, "caption", "Text2Brush"));
            var text = Kit.Selectable(value, "caption", "TextBrush");
            Grid.SetColumn(text, 1); row.Children.Add(text);
            facts.Children.Add(row);
        }
        Fact("From", AgentDownloads.HasAddress(item) ? item.Source : null);
        Fact("Saved in", item.Destination);
        Fact(AgentDownloads.Owns(item) ? "Agent" : "Publisher", item.Publisher);
        Fact("License", item.License ?? (AgentDownloads.Owns(item) ? null : "Not given. Read the publisher's terms before you share it."));
        Fact("Checked", item.ExpectedSha256 is { Length: > 0 } ? item.State is DownloadState.Ready or DownloadState.Installed ? "The file is exactly the published one (SHA-256)" : "Checked against the published file when it arrives" : null);
        if (item.RequiresOwnerAuthorization) Fact("To continue", "Open its setup again to review and approve it.");
        return facts;
    }

    private Expander Details(string key, string header, Control content, bool open = false)
    {
        var details = new Expander { Header = header, Content = content, IsExpanded = open || _expanded.Contains(key), HorizontalAlignment = HorizontalAlignment.Stretch };
        details.Expanded += (_, _) => _expanded.Add(key);
        details.Collapsed += (_, _) => _expanded.Remove(key);
        return details;
    }

    private static void Add(Panel actions, Control button) { button.Margin = new Thickness(0, 0, Kit.Space2, Kit.Space2); actions.Children.Add(button); }

    private Panel ItemActions(DownloadSnapshot item)
    {
        var actions = Kit.Wrap();
        if (item.CanResume) Add(actions, Kit.Button("Resume", () => Run(() => Workspace.Core.Downloads.ResumeAsync(item.Id, canContinue: () => Workspace.Settings.Permissions.Network)), "primary", Icons.Play));
        else if (item.CanRetry) Add(actions, Kit.Button("Retry", () => Run(() => Workspace.Core.Downloads.RetryAsync(item.Id, canContinue: () => Workspace.Settings.Permissions.Network)), "primary", Icons.Refresh));
        if (item.CanPause && !item.IsExternal) Add(actions, Kit.Button("Pause", () => Workspace.Core.Downloads.Pause(item.Id), "", Icons.Pause));
        if (item.CanCancel) Add(actions, Kit.Button("Cancel", () => Workspace.Core.Downloads.Cancel(item.Id), "", Icons.Stop));
        if (item.State == DownloadState.Ready && File.Exists(item.Destination))
            Add(actions, Kit.Button("Open folder", () => Workspace.Core.Platform.RevealInFileManager(item.Destination), "", Icons.Folder));
        if (item.CanRemoveDownloadedFile(Workspace.Core.Downloads))
            Add(actions, Kit.Button("Delete the file…", () => _ = DeleteDownloadedAsync(item), "danger"));
        return actions;
    }

    // ---------------------------------------------------------------- actions

    private async Task ClearFinishedAsync()
    {
        var ended = Workspace.Core.Downloads.GetAll().Where(item => !IsActive(item.State)).ToArray();
        var busy = Workspace.Core.Downloads.GetAll().Where(item => IsActive(item.State) && item.Group is not null).Select(item => item.Group!.Id).ToHashSet(StringComparer.Ordinal);
        if (!await Window.ConfirmAsync("Clear finished downloads?", "This clears the list only. The files stay where they are.", "Clear the list", "Cancel")) return;
        // The files of a package go before the package itself, which holds them together.
        foreach (var item in ended.Where(item => item.Group is null || !busy.Contains(item.Group.Id)).OrderBy(item => item.Group?.IsOwner == true)) Workspace.Core.Downloads.RemoveHistory(item.Id);
        foreach (var job in Workspace.Core.Integrations.Jobs.All().Where(job => !job.Active)) Workspace.Core.Integrations.Jobs.Dismiss(job.Id);
        Say("");
        Refresh();
    }

    private async Task DeleteDownloadedAsync(DownloadSnapshot item)
    {
        if (!await Window.ConfirmAsync("Delete the file?", $"This deletes this ready file from its recorded profile-owned location. The action cannot be undone. It does not remove installed or shared files.\n\n{item.Destination}", "Delete", "Cancel")) return;
        var removed = Workspace.Core.Downloads.RemoveDownloadedFile(item.Id);
        Refresh();
        Say(removed ? "" : "The file was kept: it is missing, shared, linked, or can no longer be deleted from here.");
    }

    private async Task RemoveHistoryAsync(DownloadSnapshot item)
    {
        if (!await Window.ConfirmAsync("Remove from the list?", "This removes the line only. The downloaded file stays in place.", "Remove", "Cancel")) return;
        Workspace.Core.Downloads.RemoveHistory(item.Id);
        Refresh();
    }

    private async Task RemoveGroupHistoryAsync(string title, DownloadSnapshot[] members)
    {
        if (!await Window.ConfirmAsync("Remove from the list?", $"This removes {title} and its files from the list. The files stay in place.", "Remove", "Cancel")) return;
        var removed = members.OrderBy(item => item.Group?.IsOwner == true).Count(item => Workspace.Core.Downloads.RemoveHistory(item.Id));
        Refresh();
        Say(removed == members.Length ? "" : "Some lines stayed because another download still uses their file.");
    }

    private async Task DeleteGroupFilesAsync(string groupId, string title)
    {
        var files = Workspace.Core.Downloads.GetAll().Where(item => item.Group is { IsOwner: false } group && group.Id == groupId).ToArray();
        if (!await Window.ConfirmAsync("Delete these files?", $"Delete {files.Length} ready files owned by {title}? Installed, shared, linked, and unowned files are protected. This action cannot be undone.", "Delete files", "Cancel")) return;
        var removed = Workspace.Core.Downloads.RemoveDownloadedGroup(groupId);
        Refresh();
        Say(removed ? "" : "Not every file could be deleted. Each file's line says how it stands.");
    }

    private void RetryGroup(string groupId)
    {
        if (!Workspace.Settings.Permissions.Network) { Say("Turn on network permission before retrying. The files you have stay here."); return; }
        try
        {
            var operations = Workspace.Core.Downloads.RetryGroup(groupId, () => Workspace.Settings.Permissions.Network);
            CurrentOperation = Observe(operations.Select(operation => operation.Completion));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { Say(ex.Message); }
    }

    private void Run(Func<DownloadOperation> start)
    {
        if (!Workspace.Settings.Permissions.Network) { Say("Turn on network permission before continuing a download. The files you have stay here."); return; }
        try { CurrentOperation = Observe([start().Completion]); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { Say(ex.Message); }
    }

    private async Task Observe(IEnumerable<Task> tasks)
    {
        Say("");
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Net.Http.HttpRequestException or TimeoutException) { Say("Download stopped: " + ex.Message); }
        finally { Refresh(); }
    }

    // ---------------------------------------------------------------- numbers and words

    private static ProgressBar Bar(string name, bool moving = false)
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, MinWidth = 0, CornerRadius = new CornerRadius(3), IsIndeterminate = moving, Margin = new Thickness(0, 4, 0, 0) };
        AutomationProperties.SetName(bar, name + " download progress");
        return bar;
    }

    private static void Move(ProgressBar bar, long bytes, long? total)
    {
        bar.IsIndeterminate = total is not > 0;
        bar.Value = total is > 0 ? Math.Clamp(bytes / (double)total.Value, 0, 1) : 0;
    }

    private static string LayoutPart(DownloadSnapshot item) => string.Join("|", item.Id, item.Group?.Id, item.Group?.Title,
        item.Group?.Purpose, item.Group?.IsOwner, item.Name, item.Purpose, item.State, item.Detail, item.Error, item.Destination,
        item.Source, item.Publisher, item.License, item.CanPause, item.CanCancel, item.CanRetry, item.CanResume,
        item.RequiresOwnerAuthorization, item.IsExternal, item.OwnsDownloadedFile, item.ProtectedByInstall);

    private static DownloadState Aggregate(DownloadSnapshot owner, DownloadSnapshot[] children)
    {
        var states = children.Select(item => item.State).Append(owner.State).ToArray();
        foreach (var stage in new[] { DownloadState.Downloading, DownloadState.Verifying, DownloadState.Activating, DownloadState.Installing, DownloadState.Queued })
            if (states.Contains(stage)) return stage;
        if (states.Contains(DownloadState.Failed)) return DownloadState.Failed;
        if (states.Contains(DownloadState.Paused)) return DownloadState.Paused;
        if (states.Contains(DownloadState.Cancelled)) return DownloadState.Cancelled;
        if (states.Contains(DownloadState.Installed)) return DownloadState.Installed;
        if (states.All(state => state == DownloadState.Removed)) return DownloadState.Removed;
        return DownloadState.Ready;
    }

    private static long? GroupTotal(DownloadGroup group, DownloadSnapshot[] children) => group.PlannedBytes ??
        (children.Length > 0 && children.All(item => item.TotalBytes is > 0) ? children.Sum(item => item.TotalBytes!.Value) : null);

    private static string GroupNumbers(long bytes, long? total, DownloadSnapshot[] children, DownloadState state, DateTimeOffset at)
    {
        if (!IsActive(state)) return Ended(state, bytes, total, at);
        if (children.Length == 0 && total is null) return "Setting up · size unknown";
        var speed = children.Where(item => item.State == DownloadState.Downloading).Sum(item => item.Speed ?? 0);
        return DownloadText.Progress(bytes, total, speed, total > bytes && speed > 1024 ? TimeSpan.FromSeconds((total.Value - bytes) / speed) : null);
    }

    private static string Numbers(DownloadSnapshot item) => IsActive(item.State)
        ? DownloadText.Progress(item.DownloadedBytes, item.TotalBytes, item.Speed, item.Eta)
        : Ended(item.State, item.DownloadedBytes, item.TotalBytes, item.UpdatedAt);

    /// <summary>What a line that has ended says: how much arrived and when, never a count of nothing out of unknown.</summary>
    private static string Ended(DownloadState state, long bytes, long? total, DateTimeOffset at)
    {
        var part = state is DownloadState.Paused or DownloadState.Cancelled or DownloadState.Failed && bytes > 0 && total > bytes;
        var size = bytes <= 0 ? "" : part && total is { } all ? $"{DownloadText.Size(bytes)} of {DownloadText.Size(all)} arrived" : DownloadText.Size(bytes);
        return string.Join(" · ", new[] { size, at.ToLocalTime().ToString("HH:mm") }.Where(text => text.Length > 0));
    }

    internal static string Size(long bytes) => DownloadText.Size(bytes);

    private static Border StateBadge(DownloadState state) => Kit.Badge(Label(state), ToneFor(state), IsActive(state) ? "" : null);
    private static string Label(DownloadState state) => state switch
    {
        DownloadState.Queued => "Waiting to start", DownloadState.Ready => "Downloaded", DownloadState.Removed => "File deleted", _ => state.ToString(),
    };
    private static Tone ToneFor(DownloadState state) => state switch
    {
        DownloadState.Queued or DownloadState.Downloading or DownloadState.Verifying or DownloadState.Installing or DownloadState.Activating => Tone.Accent,
        DownloadState.Ready or DownloadState.Installed => Tone.Success,
        DownloadState.Failed => Tone.Danger,
        DownloadState.Paused or DownloadState.Cancelled => Tone.Warning,
        _ => Tone.Neutral,
    };

    /// <summary>Four tiles in a row, two by two when the page is narrow, all of one height.</summary>
    private sealed class ResponsiveTiles : Panel
    {
        public ResponsiveTiles(params Control[] tiles) => Children.AddRange(tiles);
        private static int Columns(double width) => width >= 760 ? 4 : width >= 340 ? 2 : 1;
        private const double Gap = Kit.Space3;
        protected override Size MeasureOverride(Size available)
        {
            var columns = Columns(available.Width);
            var width = Math.Max(0, (available.Width - Gap * (columns - 1)) / columns);
            foreach (var tile in Children) tile.Measure(new Size(width, double.PositiveInfinity));
            var rows = Children.Chunk(columns).Select(row => row.Max(tile => tile.DesiredSize.Height)).ToArray();
            return new Size(available.Width, rows.Sum() + Gap * (rows.Length - 1));
        }
        protected override Size ArrangeOverride(Size final)
        {
            var columns = Columns(final.Width);
            var width = Math.Max(0, (final.Width - Gap * (columns - 1)) / columns);
            var top = 0d;
            foreach (var row in Children.Chunk(columns))
            {
                var height = row.Max(tile => tile.DesiredSize.Height);
                for (var at = 0; at < row.Length; at++) row[at].Arrange(new Rect(at * (width + Gap), top, width, height));
                top += height + Gap;
            }
            return final;
        }
    }
}

internal static class DownloadSnapshotActions
{
    public static bool CanRemoveDownloadedFile(this DownloadSnapshot item, DownloadManager manager) =>
        item.State == DownloadState.Ready && !item.IsExternal && manager.CanRemoveDownloadedFile(item.Id);
}
