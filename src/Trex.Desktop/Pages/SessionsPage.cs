using Trex.Core.Projects;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>Session history: search, review, continue, retry, clone, export, undo and delete.</summary>
public sealed class SessionsPage(MainWindow window) : AppPage(window)
{
    private readonly TextBox _search = new() { PlaceholderText = "Search all chats, messages and results", MinWidth = 320 };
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
        AutomationProperties.SetName(_search, "Search chats");
        _search.TextChanged += (_, _) => RefreshList();
        Workspace.SessionChanged += () => { if (!Workspace.IsRunning) { RefreshList(); RefreshUsage(); } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("360,*"), ColumnSpacing = 20 };
        // The list scrolls inside its own box, so the detail beside or below it is never cut off by the window edge.
        var listScroll = new ScrollViewer { Content = _list, MaxHeight = 2000 };
        grid.Children.Add(listScroll);
        // The detail keeps its own scroll box. A long card then ends inside the page instead of growing it: the page has
        // nothing left to scroll, and the card is whole whether it is beside the list or under it.
        // Held to the top: a box shorter than its row is centred otherwise, and the card then sat below the window, so the page looked empty.
        var detailScroll = new ScrollViewer { VerticalAlignment = VerticalAlignment.Top, Content = _detail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 2000 };
        Grid.SetColumn(detailScroll, 1);
        grid.Children.Add(detailScroll);
        var retention = Workspace.Settings.Sessions.RetentionDays == 0
            ? $"kept until you delete them, at most {Workspace.Settings.Sessions.MaxSessions}"
            : $"kept for {Workspace.Settings.Sessions.RetentionDays} days, at most {Workspace.Settings.Sessions.MaxSessions}";
        var period = Kit.Combo([(UsagePeriod.Today, "Today"), (UsagePeriod.ThisWeek, "This week"), (UsagePeriod.ThisProject, "This project"), (UsagePeriod.All, "All chats")], _period, value => { _period = value; RefreshUsage(); }, 160);
        AutomationProperties.SetName(period, "Usage period");
        var usageCard = Kit.Card(Kit.Column(8, Kit.Row(10, Kit.Text("Usage", "subtitle"), period), _usage), 12);
        var page = Kit.Column(12, Kit.PageHeader("Activity", $"Recent AI work and results, saved locally ({retention}).", Kit.Button("Live work", () => Window.Navigate("room"))),
            new Expander { Header = "Usage details", Content = usageCard, HorizontalAlignment = HorizontalAlignment.Stretch }, _damaged, _search, grid);
        var view = Kit.Page(page, 1300);
        view.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 860;
            grid.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("360,*");
            grid.RowDefinitions = narrow ? new RowDefinitions("Auto,Auto") : new RowDefinitions("Auto");
            Grid.SetColumn(detailScroll, narrow ? 0 : 1);
            Grid.SetRow(detailScroll, narrow ? 1 : 0);
            grid.RowSpacing = 20;
            // Narrow: the detail goes under the list, so the list gives up the height the detail needs instead of pushing
            // its top edge past the bottom of the window. Both boxes stay inside the page, so the page itself never has a
            // second thing to scroll.
            listScroll.MaxHeight = narrow ? Math.Max(240, e.NewSize.Height * 0.45) : 2000;
            // The detail gets the height that is actually left under the header, the usage line and the search box, so the
            // card ends above the bottom of the window instead of running past it.
            var top = grid.TranslatePoint(new Point(0, 0), view)?.Y ?? 0;
            var left = Math.Max(240, e.NewSize.Height - top - 40);
            // Narrow, the list and the card are stacked and the page scrolls to reach the card; the card still keeps its own
            // box, so a long one scrolls inside itself instead of growing the page without limit.
            detailScroll.MaxHeight = narrow ? Math.Max(320, left) : left;
            if (!narrow) listScroll.MaxHeight = left;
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
            Kit.Text(ids.Count == 1 ? "One saved chat could not be read" : $"{ids.Count} saved chats could not be read", "body"),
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
            _list.Children.Add(Kit.Text("Searching chats...", "small"));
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
            if (sessions.Count == 0) { _list.Children.Add(Kit.EmptyState(Icons.History, "No chats yet", "Your requests appear here.")); _detail.Content = null; return; }
            // One row per request. The latest attempt carries the result and the row says which attempt it is; the older
            // attempts are named under it, so two runs of one request cannot read as two different pieces of work.
            var requests = sessions
                .GroupBy(session => (Project: session.Projectless ? "" : session.Project, Request: RequestKey(session.Title)))
                .Select(group => group.OrderByDescending(item => item.CreatedAt).ToArray())
                .OrderByDescending(attempts => attempts[0].CreatedAt)
                .ToArray();
            foreach (var attempts in requests.Take(300))
            {
                var latest = attempts[0];
                var attemptNote = attempts.Length > 1 ? $" · attempt {attempts.Length} of {attempts.Length}" : "";
                var meta = $"{Kit.Ago(latest.CreatedAt)} · {(latest.Projectless ? "No project" : Path.GetFileName(latest.Project.TrimEnd('/', '\\')))}{(latest.Tasks > 0 ? $" · {latest.Tasks} plan item{(latest.Tasks == 1 ? "" : "s")}" : "")}{attemptNote}";
                var row = ListButton(latest.Id, latest.Title, meta, latest.Status, latest.ProductionReady, latest.ReviewStatus, latest.EndedByDenial);
                if (attempts.Length > 1 && row.Content is StackPanel content)
                    content.Children.Add(Kit.Text("Earlier: " + string.Join(" · ", attempts.Skip(1).Take(3)
                        .Select(item => $"{HomePage.StatusLook(item.Status, item.ProductionReady, item.ReviewStatus, item.EndedByDenial).Text}, {Kit.Ago(item.CreatedAt)}")), "caption", "Text3Brush"));
                _list.Children.Add(row);
            }
            _selected ??= sessions[0].Id;
        }
        _detail.Content = _selected is not null && Workspace.Core.Sessions.Load(_selected) is { } selected ? Detail(selected)
            : _selected is null ? null : Kit.Text("The saved file of this chat could not be opened.", "small");
    }

    private void ShowHits(IReadOnlyList<SearchHit> hits)
    {
        _list.Children.Clear();
        if (hits.Count == 0) _list.Children.Add(Kit.Text("No matches.", "small"));
        foreach (var group in hits.GroupBy(hit => hit.SessionId))
        {
            var first = group.First();
            // The same row found by searching carried no verdict while the same row reached by scrolling did. A search result is a row,
            // so it gets the row's badge from the same summary the list uses.
            var summary = Workspace.Core.Sessions.Summarize(first.SessionId);
            var button = ListButton(first.SessionId, first.SessionTitle, $"{group.Count()} match{(group.Count() == 1 ? "" : "es")} · {Path.GetFileName(first.Project.TrimEnd('/', '\\'))}",
                summary?.Status, summary?.ProductionReady ?? false, summary?.ReviewStatus ?? "", summary?.EndedByDenial == true);
            ((StackPanel)button.Content!).Children.Add(Kit.Text($"{first.Where}: {first.Snippet}", "caption"));
            _list.Children.Add(button);
        }
    }

    /// <summary>
    /// One phrase for the state, used by the row and the chat card alike: "Needs a review". The row used to say "Finished without a
    /// check" for the same state the card called "Needs a review", and two names for one state read as two different problems. What
    /// kind of check was missing belongs in the row's meta line, which names it.
    /// </summary>
    private static (string Text, Tone Tone, string Icon) VerdictLook(SessionStatus status, bool productionReady, string reviewStatus, bool declined = false)
    {
        var look = HomePage.StatusLook(status, productionReady, reviewStatus, declined);
        return status == SessionStatus.OutputReadyReviewIncomplete ? ("Needs a review", look.Tone, look.Icon) : look;
    }

    /// <summary>What makes two rows the same request: the words asked for, ignoring case, spacing and a cut-off tail.</summary>
    private static string RequestKey(string title) =>
        string.Join(' ', title.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');

    private Button ListButton(string id, string title, string meta, SessionStatus? status, bool productionReady = false, string reviewStatus = "", bool declined = false)
    {
        var titleBlock = Kit.Text(title, "body");
        titleBlock.MaxLines = 2;
        titleBlock.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        // One row per request, so the row is the only place the verdict lives for a request the reader has scrolled past. The
        // row keeps its badge whether or not it is selected; the card beside it states the same verdict.
        Control? badge = null;
        if (status is { } value)
        {
            // The badge says the state a person acts on. "Finished · Review failed" asked them to act on two words at once;
            // the product already has one phrase for this - a run that finished without a check - and the meta line names
            // which check, so the badge and the detail cannot disagree.
            var (text, tone, icon) = VerdictLook(value, productionReady, reviewStatus, declined);
            badge = Kit.Badge(text, tone, icon);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
        }
        // The meta line wraps instead of running off the edge of the column.
        var metaBlock = Kit.Text(status == SessionStatus.OutputReadyReviewIncomplete && reviewStatus.Length > 0
            ? meta + " · " + SessionStatusText.ReviewDetail(reviewStatus) : meta, "caption");
        metaBlock.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        // The badge takes what it needs and the meta gets the rest of the row, so a long meta wraps inside the column
        // instead of being cut at its edge.
        var metaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        if (badge is not null) metaRow.Children.Add(badge);
        Grid.SetColumn(metaBlock, 1);
        metaRow.Children.Add(metaBlock);
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8), Content = Kit.Column(4, titleBlock, metaRow) };
        button.Classes.Add("nav");
        if (id == _selected) button.Classes.Add("active");
        button.Click += (_, _) => { _selected = id; RefreshList(); };
        AutomationProperties.SetName(button, title);
        return button;
    }

    private Control Detail(Session session)
    {
        var (text, tone, icon) = VerdictLook(session.Status, session.Outcome?.ProductionReady == true, session.Outcome?.ReviewStatus ?? "", session.EndedByDenial);
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        titleRow.Children.Add(Kit.Text(session.Title, "title"));
        var statusBadge = Kit.Badge(text, tone, icon);
        statusBadge.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(statusBadge, 1);
        titleRow.Children.Add(statusBadge);
        var header = Kit.Column(6, titleRow,
            Kit.Text($"{session.CreatedAt.ToLocalTime():d MMM yyyy HH:mm} · AI team: {string.Join(", ", session.Agents)}" + (session.Agents.Count > 1 && session.Leader.Length > 0 ? $" · led by {session.Leader}" : ""), "small"));
        // The state is written on this row, so the cure is here too. It used to live only on a Home card that, for a saved message,
        // did not draw it: the row said "Needs a review" and offered six actions, none of which cleared it.
        // The action appears only when there is something to clear. Offering it on a chat with no checkpoint promises a thing that is not
        // there, and pressing it then says "Nothing to clear", which reads as broken. The detail is loaded from disk, so this list is the
        // saved state, block and all.
        var blocked = session.RecoveryCheckpoints.Any(item => item.BlocksWrites || item.WriteInspectionRequired);
        // A run spends the person's money and a navigation does not, so the controls that start work do not sit in the row of controls that
        // only look at the chat. They have a section of their own, under a label that says what they do, and each one names the agent and the
        // model it will run with and says that it spends before anything starts.
        var model = string.Join(", ", session.Runs.Select(run => run.Model).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase));
        var runner = session.Leader.Length > 0 ? session.Leader : session.Agents.FirstOrDefault() ?? "the agents this chat used";
        var spending = "This starts a new run with " + runner + (model.Length > 0 ? " (" + model + ")" : "")
            + " and spends tokens. It carries on from where this chat stopped.";
        var runAgain = Kit.Button("Run again from here", async () =>
        {
            if (!await Window.ConfirmAsync("Run this chat again?", spending, "Run again", "Cancel")) return;
            if (session.Projectless) Workspace.ClearProject();
            else if (Workspace.Project?.Path != session.Project && Directory.Exists(session.Project)) Workspace.OpenProject(session.Project);
            if (blocked) Workspace.ClearRecoveryBlocks(session);
            _ = Workspace.StartAsync(session.Request, continueFrom: session);
            Window.Navigate("home");
        }, "", Icons.Refresh, blocked ? "Asks first, then clears the block this chat recorded and runs its request again" : "Asks first, then runs this chat's request again from where it stopped");
        var clearAndRun = blocked ? Kit.Button("I checked the files · Continue", async () =>
        {
            if (!await Window.ConfirmAsync("Run this chat again?", spending, "Run again", "Cancel")) return;
            Workspace.ClearRecoveryBlocks(session);
            if (session.Projectless) Workspace.ClearProject();
            else if (Workspace.Project?.Path != session.Project && Directory.Exists(session.Project)) Workspace.OpenProject(session.Project);
            _ = Workspace.StartAsync(session.Request, continueFrom: session);
            Window.Navigate("home");
        }, "", Icons.Check, "Asks first, then clears the block this chat recorded and runs its request again") : null;
        var runSection = Kit.Column(6, Kit.Text("Run this chat again", "caption", "Text3Brush"), Kit.Wrap(clearAndRun, runAgain));
        // Everything below only looks at the chat. Nothing in this row starts a run.
        var actions = Kit.Wrap(
            Kit.Button("Show in Live work", () => { Workspace.ShowSession(session); Window.Navigate("room"); }, "", Icons.Room),
            Kit.Button("Open in Home", () => { Workspace.ShowSession(session); Window.Navigate("home"); Window.Page<HomePage>("home").FocusComposer(clear: true); }, "", Icons.Send, "Open this chat in Home, where you can continue it"),
            Kit.Button("Clone", () => { if (session.Projectless) Workspace.ClearProject(); else if (Directory.Exists(session.Project)) Workspace.OpenProject(session.Project); Window.Navigate("home"); Window.Page<HomePage>("home").SetRequest(session.Request); }, "", Icons.Copy, "Copy the request into a new draft you can edit"),
            Kit.Button("Export summary", () => _ = ExportAsync(session), "", Icons.Download),
            session.SnapshotRef.Length > 0 ? Kit.Button("Undo", () => RunUndo(session), "danger", Icons.Undo) : null,
            Kit.Button("Delete", async () =>
            {
                if (!await Window.ConfirmAsync("Delete this chat?", "Its history is removed from T-Rex. Project files are not touched.", "Delete", "Cancel")) return;
                try { await Workspace.Core.Sessions.DeleteAsync(session.Id); }
                catch (IOException ex) { Window.Toast("Not deleted", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error); return; }
                _selected = null;
                RefreshList();
            }, "subtle danger", Icons.Trash));
        var request = Kit.Card(Kit.Column(6, Kit.Text("Request", "caption"), Kit.Selectable(session.Request, "body")), 12);
        var result = session.Outcome is { } outcome ? Kit.Card(Kit.Column(6, Kit.Text("Result", "caption"), Kit.Text(outcome.Headline, "subtitle"), outcome.Reason.Length > 0 ? Markdown.View(OutcomeText.Reason(session, outcome.Reason), copy: value => _ = Window.CopyAsync(value)) : null), 12) : null;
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
        {
            var outcomeWords = RunWords.Outcome(run.Outcome);
            var exit = run.ExitCode is { } code ? "exit " + code : "no exit code";
            var head = string.Join(" · ", new[] { run.At.ToLocalTime().ToString("HH:mm:ss"), run.Agent, RunWords.Purpose(run.Purpose), outcomeWords }
                .Where(part => part.Length > 0)) + $" in {TaskContributionProjection.Precise(run.Seconds)}, {exit}";
            runs.Children.Add(Kit.Selectable(head + (run.Reason.Length > 0 ? ": " + run.Reason : "") + "\n    " + run.CommandLine, "mono"));
        }
        var captureNotice = session.MemoryCaptureError.Length == 0 ? null : Kit.Card(Kit.Column(6,
            Kit.Text("Memory recording needs retry", "subtitle"),
            Kit.Text("Chat work is retained. Retry records its existing project evidence locally without another AI call.", "small"),
            Kit.Button("Retry memory capture", () => _ = RetryMemoryCaptureAsync(session), "", Icons.Refresh)), 12);
        var plan = session.Tasks.Count > 0
            ? Kit.Card(TaskPlanView.Build(PlanSnapshot.Build(session), id => Workspace.Core.Registry.Get(id)?.Name ?? id), 12) : null;
        return Kit.Card(Kit.Column(14, header, actions, runSection, request, result, plan, captureNotice,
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
            Window.Toast("Memory recorded", "Existing chat evidence saved. New knowledge remains unverified.", ToastKind.Success);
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
        if (await Window.Dialogs.ShowAsync($"Undo {paths.Count} changes?", body, ["Undo", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0) return;
        Trex.Core.Projects.GitRestoreReport report;
        try { report = await Workspace.Core.Git.RestoreAsync(session.Project, session.SnapshotRef, paths); }
        catch (Exception ex) when (ex is GitChangeCheckException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Window.Toast("Changes were not undone", Trex.Core.Runtime.Redactor.Redact(ex.Message), ToastKind.Error);
            return;
        }
        if (report.Ok)
        {
            // Keep the record of what the request did, and mark the files that are no longer changed so the surface tells the truth.
            if (Trex.Core.Sessions.ConversationRewind.MarkReverted(session, report.Restored) > 0)
            {
                Workspace.Core.Sessions.Save(session);
                RefreshList();
            }
            Window.Toast("Changes undone", report.Restored.Count + (report.Restored.Count == 1 ? " file put back." : " files put back."), ToastKind.Success);
        }
        else
            Window.Toast("Some files could not be restored",
                report.Restored.Count + " of " + (report.Restored.Count + report.Failed.Count) + " put back. Could not restore: "
                + Trex.Core.Runtime.Redactor.Redact(string.Join("; ", report.Failed.Take(3))), ToastKind.Error);
    }
}
