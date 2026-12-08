using Trex.Core.Downloads;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using static Trex.Core.Downloads.DownloadManager;

namespace Trex.Desktop.Pages;

/// <summary>Profile-owned downloads, grouped only by explicit parent job/package identity.</summary>
public sealed class DownloadsPage(MainWindow window) : AppPage(window)
{
    private readonly StackPanel _items = Kit.Column(12);
    private readonly StackPanel _installs = Kit.Column(12);
    private string _installSignature = "";
    private readonly Dictionary<string, Action> _installLive = new(StringComparer.Ordinal);
    private readonly TextBlock _status = Kit.Text("", "small");
    // The empty page used to name a place to authorize a download and offer no way to get there.
    private readonly Button _emptyAction = Kit.Button("Open Updates", () => { }, "primary", Icons.Download);
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action> _liveUpdates = new(StringComparer.Ordinal);
    private string? _layoutSignature;
    private bool _refreshPending;
    public override string Id => "downloads";
    public override string Title => "Downloads";
    public override string Icon => Icons.Download;
    public Task CurrentOperation { get; private set; } = Task.CompletedTask;

    protected override Control Build()
    {
        AutomationProperties.SetName(_emptyAction, "Open Updates");
        _emptyAction.Click += (_, _) => { Window.Navigate("settings"); Window.Page<SettingsPage>("settings").ShowSection("updates"); };
        var content = Kit.Column(16, Kit.Text("Downloads", "title"),
            _status, _emptyAction, _installs, _items);
        AutomationProperties.SetName(content, "Download manager");
        content.AttachedToVisualTree += (_, _) => { Workspace.Core.Downloads.Changed += Changed; Workspace.Core.Integrations.Jobs.Changed += Changed; Refresh(); };
        content.DetachedFromVisualTree += (_, _) => { Workspace.Core.Downloads.Changed -= Changed; Workspace.Core.Integrations.Jobs.Changed -= Changed; };
        return new ScrollViewer { Content = content, Padding = new Avalonia.Thickness(24) };
    }

    public override void OnShown() => Refresh();
    private void Changed()
    {
        lock (_items) { if (_refreshPending) return; _refreshPending = true; }
        Dispatcher.UIThread.Post(() => { lock (_items) _refreshPending = false; Refresh(); }, DispatcherPriority.Background);
    }

    public void Refresh()
    {
        var downloads = Workspace.Core.Downloads.GetAll();
        var jobs = Workspace.Core.Integrations.Jobs.All();
        RefreshInstalls(jobs);
        var empty = downloads.Count == 0 && jobs.Count == 0;
        _emptyAction.IsVisible = empty;
        _status.Text = empty ? "No downloads yet. Downloads you authorize in setup or updates appear here." :
            $"{downloads.Count(item => IsActive(item.State)) + jobs.Count(job => job.Active)} active · {downloads.Count + jobs.Count} recorded";
        var signature = string.Join("\n", downloads.OrderBy(item => item.Id, StringComparer.Ordinal).Select(LayoutPart));
        if (signature == _layoutSignature)
        {
            foreach (var update in _liveUpdates.Values) update();
            return;
        }
        _layoutSignature = signature;
        _liveUpdates.Clear();
        _items.Children.Clear();
        foreach (var group in downloads.Where(item => item.Group is not null).GroupBy(item => item.Group!.Id))
            _items.Children.Add(GroupCard(group.ToArray()));
        foreach (var item in downloads.Where(item => item.Group is null))
            _items.Children.Add(ItemCard(item));
    }

    /// <summary>Tool installations started from Tools (pip, npm, winget): live output while they run, the reason when they fail.</summary>
    private void RefreshInstalls(IReadOnlyList<Trex.Core.Integrations.InstallJob> jobs)
    {
        var signature = string.Join("|", jobs.Select(job => job.Id + ":" + job.State));
        if (signature == _installSignature)
        {
            foreach (var update in _installLive.Values) update();
            return;
        }
        _installSignature = signature;
        _installLive.Clear();
        _installs.Children.Clear();
        if (jobs.Count > 0) _installs.Children.Add(Kit.Text("Tool installations", "subtitle"));
        foreach (var job in jobs) _installs.Children.Add(InstallCard(job));
    }

    private Control InstallCard(Trex.Core.Integrations.InstallJob job)
    {
        var tone = job.State switch { Trex.Core.Integrations.InstallJobState.Succeeded => Tone.Success, Trex.Core.Integrations.InstallJobState.Failed => Tone.Danger,
            Trex.Core.Integrations.InstallJobState.Cancelled => Tone.Neutral, _ => Tone.Accent };
        var label = job.State switch { Trex.Core.Integrations.InstallJobState.Installing => "Installing…", Trex.Core.Integrations.InstallJobState.Succeeded => "Installed",
            Trex.Core.Integrations.InstallJobState.Failed => "Failed", _ => "Cancelled" };
        var message = Kit.Text(job.Message, "small", job.State == Trex.Core.Integrations.InstallJobState.Failed ? "DangerBrush" : null);
        message.TextWrapping = Avalonia.Media.TextWrapping.Wrap; message.MaxLines = 3;
        var log = Kit.Selectable(string.Join("\n", job.Lines().TakeLast(30)), "caption");
        log.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var logHost = new Expander { Header = "Output", Content = log, IsExpanded = _expanded.Contains("install:" + job.Id) || job.State == Trex.Core.Integrations.InstallJobState.Failed };
        TrackExpansion(logHost, "install:" + job.Id);
        var actions = Kit.Wrap();
        actions.ItemSpacing = 8;
        if (job.Active) actions.Children.Add(Kit.Button("Cancel", () => Workspace.Core.Integrations.CancelInstall(job.Id), "subtle", Icons.Stop));
        else
        {
            if (Trex.Core.Integrations.IntegrationCatalog.Get(job.Id) is { } entry && job.State != Trex.Core.Integrations.InstallJobState.Succeeded)
                actions.Children.Add(Kit.Button("Retry", () => _ = Workspace.Core.Integrations.InstallAsync(entry, null, CancellationToken.None), "primary"));
            actions.Children.Add(Kit.Button("Remove from list", () => Workspace.Core.Integrations.Jobs.Dismiss(job.Id), "subtle"));
        }
        _installLive["install:" + job.Id] = () =>
        {
            var latest = Workspace.Core.Integrations.Jobs.Get(job.Id);
            if (latest is null) return;
            message.Text = latest.Message;
            log.Text = string.Join("\n", latest.Lines().TakeLast(30));
        };
        var title = Kit.Row(8, job.Active ? new BusySpinner(16) : null, Kit.Text(job.Name, "subtitle"), Kit.Badge(label, tone));
        title.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        var card = Kit.Card(Kit.Column(8, title, Kit.Text("Runs: " + job.Command, "caption", "Text2Brush"),
            job.Active ? new ProgressBar { IsIndeterminate = true, Height = 5 } : null, message, logHost, actions), 16);
        AutomationProperties.SetName(card, "Installation: " + job.Name + ", " + label);
        return card;
    }

    private Control GroupCard(DownloadSnapshot[] members)
    {
        var owner = members.FirstOrDefault(item => item.Group?.IsOwner == true) ?? members[0];
        var group = owner.Group!;
        var children = members.Where(item => !item.Group!.IsOwner).ToArray();
        var state = Aggregate(owner, children);
        var bytes = children.Sum(item => item.DownloadedBytes);
        var total = GroupTotal(group, children);
        var progress = Progress(group.Title, bytes, total, IsActive(state), state is DownloadState.Ready or DownloadState.Installed);
        var actions = Kit.Wrap();
        if (members.Any(item => item.CanCancel)) actions.Children.Add(Kit.Button("Cancel group", () => Workspace.Core.Downloads.CancelGroup(group.Id), "subtle"));
        if (children.Any(item => item.CanRetry)) actions.Children.Add(Kit.Button("Retry failed files", () => RetryGroup(group.Id), "primary"));
        if (owner.IsExternal && !IsActive(state))
        {
            var destination = group.Purpose is "Skill installation" or "Community skill import" ? "skills"
                : group.Purpose.Contains("Agent", StringComparison.OrdinalIgnoreCase) ? "agents" : "connections";
            actions.Children.Add(Kit.Button(state is DownloadState.Failed or DownloadState.Cancelled ? "Open setup to retry" : "Manage installation",
                () => Window.Navigate(destination), "subtle"));
        }
        if (Workspace.Core.Downloads.CanRemoveDownloadedGroup(group.Id))
            actions.Children.Add(Kit.Button("Delete these files…", () => _ = DeleteGroupFilesAsync(group.Id, group.Title), "danger"));
        if (members.All(item => !IsActive(item.State)))
            actions.Children.Add(Kit.Button("Remove from history", () => _ = RemoveGroupHistoryAsync(group.Title, members), "subtle"));
        var fileRows = Kit.Column(8);
        if (owner.IsExternal) fileRows.Children.Add(DetailRow(owner));
        foreach (var item in children) fileRows.Children.Add(DetailRow(item));
        if (fileRows.Children.Count == 0) fileRows.Children.Add(Kit.Text("No separate files were recorded for this install.", "caption"));
        var details = new Expander { Header = children.Length == 0 ? "Package details · source and location" : $"{children.Length} file{(children.Length == 1 ? "" : "s")} · source, location and license", Content = fileRows,
            IsExpanded = _expanded.Contains("group:" + group.Id) };
        TrackExpansion(details, "group:" + group.Id);
        var stateBadge = Kit.Badge(Label(state), ToneFor(state));
        var metricsText = Kit.Text(GroupMetrics(bytes, total, children, owner), "caption");
        _liveUpdates["group:" + group.Id] = () =>
        {
            var latest = Workspace.Core.Downloads.GetAll().Where(item => item.Group?.Id == group.Id).ToArray();
            var latestChildren = latest.Where(item => !item.Group!.IsOwner).ToArray();
            if (latest.Length == 0) return;
            var latestTotal = GroupTotal(group, latestChildren);
            var latestOwner = latest.FirstOrDefault(item => item.Group!.IsOwner) ?? latest[0];
            var latestState = Aggregate(latestOwner, latestChildren);
            UpdateProgress(progress, latestChildren.Sum(item => item.DownloadedBytes), latestTotal,
                IsActive(latestState), latestState is DownloadState.Ready or DownloadState.Installed);
            metricsText.Text = GroupMetrics(latestChildren.Sum(item => item.DownloadedBytes), latestTotal, latestChildren, latestOwner);
        };
        return Kit.Card(Kit.Column(8, Kit.Text(group.Title, "subtitle"), Kit.Text(group.Purpose, "small"),
            stateBadge, progress, metricsText,
            string.IsNullOrWhiteSpace(owner.Detail) ? null : Kit.Text(owner.Detail, "small"),
            string.IsNullOrWhiteSpace(owner.Error) ? null : Kit.Selectable(owner.Error, "small"), actions, details), 16);
    }

    private Control ItemCard(DownloadSnapshot item)
    {
        var progress = Progress(item.Name, item.DownloadedBytes, item.TotalBytes, IsActive(item.State), item.State is DownloadState.Ready or DownloadState.Installed);
        var metrics = Kit.Text(Metrics(item), "caption");
        var stateBadge = Kit.Badge(Label(item.Status), ToneFor(item.Status));
        var actions = ItemActions(item);
        var details = new Expander { Header = "Source, location and license", Content = DetailRow(item, showActions: false), IsExpanded = _expanded.Contains("item:" + item.Id) };
        TrackExpansion(details, "item:" + item.Id);
        _liveUpdates["item:" + item.Id] = () =>
        {
            var latest = Workspace.Core.Downloads.GetAll().FirstOrDefault(current => current.Id == item.Id);
            if (latest is null) return;
            UpdateProgress(progress, latest.DownloadedBytes, latest.TotalBytes, IsActive(latest.State), latest.State is DownloadState.Ready or DownloadState.Installed);
            metrics.Text = Metrics(latest);
        };
        return Kit.Card(Kit.Column(8, Kit.Text(item.Name, "subtitle"), Kit.Text(item.Purpose, "small"),
            stateBadge, progress, metrics,
            string.IsNullOrWhiteSpace(item.Detail) ? null : Kit.Text(item.Detail, "small"),
            string.IsNullOrWhiteSpace(item.Error) ? null : Kit.Selectable(item.Error, "small"), actions, details), 16);
    }

    private Control DetailRow(DownloadSnapshot item, bool showActions = true)
    {
        var progress = Progress(item.Name, item.DownloadedBytes, item.TotalBytes, IsActive(item.State), item.State is DownloadState.Ready or DownloadState.Installed);
        var metrics = Kit.Text(Metrics(item), "caption");
        _liveUpdates["file:" + item.Id] = () =>
        {
            var latest = Workspace.Core.Downloads.GetAll().FirstOrDefault(current => current.Id == item.Id);
            if (latest is null) return;
            UpdateProgress(progress, latest.DownloadedBytes, latest.TotalBytes, IsActive(latest.State), latest.State is DownloadState.Ready or DownloadState.Installed);
            metrics.Text = Metrics(latest);
        };
        var actions = Kit.Wrap();
        if (showActions && item.State == DownloadState.Ready && File.Exists(item.Destination))
            actions.Children.Add(Kit.Button("Open location", () => Workspace.Core.Platform.RevealInFileManager(item.Destination), "subtle", Icons.External));
        if (showActions && item.CanRemoveDownloadedFile(Workspace.Core.Downloads))
            actions.Children.Add(Kit.Button("Delete the file…", () => _ = DeleteDownloadedAsync(item), "danger"));
        if (showActions && !IsActive(item.State))
            actions.Children.Add(Kit.Button("Remove from history…", () => _ = RemoveHistoryAsync(item), "subtle"));
        return Kit.Card(Kit.Column(6, Kit.Text(item.Name + " · " + Label(item.State), "small"),
            progress, metrics,
            string.IsNullOrWhiteSpace(item.Detail) ? null : Kit.Text(item.Detail, "caption"),
            string.IsNullOrWhiteSpace(item.Error) ? null : Kit.Selectable(item.Error, "small"),
            Kit.Selectable("Source: " + item.Source, "small"), Kit.Selectable("Saved in: " + item.Destination, "small"),
            Kit.Text("Publisher: " + item.Publisher, "small"),
            Kit.Text("License: " + (string.IsNullOrWhiteSpace(item.License) ? "Not supplied; review publisher terms before redistribution." : item.License), "small"),
            Kit.Text("Integrity: " + item.Integrity, "small"),
            Kit.Text(item.RequiresOwnerAuthorization ? "Reopen original setup to review approval before continuing." : item.Resumable ? "Verified resume is available." : "Retry may restart this incomplete item.", "caption"), actions), 10);
    }

    private Panel ItemActions(DownloadSnapshot item)
    {
        var actions = Kit.Wrap();
        if (item.CanPause) actions.Children.Add(Kit.Button("Pause", () => Workspace.Core.Downloads.Pause(item.Id), "subtle"));
        if (item.CanResume) actions.Children.Add(Kit.Button("Resume", () => Run(() => Workspace.Core.Downloads.ResumeAsync(item.Id, canContinue: () => Workspace.Settings.Permissions.Network)), "primary"));
        if (item.CanCancel) actions.Children.Add(Kit.Button("Cancel", () => Workspace.Core.Downloads.Cancel(item.Id), "subtle"));
        if (item.CanRetry && !item.CanResume) actions.Children.Add(Kit.Button("Retry", () => Run(() => Workspace.Core.Downloads.RetryAsync(item.Id, canContinue: () => Workspace.Settings.Permissions.Network)), "subtle"));
        if (item.State == DownloadState.Ready && File.Exists(item.Destination))
            actions.Children.Add(Kit.Button("Open location", () => Workspace.Core.Platform.RevealInFileManager(item.Destination), "subtle", Icons.External));
        if (item.CanRemoveDownloadedFile(Workspace.Core.Downloads))
            actions.Children.Add(Kit.Button("Delete the file…", () => _ = DeleteDownloadedAsync(item), "danger"));
        if (!IsActive(item.State)) actions.Children.Add(Kit.Button("Remove from history…", () => _ = RemoveHistoryAsync(item), "subtle"));
        return actions;
    }

    private async Task DeleteDownloadedAsync(DownloadSnapshot item)
    {
        if (!await Window.ConfirmAsync("Delete the file?", $"This deletes this ready file from its recorded profile-owned location. The action cannot be undone. It does not remove installed or shared files.\n\n{item.Destination}", "Delete", "Cancel")) return;
        var removed = Workspace.Core.Downloads.RemoveDownloadedFile(item.Id);
        Refresh();
        if (!removed) _status.Text = "File was kept. It is missing, shared, linked, or no longer eligible for deletion.";
    }

    private async Task RemoveHistoryAsync(DownloadSnapshot item)
    {
        if (!await Window.ConfirmAsync("Remove from history?", "This removes the record only. Downloaded files stay in place.", "Remove history", "Cancel")) return;
        Workspace.Core.Downloads.RemoveHistory(item.Id);
        Refresh();
    }

    private async Task RemoveGroupHistoryAsync(string title, DownloadSnapshot[] members)
    {
        if (!await Window.ConfirmAsync("Remove from history?", $"This removes {members.Length} terminal records for {title}. Files stay in place.", "Remove history", "Cancel")) return;
        var removed = members.OrderBy(item => item.Group?.IsOwner == true).Count(item => Workspace.Core.Downloads.RemoveHistory(item.Id));
        Refresh();
        if (removed != members.Length) _status.Text = "Some group history stayed because a file is still referenced by another record.";
    }

    private async Task DeleteGroupFilesAsync(string groupId, string title)
    {
        var files = Workspace.Core.Downloads.GetAll().Where(item => item.Group is { IsOwner: false } group && group.Id == groupId).ToArray();
        if (!await Window.ConfirmAsync("Delete these files?", $"Delete {files.Length} ready files owned by {title}? Installed, shared, linked, and unowned files are protected. This action cannot be undone.", "Delete files", "Cancel")) return;
        var removed = Workspace.Core.Downloads.RemoveDownloadedGroup(groupId);
        Refresh();
        if (!removed) _status.Text = "Group deletion was incomplete. Some files may have been deleted; review each file status before retrying.";
    }

    private void RetryGroup(string groupId)
    {
        if (!Workspace.Settings.Permissions.Network) { _status.Text = "Enable network permission before retrying. Existing files stay here."; return; }
        try
        {
            var operations = Workspace.Core.Downloads.RetryGroup(groupId, () => Workspace.Settings.Permissions.Network);
            CurrentOperation = Observe(operations.Select(operation => operation.Completion));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { _status.Text = ex.Message; }
    }

    private void TrackExpansion(Expander expander, string key)
    {
        expander.Expanded += (_, _) => _expanded.Add(key);
        expander.Collapsed += (_, _) => _expanded.Remove(key);
    }

    private void UpdateProgress(ProgressBar progress, long bytes, long? total, bool indeterminate, bool completed)
    {
        progress.Maximum = total is > 0 ? total.Value : 1;
        progress.Value = completed ? progress.Maximum : total is > 0 ? Math.Min(bytes, total.Value) : 0;
        progress.IsIndeterminate = !completed && total is null && indeterminate;
    }

    private static string LayoutPart(DownloadSnapshot item) => string.Join("|", item.Id, item.Group?.Id, item.Group?.Title,
        item.Group?.Purpose, item.Group?.IsOwner, item.Name, item.Purpose, item.State, item.Detail, item.Error, item.Destination,
        item.Source, item.Publisher, item.License, item.Integrity, item.CanPause, item.CanCancel, item.CanRetry, item.CanResume,
        item.RequiresOwnerAuthorization, item.IsExternal, item.OwnsDownloadedFile, item.ProtectedByInstall);

    private ProgressBar Progress(string name, long bytes, long? total, bool indeterminate, bool completed = false)
    {
        var progress = new ProgressBar { Minimum = 0, Maximum = total is > 0 ? total.Value : 1,
            Value = completed ? total is > 0 ? total.Value : 1 : total is > 0 ? Math.Min(bytes, total.Value) : 0,
            IsIndeterminate = !completed && total is null && indeterminate, Height = 5 };
        AutomationProperties.SetName(progress, name + " download progress");
        return progress;
    }

    private void Run(Func<DownloadManager.DownloadOperation> start)
    {
        if (!Workspace.Settings.Permissions.Network) { _status.Text = "Enable network permission before resuming a download. Existing files stay here."; return; }
        try { CurrentOperation = Observe([start().Completion]); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { _status.Text = ex.Message; }
    }
    private async Task Observe(IEnumerable<Task> tasks)
    {
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Net.Http.HttpRequestException or TimeoutException) { _status.Text = "Download stopped: " + ex.Message; }
        finally { Refresh(); }
    }

    private static DownloadState Aggregate(DownloadSnapshot owner, DownloadSnapshot[] children)
    {
        var states = children.Select(item => item.State).Append(owner.State).ToArray();
        foreach (var stage in new[] { DownloadState.Downloading, DownloadState.Verifying, DownloadState.Activating, DownloadState.Installing, DownloadState.Queued })
            if (states.Contains(stage)) return stage;
        if (states.Contains(DownloadState.Failed)) return DownloadState.Failed;
        if (states.Contains(DownloadState.Paused)) return DownloadState.Paused;
        if (states.Contains(DownloadState.Cancelled)) return DownloadState.Cancelled;
        if (states.All(state => state == DownloadState.Installed)) return DownloadState.Installed;
        if (states.Contains(DownloadState.Installed)) return DownloadState.Installed;
        if (states.All(state => state == DownloadState.Removed)) return DownloadState.Removed;
        return DownloadState.Ready;
    }
    private static long? GroupTotal(DownloadGroup group, DownloadSnapshot[] children) => group.PlannedBytes ??
        (children.Length > 0 && children.All(item => item.TotalBytes is > 0) ? children.Sum(item => item.TotalBytes!.Value) : null);

    private static string GroupMetrics(long bytes, long? total, DownloadSnapshot[] children, DownloadSnapshot owner)
    {
        if (children.Length == 0 && total is null)
            return IsActive(owner.State) ? "Setup in progress · byte counts unavailable" : "No separate transfers recorded";
        var speed = children.Where(item => item.State == DownloadState.Downloading).Sum(item => item.Speed ?? 0);
        var remaining = Math.Max(0, total.GetValueOrDefault() - bytes);
        var text = total is > 0 ? $"{Size(bytes)} / {Size(total.Value)} · {Math.Min(100, 100d * bytes / total.Value):0}% · {Size(remaining)} left"
            : $"{Size(bytes)} downloaded · total unknown";
        if (speed > 0)
        {
            text += $" · {Size((long)speed)}/s";
            if (remaining > 0) text += $" · about {Math.Max(1, Math.Ceiling(remaining / speed)):0} sec left";
        }
        return text;
    }
    private static string Metrics(DownloadSnapshot item)
    {
        var metrics = Size(item.DownloadedBytes) + " / " + (item.TotalBytes is { } total ? Size(total) : "size unknown");
        if (item.Speed is > 0) metrics += " · " + Size((long)item.Speed.Value) + "/s";
        if (item.Eta is { TotalSeconds: > 0 } eta) metrics += " · about " + (eta.TotalMinutes >= 1 ? Math.Ceiling(eta.TotalMinutes) + " min" : Math.Ceiling(eta.TotalSeconds) + " sec") + " left";
        return metrics;
    }
    internal static string Size(long bytes) => bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):0.##} GiB" : bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.##} MiB" : bytes >= 1024 ? $"{bytes / 1024d:0.##} KiB" : $"{bytes} bytes";
    private static string Label(DownloadState state) => state switch
    {
        DownloadState.Ready => "Downloaded · ready for setup", DownloadState.Installing => "Installing · size may be unknown",
        DownloadState.Cancelled => "Cancelled · owned partial files retained", DownloadState.Paused => "Paused · owned partial files retained",
        DownloadState.Removed => "Downloaded file deleted",
        _ => state.ToString()
    };
    private static Tone ToneFor(DownloadState state) => state switch
    {
        DownloadState.Queued or DownloadState.Downloading or DownloadState.Verifying or DownloadState.Installing or DownloadState.Activating => Tone.Accent,
        DownloadState.Ready or DownloadState.Installed => Tone.Success,
        DownloadState.Failed => Tone.Danger,
        DownloadState.Paused or DownloadState.Cancelled => Tone.Warning,
        _ => Tone.Neutral,
    };
}

internal static class DownloadSnapshotActions
{
    public static bool CanRemoveDownloadedFile(this DownloadSnapshot item, DownloadManager manager) =>
        item.State == DownloadState.Ready && !item.IsExternal && manager.CanRemoveDownloadedFile(item.Id);
}
