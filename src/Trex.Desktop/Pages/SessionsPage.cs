using Trex.Core.Projects;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>Session history: search, review, continue, retry, clone, export, undo and delete.</summary>
public sealed class SessionsPage(MainWindow window) : AppPage(window)
{
    private readonly TextBox _search = new() { PlaceholderText = "Search all sessions, messages and results", MinWidth = 320 };
    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly ContentControl _detail = new();
    /// <summary>Reports session files that could not be read, instead of letting them vanish from the list.</summary>
    private readonly ContentControl _damaged = new();
    private string? _selected;

    public override string Id => "sessions";
    public override string Title => "Activity";
    public override string Icon => Icons.Pulse;

    protected override Control Build()
    {
        AutomationProperties.SetName(_search, "Search sessions");
        _search.TextChanged += (_, _) => RefreshList();
        Workspace.SessionChanged += () => { if (!Workspace.IsRunning) { RefreshList(); RefreshUsage(); } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("360,*"), ColumnSpacing = 20 };
        grid.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 2000 });
        Grid.SetColumn(_detail, 1);
        grid.Children.Add(_detail);
        var retention = Workspace.Settings.Sessions.RetentionDays == 0
            ? $"kept until you delete them, at most {Workspace.Settings.Sessions.MaxSessions}"
            : $"kept for {Workspace.Settings.Sessions.RetentionDays} days, at most {Workspace.Settings.Sessions.MaxSessions}";
        var period = Kit.Combo([(UsagePeriod.Today, "Today"), (UsagePeriod.ThisWeek, "This week"), (UsagePeriod.ThisProject, "This project"), (UsagePeriod.All, "All sessions")], _period, value => { _period = value; RefreshUsage(); }, 160);
        AutomationProperties.SetName(period, "Usage period");
        var usageCard = Kit.Card(Kit.Column(8, Kit.Row(10, Kit.Text("Usage", "subtitle"), period), _usage), 12);
        var page = Kit.Column(12, Kit.PageHeader("Activity", $"Recent AI work and results, saved locally ({retention}).", Kit.Button("Live work", () => Window.Navigate("room"))),
            new Expander { Header = "Usage details", Content = usageCard, HorizontalAlignment = HorizontalAlignment.Stretch }, _damaged, _search, grid);
        var view = Kit.Page(page, 1300);
        view.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 860;
            grid.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("360,*");
            grid.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions("*");
            Grid.SetColumn(_detail, narrow ? 0 : 1);
            Grid.SetRow(_detail, narrow ? 1 : 0);
            grid.RowSpacing = 20;
        };
        RefreshList();
        return view;
    }

    public override void OnShown() { RefreshList(); RefreshUsage(); }

    private UsagePeriod _period = UsagePeriod.Today;
    private readonly StackPanel _usage = new() { Spacing = 4 };

    /// <summary>Tokens per agent for the period, as the agents reported them. Cost only where an agent reported it.</summary>
    private void RefreshUsage()
    {
        _usage.Children.Clear();
        var store = Workspace.Core.Sessions;
        var totals = UsageHistory.Summarize(store.List(), _period, Workspace.Project?.Path, DateTimeOffset.Now, store.Summarize);
        if (totals.Requests == 0) { _usage.Children.Add(Kit.Text("No requests in this period.", "small")); return; }
        foreach (var (agent, report) in totals.ByAgent.OrderByDescending(pair => pair.Value.InputTokens ?? 0))
            _usage.Children.Add(Kit.Text($"{Workspace.Core.Registry.Get(agent)?.Name ?? agent}: {UsageHistory.Describe(report)}", "small"));
        if (totals.Total is { } total && totals.ByAgent.Count > 1) _usage.Children.Add(Kit.Text("Total: " + UsageHistory.Describe(total), "small"));
        _usage.Children.Add(Kit.Text($"{totals.Requests} request{(totals.Requests == 1 ? "" : "s")}" + (totals.RequestsWithoutUsage > 0 ? $", {totals.RequestsWithoutUsage} without reported usage" : "")
            + ". Figures come from each agent's own report; T-Rex does not estimate prices.", "caption"));
    }
    public void FocusSearch() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _search.Focus());
    public void Select(string id) { _selected = id; RefreshList(); }

    private int _searchGeneration;
    private CancellationTokenSource? _searchCancel;

    /// <summary>The running search, for tests: completes once its results (or a newer search) have replaced the "Searching" line.</summary>
    internal Task SearchCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// A session file that could not be read is reported here. The store leaves it on disk and keeps its history entry, so the user hears
    /// about a damaged transcript once, in the list it belongs to, instead of it disappearing without a trace.
    /// </summary>
    private Control? DamagedNotice()
    {
        var ids = Workspace.Core.Sessions.UnreadableSessions;
        if (ids.Count == 0) return null;
        var names = string.Join(", ", ids.Take(3).Select(id => id + ".json")) + (ids.Count > 3 ? $" and {ids.Count - 3} more" : "");
        return Kit.Card(Kit.Column(4,
            Kit.Text(ids.Count == 1 ? "One saved session could not be read" : $"{ids.Count} saved sessions could not be read", "body"),
            Kit.Text($"Left on disk and still listed here: {names}. Nothing was deleted or rewritten. Check free storage and history-folder access, then restart T-Rex.", "small")), 10);
    }

    private void RefreshList()
    {
        _damaged.Content = DamagedNotice();
        _list.Children.Clear();
        var query = _search.Text?.Trim() ?? "";
        // A search reads every session file, so it runs off the UI thread; a newer query or the plain list cancels it and drops its results.
        var generation = ++_searchGeneration;
        _searchCancel?.Cancel();
        _searchCancel = null;
        if (query.Length > 0)
        {
            _list.Children.Add(Kit.Text("Searching sessions...", "small"));
            var cancel = _searchCancel = new CancellationTokenSource();
            var store = Workspace.Core.Sessions;
            var done = new TaskCompletionSource();
            SearchCompletion = done.Task;
            _ = Task.Run(() => store.Search(query, cancellationToken: cancel.Token), cancel.Token).ContinueWith(task =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (generation == _searchGeneration && task.Status == TaskStatus.RanToCompletion) ShowHits(task.Result);
                    done.TrySetResult();
                }), TaskScheduler.Default);
        }
        else
        {
            var sessions = Workspace.Core.Sessions.List();
            if (sessions.Count == 0) { _list.Children.Add(Kit.EmptyState(Icons.History, "No sessions yet", "Your requests appear here.")); _detail.Content = null; return; }
            foreach (var session in sessions.Take(300))
                _list.Children.Add(ListButton(session.Id, session.Title, $"{Kit.Ago(session.CreatedAt)} · {(session.Projectless ? "Chat" : Path.GetFileName(session.Project.TrimEnd('/', '\\')))} · {session.Tasks} tasks", session.Status, session.ProductionReady));
            _selected ??= sessions[0].Id;
        }
        _detail.Content = _selected is not null && Workspace.Core.Sessions.Load(_selected) is { } selected ? Detail(selected) : null;
    }

    private void ShowHits(IReadOnlyList<SearchHit> hits)
    {
        _list.Children.Clear();
        if (hits.Count == 0) _list.Children.Add(Kit.Text("No matches.", "small"));
        foreach (var group in hits.GroupBy(hit => hit.SessionId))
        {
            var first = group.First();
            var button = ListButton(first.SessionId, first.SessionTitle, $"{group.Count()} match{(group.Count() == 1 ? "" : "es")} · {Path.GetFileName(first.Project.TrimEnd('/', '\\'))}", null);
            ((StackPanel)button.Content!).Children.Add(Kit.Text($"{first.Where}: {first.Snippet}", "caption"));
            _list.Children.Add(button);
        }
    }

    private Button ListButton(string id, string title, string meta, SessionStatus? status, bool productionReady = false)
    {
        var titleBlock = Kit.Text(title, "body");
        titleBlock.MaxLines = 2;
        titleBlock.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        Control? badge = null;
        if (status is { } value) { var (text, tone, icon) = HomePage.StatusLook(value, productionReady); badge = Kit.Badge(text, tone, icon); badge.HorizontalAlignment = HorizontalAlignment.Left; }
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8), Content = Kit.Column(4, titleBlock, Kit.Row(8, badge, Kit.Text(meta, "caption"))) };
        button.Classes.Add("nav");
        if (id == _selected) button.Classes.Add("active");
        button.Click += (_, _) => { _selected = id; RefreshList(); };
        AutomationProperties.SetName(button, title);
        return button;
    }

    private Control Detail(Session session)
    {
        var (text, tone, icon) = HomePage.StatusLook(session.Status, session.Outcome?.ProductionReady == true);
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        titleRow.Children.Add(Kit.Text(session.Title, "title"));
        var statusBadge = Kit.Badge(text, tone, icon);
        statusBadge.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(statusBadge, 1);
        titleRow.Children.Add(statusBadge);
        var header = Kit.Column(6, titleRow,
            Kit.Text($"{session.CreatedAt.ToLocalTime():d MMM yyyy HH:mm} · {(session.Projectless ? "Chat without project" : Trex.Core.Runtime.Redactor.RedactPaths(session.Project))} · agents: {string.Join(", ", session.Agents)} · leader {session.Leader}", "small"));
        var actions = Kit.Wrap(
            Kit.Button("Show in Live work", () => { Workspace.ShowSession(session); Window.Navigate("room"); }, "", Icons.Room),
            Kit.Button("Continue", () => { Workspace.ShowSession(session); Window.Navigate("home"); Window.Page<HomePage>("home").FocusComposer(clear: true); }, "", Icons.Send, "Open it in Home, then use Continue on the result"),
            Kit.Button("Retry", () => { if (session.Projectless) Workspace.ClearProject(); else if (Workspace.Project?.Path != session.Project && Directory.Exists(session.Project)) Workspace.OpenProject(session.Project); _ = Workspace.StartAsync(session.Request, continueFrom: session); Window.Navigate("home"); }, "", Icons.Refresh),
            Kit.Button("Clone", () => { if (session.Projectless) Workspace.ClearProject(); else if (Directory.Exists(session.Project)) Workspace.OpenProject(session.Project); Window.Navigate("home"); Window.Page<HomePage>("home").SetRequest(session.Request); }, "", Icons.Copy, "Copy the request into a new draft you can edit"),
            Kit.Button("Export summary", () => _ = ExportAsync(session), "", Icons.Download),
            session.SnapshotRef.Length > 0 ? Kit.Button("Undo changes", () => RunUndo(session), "danger", Icons.Undo) : null,
            Kit.Button("Delete", async () =>
            {
                if (!await Window.ConfirmAsync("Delete this session?", "Its history is removed from T-Rex. Project files are not touched.", "Delete", "Cancel")) return;
                try { await Workspace.Core.Sessions.DeleteAsync(session.Id); }
                catch (IOException ex) { Window.Toast("Not deleted", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); return; }
                _selected = null;
                RefreshList();
            }, "subtle danger", Icons.Trash));
        var request = Kit.Card(Kit.Column(6, Kit.Text("Request", "caption"), Kit.Selectable(session.Request, "body")), 12);
        var result = session.Outcome is { } outcome ? Kit.Card(Kit.Column(6, Kit.Text("Result", "caption"), Kit.Text(outcome.Headline, "subtitle"), outcome.Reason.Length > 0 ? Kit.Selectable(outcome.Reason, "body") : null), 12) : null;
        var timeline = Kit.Column(8);
        foreach (var group in TimelineByTask(session.Timeline))
        {
            timeline.Children.Add(Kit.Text(group.Task, "caption"));
            foreach (var entry in group.Entries)
                timeline.Children.Add(Kit.Row(8, Kit.Text(entry.At.ToLocalTime().ToString("HH:mm:ss"), "caption"),
                    Kit.Badge(entry.Kind.ToString(), TimelineTone(entry.Kind)), Kit.Text(entry.Text, "small")));
        }
        var artifacts = Kit.Column(4);
        foreach (var artifact in ArtifactDelivery.Files(session).Concat(session.Artifacts.Where(item => item.Kind != ArtifactKind.File)).Take(100))
        {
            var path = artifact.Path;
            var row = Kit.Row(8, Kit.Badge(artifact.Kind.ToString(), artifact.Kind == ArtifactKind.Snapshot ? Tone.Info : Tone.Neutral), Kit.Text(artifact.Name, "small"), Kit.Text(artifact.Detail, "caption"));
            if (artifact.Kind == ArtifactKind.File && File.Exists(path))
            {
                row.Children.Add(Window.WorkspacePanel.ArtifactActions(path));
            }
            artifacts.Children.Add(row);
        }
        var runs = Kit.Column(4);
        foreach (var run in session.Runs.TakeLast(40))
            runs.Children.Add(Kit.Selectable($"{run.At.ToLocalTime():HH:mm:ss} {run.Agent} ({run.Purpose}) {run.Outcome} in {TaskContributionProjection.Precise(run.Seconds)}, exit {run.ExitCode?.ToString() ?? "-"}{(run.Reason.Length > 0 ? ": " + run.Reason : "")}\n    {run.CommandLine}", "mono"));
        var captureNotice = session.MemoryCaptureError.Length == 0 ? null : Kit.Card(Kit.Column(6,
            Kit.Text("Memory recording needs retry", "subtitle"),
            Kit.Text("Session work is retained. Retry records its existing project evidence locally without another AI call.", "small"),
            Kit.Button("Retry memory capture", () => _ = RetryMemoryCaptureAsync(session), "", Icons.Refresh)), 12);
        var plan = session.Tasks.Count > 0
            ? Kit.Card(TaskPlanView.Build(PlanSnapshot.Build(session), id => Workspace.Core.Registry.Get(id)?.Name ?? id), 12) : null;
        return Kit.Card(Kit.Column(14, header, actions, request, result, plan, captureNotice,
            new Expander { Header = $"Timeline ({session.Timeline.Count})", Content = timeline, IsExpanded = session.Timeline.Count <= 20, HorizontalAlignment = HorizontalAlignment.Stretch },
            new Expander { Header = $"Artifacts and changed files ({session.Artifacts.Count})", Content = artifacts.Children.Count > 0 ? artifacts : Kit.Text("None.", "small"), HorizontalAlignment = HorizontalAlignment.Stretch },
            new Expander { Header = $"What ran ({session.Runs.Count} agent runs)", Content = runs.Children.Count > 0 ? runs : Kit.Text("None.", "small"), HorizontalAlignment = HorizontalAlignment.Stretch }), 20);
    }

    private async Task RetryMemoryCaptureAsync(Session session)
    {
        if (session.Projectless || !Directory.Exists(session.Project))
        { await Window.Dialogs.MessageAsync("Project unavailable", "Open the original project before retrying memory recording."); return; }
        var profile = Workspace.Core.SettingsStore.LoadProject(session.Project);
        if (!profile.MemoryEnabled || !Workspace.Settings.Permissions.ReadFiles)
        { await Window.Dialogs.MessageAsync("Memory is disabled", "Enable memory for the original project before retrying. No setting was changed."); return; }
        var store = Workspace.Core.Memory;
        var grant = new Trex.Core.Memory.MemoryGrant(store.Project(session.Project).Id, ReadProject: true,
            WriteProject: profile.MemoryAllowAgentWrites, ReadGlobal: profile.MemoryReadGlobal, ReadImports: profile.MemoryReadImports);
        try
        {
            await Task.Run(() => Trex.Core.Orchestration.NativeSessionRecorder.Capture(store, grant, session));
            Workspace.Core.Sessions.Save(session);
            Window.Toast("Memory recorded", "Existing session evidence saved. New knowledge remains unverified.", ToastKind.Success);
            RefreshList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        { Window.Toast("Memory recording needs retry", Trex.Core.Runtime.Redactor.Redact(exception.Message), ToastKind.Error); }
    }

    private async Task ExportAsync(Session session)
    {
        var file = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export session summary", SuggestedFileName = $"trex-session-{session.Id}.md", DefaultExtension = "md" });
        if (file?.TryGetLocalPath() is not { } path) return;
        await File.WriteAllTextAsync(path, SessionStore.ExportMarkdown(session));
        Window.Toast("Summary exported", Path.GetFileName(path), ToastKind.Success);
    }

    /// <summary>The timeline grouped by the task that produced it, in the order it was recorded. No entry is dropped.</summary>
    internal static IReadOnlyList<(string Task, IReadOnlyList<TimelineEntry> Entries)> TimelineByTask(IReadOnlyList<TimelineEntry> timeline)
    {
        var groups = new List<(string Task, List<TimelineEntry> Entries)>();
        foreach (var entry in timeline)
        {
            var task = entry.TaskId.Length > 0 ? entry.TaskId : "Whole request";
            var index = groups.FindIndex(group => group.Task == task);
            if (index < 0) { groups.Add((task, [entry])); continue; }
            groups[index].Entries.Add(entry);
        }
        return groups.Select(group => (group.Task, (IReadOnlyList<TimelineEntry>)group.Entries)).ToArray();
    }

    /// <summary>Failed, Warning and Fallback stand apart from Info and Done with the existing tones.</summary>
    internal static Tone TimelineTone(TimelineKind kind) => kind switch
    {
        TimelineKind.Failed => Tone.Danger,
        TimelineKind.Warning or TimelineKind.Fallback => Tone.Warning,
        TimelineKind.Done => Tone.Success,
        TimelineKind.Approval => Tone.Info,
        TimelineKind.Start => Tone.Accent,
        _ => Tone.Neutral,
    };

    /// <summary>Runs the undo from the button and reports its own failure, so a click never ends as a silent dead click.</summary>
    private async void RunUndo(Session session) => await RunUndoAsync(() => UndoAsync(session),
        ex => Window.Toast("Undo failed", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error));

    /// <summary>Runs an undo and reports its failure instead of letting it vanish in a discarded task.</summary>
    internal static async Task RunUndoAsync(Func<Task> undo, Action<Exception> report)
    {
        try { await undo(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { report(ex); }
    }

<<<<<<< HEAD
    /// <summary>Puts back the files this request changed, and only those. Always asks first.</summary>
    public async Task UndoAsync(Session session)
    {
        if (session.SnapshotRef.Length == 0 || !Directory.Exists(session.Project))
        { await Window.Dialogs.MessageAsync("Nothing to undo", "This request has no saved snapshot of the project, so there is nothing to put back."); return; }
        // The request recorded the files it changed. Putting back only those leaves files it never touched alone, including the user's own edits.
        var paths = Trex.Core.Sessions.ConversationRewind.ChangedPaths([session]);
        if (paths.Count == 0)
        {
            await Window.Dialogs.MessageAsync("Nothing to undo", "This request did not record any file it changed, so T-Rex cannot tell its edits from your own. Nothing was changed.");
            return;
        }
        var body = Kit.Column(8,
            Kit.Text("These files will be put back to how they were before this request, and files the request created will be deleted. Files it never touched are left alone.", "body"),
            Kit.Selectable(string.Join("\n", paths.Take(60)) + (paths.Count > 60 ? $"\n... and {paths.Count - 60} more" : ""), "mono"));
        if (await Window.Dialogs.ShowAsync($"Undo {paths.Count} changes?", body, ["Undo changes", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0) return;
        Trex.Core.Projects.GitRestoreReport report;
        try { report = await Workspace.Core.Git.RestoreAsync(session.Project, session.SnapshotRef, paths); }
        catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Window.Toast("Changes were not undone", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error);
            return;
        }
        if (report.Ok)
            Window.Toast("Changes undone", report.Restored.Count + (report.Restored.Count == 1 ? " file put back." : " files put back."), ToastKind.Success);
        else
            Window.Toast("Some files could not be restored",
                report.Restored.Count + " of " + (report.Restored.Count + report.Failed.Count) + " put back. Could not restore: "
                + Trex.Core.Runtime.Redactor.Redact(string.Join("; ", report.Failed.Take(3))), ToastKind.Error);
=======
    /// <summary>Restores the Git snapshot taken before agents changed files. Always asks first.</summary>
    public async Task UndoAsync(Session session)
    {
        if (session.SnapshotRef.Length == 0 || !Directory.Exists(session.Project)) return;
        try
        {
            var changed = await Workspace.Core.Git.ChangedSinceAsync(session.Project, session.SnapshotRef);
            var body = Kit.Column(8,
                Kit.Text("These files will be put back to how they were before this request. Files created since then will be deleted. Changes you made yourself after the request are also undone.", "body"),
                Kit.Selectable(string.Join("\n", changed.Take(60)) + (changed.Count > 60 ? $"\n... and {changed.Count - 60} more" : ""), "mono"));
            if (changed.Count == 0) { await Window.Dialogs.MessageAsync("Nothing to undo", "The project already matches the snapshot."); return; }
            if (await Window.Dialogs.ShowAsync($"Undo {changed.Count} changes?", body, ["Undo changes", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0) return;
            var ok = await Workspace.Core.Git.RestoreAsync(session.Project, session.SnapshotRef);
            Window.Toast(ok ? "Changes undone" : "Some files could not be restored", ok ? "The project matches the snapshot again." : "Check the files listed in Git status.", ok ? ToastKind.Success : ToastKind.Error);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Workspace.Core.Log.Error("undo_failed", ex, new { session = session.Id });
            Window.Toast("Undo failed", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error);
        }
>>>>>>> fix(desktop): stop reporting success for work that did not happen
    }
}
