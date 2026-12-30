using Avalonia;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    private readonly HashSet<string> _expandedTaskDetails = new(StringComparer.Ordinal);
    /// <summary>The turns whose details the person opened or closed; the others follow the default (open only when something needs a look).</summary>
    private readonly Dictionary<string, bool> _summaryOpen = new(StringComparer.Ordinal);

    /// <summary>
    /// Under a finished reply: one quiet line that opens to what was done, in plain steps, and what it cost.
    /// </summary>
    private Control? BuildExecutionSummary(Session session)
    {
        if (SessionStatusText.IsActive(session.Status)) return null;
        var summary = ExecutionSummary.Build(session);
        var hasTable = summary.Rows.Count > 0 || summary.Files.Count > 0;
        var hasSteps = session.Mode != "chat" && session.Events.Count > 0;
        var hasDetails = summary.HasErrors || session.Tasks.Count > 0 || hasSteps;
        return !hasTable && !hasDetails ? null
            : DetailsLine(session, summary, () => Kit.Column(14, hasDetails ? BuildTaskDetails(session) : null, hasTable ? SummaryTable(session, summary) : null));
    }

    /// <summary>
    /// What a finished turn cost, on one quiet line under its answer: the time, the tokens, who answered and how many files changed. The table, the
    /// plan and the steps open under it, so a chat reads as a chat. They open when the person
    /// opens them: opened by themselves after a problem, they were a wall of small text over the one sentence that mattered.
    /// </summary>
    private Control DetailsLine(Session session, ExecutionSummary summary, Func<Control> build)
    {
        var open = _summaryOpen.GetValueOrDefault(session.Id);
        // Built when it is first opened: most answers are read without it.
        var body = new Border { IsVisible = open, Padding = new Avalonia.Thickness(4, 6, 4, 4), Child = open ? build() : null };
        var agents = summary.Rows.Select(row => row.Agent).Distinct(StringComparer.Ordinal).ToArray();
        var parts = new[]
        {
            TaskContributionProjection.Precise(summary.TotalSeconds),
            summary.TotalTokens is { } tokens ? $"{tokens:N0} tokens" : "",
            agents.Length == 1 ? agents[0] : agents.Length > 1 ? $"{agents.Length} agents" : "",
            summary.Files.Count > 0 ? $"{summary.Files.Count} file{(summary.Files.Count == 1 ? "" : "s")} changed" : "",
        };
        var chevron = Kit.Icon(Icons.ChevronDown, 11, "Text3Brush");
        chevron.RenderTransform = new RotateTransform(open ? 0 : -90);
        var line = new Button { Content = Kit.Row(6, chevron, Kit.Text(string.Join(" · ", parts.Where(part => part.Length > 0)), "caption", "Text3Brush")),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Padding = new Avalonia.Thickness(6, 3), MinHeight = 26, Margin = new Avalonia.Thickness(-6, 0, 0, 0) };
        line.Classes.Add("subtle");
        void Name() => Avalonia.Automation.AutomationProperties.SetName(line, "Details of this answer, " + (body.IsVisible ? "shown" : "hidden"));
        Name();
        // Shows or hides in place: nothing is rebuilt, so the scroll position does not jump.
        line.Click += (_, _) =>
        {
            body.Child ??= build();
            body.IsVisible = !body.IsVisible;
            _summaryOpen[session.Id] = body.IsVisible;
            chevron.RenderTransform = new RotateTransform(body.IsVisible ? 0 : -90);
            Name();
        };
        return Kit.Column(6, line, body);
    }

    /// <summary>
    /// Every turn of a conversation has its own table, so the table says whose it is: the turn's own request, in the person's words. Two tables in
    /// one scroll with different totals read as one record disagreeing with itself.
    /// </summary>
    private static Control TurnName(Session session)
    {
        var name = SessionStore.MakeTitle(session.Request);
        var text = Kit.Text("· " + name, "caption", "Text3Brush");
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        text.MaxWidth = 360;
        return text;
    }

    private Control SummaryTable(Session session, ExecutionSummary summary)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 18, RowSpacing = 4 };
        var row = 0;
        void Cell(string text, int column, bool header = false, bool bold = false, bool right = false)
        {
            var cell = Kit.Selectable(text, header ? "caption" : "small");
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            if (bold) cell.FontWeight = FontWeight.SemiBold;
            if (right) cell.TextAlignment = TextAlignment.Right;
            if (right) cell.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            Grid.SetRow(cell, row); Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        void NewRow() { grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); row = grid.RowDefinitions.Count - 1; }
        string Tokens(long? value) => value is { } count ? count.ToString("N0") : "not reported";
        NewRow(); Cell("Agent / provider", 0, header: true); Cell("Tokens", 1, header: true, right: true); Cell("Time", 2, header: true, right: true);
        foreach (var item in summary.Rows)
        {
            NewRow();
            Cell(item.Provider.Length > 0 ? $"{item.Agent} · {item.Provider}" : item.Agent, 0);
            Cell(Tokens(item.Tokens), 1, right: true);
            Cell(TaskContributionProjection.Precise(item.Seconds), 2, right: true);
        }
        NewRow();
        Cell("Total", 0, bold: true); Cell(Tokens(summary.TotalTokens), 1, bold: true, right: true); Cell(TaskContributionProjection.Precise(summary.TotalSeconds), 2, bold: true, right: true);
        // "none" claimed what happened; this says what was recorded. On a run that failed with its writes uncertain, the
        // recovery text two lines below says some files may have changed, and both were read off different facts.
        var files = summary.Files.Count == 0 ? "Files changed: none recorded"
            : $"Files changed ({summary.Files.Count}): " + string.Join(", ", summary.Files.Take(6).Select(Path.GetFileName)) + (summary.Files.Count > 6 ? $" and {summary.Files.Count - 6} more" : "");
        var filesLine = Kit.Selectable(files, "small");
        filesLine.TextWrapping = TextWrapping.Wrap;
        var body = Kit.Column(8, grid, filesLine);
        body.Margin = new Avalonia.Thickness(12, 0, 12, 10);

        var header = Kit.Row(8, Kit.Text("Execution summary", "small"), TurnName(session));
        header.Margin = new Avalonia.Thickness(12, 10, 12, 8);
        var frame = new Border { Child = Kit.Column(0, header, body), BorderThickness = new Avalonia.Thickness(1), CornerRadius = new CornerRadius(8) };
        frame.Res(Border.BorderBrushProperty, "BorderBrush");
        frame.Res(Border.BackgroundProperty, "SurfaceBrush");
        Avalonia.Automation.AutomationProperties.SetName(frame, "Execution summary");
        return frame;
    }

    /// <summary>What was done, in plain steps. A request that was split into tasks also shows them, and a way to go on when one exists.</summary>
    private Control BuildTaskDetails(Session session)
    {
        var body = Kit.Column(14, WorkStory.View(session), ExecutionOverview(session));
        if (session.Tasks.Count == 0) return body;
        var safe = !RequestEngine.RequiresWriteInspection(session) && !Workspace.IsRunning;
        Action? resume = safe && RequestEngine.CanResumePlan(session)
            ? () => _ = Workspace.StartAsync(session.Request, continueFrom: session, mode: ChatMode.Build, resumeInterrupted: true) : null;
        Action? retry = safe && RequestEngine.CanRetryPermissionBlocked(session)
            ? () => { RequestEngine.ReleasePermissionBlocked(session, Workspace.Core.Sessions); _ = Workspace.StartAsync(session.Request, continueFrom: session, mode: ChatMode.Build, resumeInterrupted: true); } : null;
        if (resume is not null || retry is not null) body.Children.Add(TaskPlanView.Build(PlanSnapshot.Build(session), id => Workspace.Core.Registry.Get(id)?.Name ?? id, resume, retry));
        return body;
    }

    /// <summary>What was said while the answer was being worked on, in the order it was said, before the answer itself.</summary>
    private static Control? SentDuring(Session session)
    {
        LiveMessage[] messages;
        lock (session) messages = [.. session.LiveMessages];
        if (messages.Length == 0) return null;
        var column = Kit.Column(10);
        foreach (var message in messages)
        {
            var view = new LiveMessageView(message);
            view.Steps.IsVisible = false;
            view.Refresh(false, "");
            column.Children.Add(view);
        }
        return column;
    }

    private async Task SelectConversationAsync()
    {
        var text = Kit.Selectable(ConversationText(), "body");
        text.TextWrapping = TextWrapping.Wrap;
        await Window.Dialogs.ShowAsync("Chat transcript",
            new ScrollViewer { Content = text, MaxHeight = 540 }, ["Close"]);
    }

    private string ConversationText() => string.Join("\n\n", Workspace.Thread
        .Concat(Workspace.Session is { } current ? new[] { current } : Array.Empty<Session>())
        .DistinctBy(turn => turn.Id).OrderBy(turn => turn.CreatedAt).Select(Transcript));

    internal static string Transcript(Session session)
    {
        lock (session)
        {
            var entries = new List<(DateTimeOffset At, long Sequence, string Text)>();
            entries.Add((session.CreatedAt, 0, "You · " + session.Request));
            foreach (var message in session.LiveMessages) entries.Add((message.At, message.After, "You · " + message.Text));
            foreach (var message in session.Messages)
            {
                if (message.Type == MessageType.Assignment && message.From == "User" && message.Text == session.Request) continue;
                entries.Add((message.At, message.Seq, $"{message.From} -> {message.To} · {message.Type}\n{message.Text}"));
            }
            foreach (var item in session.Events.Where(item => item.Kind is RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted
                         or RuntimeEventKind.ToolCompleted or RuntimeEventKind.McpCall or RuntimeEventKind.Error or RuntimeEventKind.ReviewFinding))
                entries.Add((item.At, item.Sequence, string.Join("\n", new[] { $"{item.Agent} · {item.Title}", item.Command, item.Detail,
                    item.Stdout, item.Stderr, item.OutputTruncated ? "[Tool output was truncated at capture]" : null }
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct())));
            // The timeline is the engine's own account of a fallback, a warning or a stop, and the events are the provider evidence. A copied
            // conversation keeps both: preferring one dropped every timeline line as soon as a single event existed.
            foreach (var entry in session.Timeline)
            {
                var line = entry.Kind + " · " + entry.Text;
                if (entries.Any(added => added.Text == line)) continue;
                entries.Add((entry.At, 0, line));
            }
            if (session.Outcome is { } result)
                entries.Add((session.CompletedAt ?? entries.Max(entry => entry.At), long.MaxValue,
                    string.Join("\n", new[] { result.Headline, result.Reason }.Concat(result.Results))));
            return string.Join("\n\n", entries.OrderBy(entry => entry.At).ThenBy(entry => entry.Sequence)
                .Select(entry => $"[{entry.At.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}] {Redactor.Redact(entry.Text)}"));
        }
    }

    private Artifact[] Deliverables(Session session)
        => ArtifactDelivery.Files(session);

    private Control? DeliverableActions(Session session)
    {
        var artifacts = Deliverables(session);
        if (artifacts.Length == 0) return null;
        var primary = artifacts[0];
        var (thumbnail, digest) = ArtifactDelivery.Thumbnail(primary);
        var image = Path.IsPathFullyQualified(thumbnail)
            ? new GraphArtifactThumbnail(new AgentGraphNode(primary.Path, AgentGraphNodeKind.Artifact, primary.Name,
                "", "", "", "", "", "", [], ThumbnailPath: thumbnail, ThumbnailSha256: digest)) : null;
        var all = Kit.Column(4);
        foreach (var artifact in artifacts.Skip(1))
        {
            var format = Trex.Core.Attachments.ArtifactFormats.For(artifact.Path);
            var label = format.Viewer == Trex.Core.Attachments.ArtifactViewer.NativeProject ? "Editable source"
                : artifact.Intermediate ? "Intermediate" : format.Label;
            all.Children.Add(Kit.Button(Path.GetFileName(artifact.Path) + " · " + label,
                () => Window.WorkspacePanel.Open(artifact.Path), "link", Icons.File));
        }
        return Kit.Column(8, Kit.Card(Kit.Column(8,
                Kit.Text(primary.Intermediate ? "Latest saved work" : "Your file", "caption"), image,
                Kit.Text(Path.GetFileName(primary.Path), "subtitle"), Kit.Text(Trex.Core.Attachments.ArtifactFormats.For(primary.Path).Label
                    + (primary.Sha256.Length == 64 ? " · saved" : " · Saved file"), "caption"),
                Window.WorkspacePanel.ArtifactActions(primary.Path)), 12),
            artifacts.Length > 1 ? Ui.Disclosure.Create($"Related files ({artifacts.Length - 1})", all) : null);
    }

    private Control ConversationMarkdown(string text, Session session)
    {
        // Agent action blocks become native buttons; the text keeps only the prose.
        var (prose, actions) = Trex.Core.Orchestration.AgentActions.Extract(text);
        var body = ConversationText(prose, session);
        return actions.Count == 0 ? body : Kit.Column(10, body, AgentActionCard(actions));
    }

    /// <summary>
    /// Buttons an agent offered in its reply. Every click is checked again here: a web page opens only after the user confirms
    /// the host, and an install goes through the same consent and review flow as the Tools page. No action runs a command.
    /// </summary>
    private Control AgentActionCard(IReadOnlyList<Trex.Core.Orchestration.AgentAction> actions)
    {
        var buttons = Kit.Wrap();
        foreach (var action in actions)
        {
            var captured = action;
            var (icon, style) = action.Kind switch
            {
                Trex.Core.Orchestration.AgentActionKind.OpenUrl => (Icons.External, "subtle"),
                Trex.Core.Orchestration.AgentActionKind.InstallTool => (Icons.Download, "primary"),
                Trex.Core.Orchestration.AgentActionKind.AskSpino => (Icons.Mic, "primary"),
                _ => (Icons.Chevron, "subtle"),
            };
            // A web page button always shows the real host inside the button, so the label cannot hide where it goes.
            var text = action.Kind == Trex.Core.Orchestration.AgentActionKind.OpenUrl ? $"{action.Label} · {new Uri(action.Target).Host}" : action.Label;
            var button = Kit.Button(text, () => Trex.Core.Runtime.Background.FireAndLog(() => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => RunAgentActionAsync(captured)), "agent action"), style, icon);
            ToolTip.SetTip(button, action.Detail.Length > 0 ? action.Detail + "\n" + ActionTargetText(action) : ActionTargetText(action));
            Avalonia.Automation.AutomationProperties.SetName(button, action.Label);
            buttons.Children.Add(button);
        }
        return Kit.Card(Kit.Column(6, Kit.Text("Suggested next step", "caption", "Text3Brush"), buttons), 10);
    }

    private static string ActionTargetText(Trex.Core.Orchestration.AgentAction action) => action.Kind switch
    {
        Trex.Core.Orchestration.AgentActionKind.OpenUrl => "Opens " + new Uri(action.Target).Host + " in the side panel",
        Trex.Core.Orchestration.AgentActionKind.InstallTool => "Installs " + action.Target + " after you confirm",
        Trex.Core.Orchestration.AgentActionKind.AskSpino => "Spino, after you confirm: " + action.Target,
        _ => "Opens " + action.Target + " in T-Rex",
    };

    private async Task RunAgentActionAsync(Trex.Core.Orchestration.AgentAction action)
    {
        try
        {
            switch (action.Kind)
            {
                case Trex.Core.Orchestration.AgentActionKind.OpenUrl:
                    var uri = new Uri(action.Target);
                    // A page shows in T-Rex's own side panel, where the user is already signed in; a page it cannot show goes to the browser.
                    if (PreviewPolicy.IsAllowedWebTab(uri)) { Window.WorkspacePanel.OpenWeb(uri); break; }
                    var open = await Window.Dialogs.ShowAsync("Open this page?",
                        Kit.Selectable($"An agent suggested this page.\n\n{uri.Host}\n{uri.AbsoluteUri}", "body"), ["Open in browser", "Cancel"], defaultIndex: 1, cancelIndex: 1);
                    if (open == 0) Workspace.Core.Platform.OpenUrl(uri);
                    break;
                case Trex.Core.Orchestration.AgentActionKind.InstallTool:
                    var install = await Window.Dialogs.ShowAsync("Install " + action.Target + "?",
                        Kit.Selectable("An agent asked for this tool or skill. T-Rex installs only reviewed catalog items, with the same checks as the Tools page.", "body"),
                        ["Continue", "Cancel"], defaultIndex: 1, cancelIndex: 1);
                    if (install != 0) break;
                    if (Workspace.Core.Skills.ManifestOf(action.Target) is not null)
                        await Window.Page<SkillsPage>("skills").InstallByIdAsync(action.Target);
                    else if (Trex.Core.Connections.ProductionTools.FindDefinition(action.Target) is { } tool)
                        await Window.Page<ConnectionsPage>("connections").InstallProductionToolAsync(tool);
                    else Window.Page<ConnectionsPage>("connections").OpenTool(action.Target);
                    break;
                case Trex.Core.Orchestration.AgentActionKind.AskSpino:
                    var spino = await Window.Dialogs.ShowAsync("Let Spino do this on your computer?",
                        Kit.Column(8, Kit.Selectable(action.Target, "body"), Kit.Text("Spino uses your apps, keyboard and mouse. It still asks before it sends, deletes or pays, and you can stop it at any time.", "small")),
                        ["Let Spino do it", "Cancel"], defaultIndex: 0, cancelIndex: 1);
                    if (spino == 0) SpinoHost.Ask(action.Target);
                    break;
                default:
                    Window.Navigate(action.Target);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or UriFormatException)
        {
            Window.Toast("Action did not run", ex.Message, ToastKind.Info);
        }
    }

    private Control ConversationText(string text, Session session)
    {
        var files = Deliverables(session);
        return Markdown.View(text, copy: value => _ = Window.CopyAsync(value), link: target =>
        {
            var artifact = files.FirstOrDefault(file => file.Path.Equals(target, StringComparison.OrdinalIgnoreCase)
                || file.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (artifact is not null) return () => Window.WorkspacePanel.Open(artifact.Path);
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && PreviewPolicy.IsAllowedWebTab(uri))
                return () => Window.WorkspacePanel.OpenWeb(uri);
            return null;
        }, picture: path => Picture(path, session));
    }

    /// <summary>A picture on this computer that the answer names, in place. One from the web stays a link: showing it would tell its server who reads the answer.</summary>
    private Control? Picture(string path, Session session)
    {
        if (path.Contains("://", StringComparison.Ordinal) && !path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        string full;
        try
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile) { if (uri.IsUnc) return null; path = uri.LocalPath; }
            else path = Uri.UnescapeDataString(path);
            if (!Path.IsPathFullyQualified(path) && session.Project.Length == 0) return null;
            full = Path.GetFullPath(Path.Combine(session.Project, path));
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (Path.GetExtension(full).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp") || new FileInfo(full) is not { Exists: true, Length: < 40_000_000 }) return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException or UriFormatException) { return null; }
        var image = new Image { MaxHeight = 420, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        _ = Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(full);
                var bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 1400);
                App.Post(() => image.Source = bitmap);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException) { }
        });
        var button = new Button { Content = image, Padding = new Avalonia.Thickness(0), CornerRadius = new CornerRadius(10), ClipToBounds = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        button.Classes.Add("subtle");
        Avalonia.Automation.AutomationProperties.SetName(button, "Open " + Path.GetFileName(full));
        button.Click += (_, _) => Window.WorkspacePanel.Open(full);
        return button;
    }
}
