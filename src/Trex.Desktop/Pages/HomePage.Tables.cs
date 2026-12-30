using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>One Execution Overview row, independent of controls so it can be tested.</summary>
public sealed record ExecutionRow(string Number, string Task, string Agent, string Status, Tone Tone, string Duration, int Files, string Details);

/// <summary>One Changes row: path, plain status word and line counts.</summary>
public sealed record ChangeRow(string Path, string Status, Tone Tone, string Lines, string Tooltip);

public sealed partial class HomePage
{
    private static readonly HashSet<string> OpenRows = new(StringComparer.Ordinal);

    /// <summary>Fixed column widths shared by header and rows, so every column lines up.</summary>
    internal const string ExecutionColumns = "28,*,120,104,64,48,24";
    internal const string ChangeColumns = "*,Auto,84";

    private static TextBlock Cell(string text, string style = "small", string brush = "TextBrush")
    {
        var block = Kit.Text(text, style, brush);
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.VerticalAlignment = VerticalAlignment.Center;
        return block;
    }

    private static Grid TableGrid(string columns, IReadOnlyList<Control?> cells, bool header)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), MinHeight = header ? 24 : 30 };
        for (var index = 0; index < cells.Count; index++)
        {
            if (cells[index] is not { } cell) continue;
            cell.Margin = new Thickness(index == 0 ? 0 : 6, 0, 0, 0);
            Grid.SetColumn(cell, index);
            row.Children.Add(cell);
        }
        return row;
    }

    private static Border TableLine(Control row, bool header = false)
    {
        var border = new Border { Child = row, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, header ? 2 : 3) };
        border.Res(Border.BorderBrushProperty, "BorderBrush");
        if (header) border.Res(Border.BackgroundProperty, "Surface2Brush");
        return border;
    }

    private static Border TableFrame(Control content)
    {
        var frame = new Border { Child = content, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true };
        frame.Res(Border.BorderBrushProperty, "BorderBrush");
        return frame;
    }

    private static string Duration(DateTimeOffset? started, DateTimeOffset? ended)
    {
        if (started is null) return "–";
        var span = (ended ?? DateTimeOffset.UtcNow) - started.Value;
        return TaskContributionProjection.Duration(span.TotalSeconds);
    }

    /// <summary>Execution Overview data: one row per task, in plan order.</summary>
    internal static IReadOnlyList<ExecutionRow> ExecutionRows(Session session, Func<string, string>? agentName = null) =>
        session.Tasks.Select((task, index) =>
        {
            var (state, tone) = TaskLook(task.State);
            var details = new List<string>();
            foreach (var (label, value) in new[] { ("Result", task.Result), ("Error", task.Error), ("Note", task.Note), ("Verification", task.Verification) })
                if (value.Length > 0) details.Add(label + ": " + Trex.Core.Runtime.Redactor.Redact(value));
            if (task.AffectedFiles.Count > 0) details.Add("Files: " + string.Join(", ", task.AffectedFiles.Take(12)) + (task.AffectedFiles.Count > 12 ? $" and {task.AffectedFiles.Count - 12} more" : ""));
            var agent = task.Agent.Length > 0 ? agentName?.Invoke(task.Agent) ?? task.Agent : "–";
            // The task's own number, the same one its timeline lines use. A row's position in the plan is a different
            // fact and does not belong under a "#" column.
            return new ExecutionRow(Trex.Core.Sessions.TaskNumber.Of(task.Id), task.Label, agent, state, tone, Duration(task.Started, task.Ended), task.AffectedFiles.Count, string.Join("\n", details));
        }).ToArray();

    /// <summary>Changes data: one row per changed file with a plain status word.</summary>
    internal static IReadOnlyList<ChangeRow> ChangeRows(Session session) =>
        session.Changes.OrderBy(change => IsSideFile(change.Path)).Select(change =>
        {
            var (status, tone) = change.Reverted ? ("Reverted", Tone.Info) : change.Kind.ToLowerInvariant() switch
            {
                "added" => ("Added", Tone.Success),
                "deleted" => ("Deleted", Tone.Danger),
                "renamed" => ("Renamed", Tone.Info),
                _ => ("Modified", Tone.Warning),
            };
            var path = change.Kind == "renamed" && change.OldPath.Length > 0 ? change.OldPath + " -> " + change.Path : change.Path;
            var lines = change.Added is null ? "" : $"+{change.Added} -{change.Removed ?? 0}";
            return new ChangeRow(path, status, tone, lines, change.Path);
        }).ToArray();

    /// <summary>Files programs leave behind (logs, caches, locks): they come after the ones the work is about.</summary>
    internal static bool IsSideFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".log" or ".tmp" or ".temp" or ".bak" or ".map" or ".lock" or ".cache" or ".pyc" or ".pid"
        || Path.GetFileName(path).StartsWith('.') || path.Contains("/.", StringComparison.Ordinal);

    /// <summary>Where libraries went, on one line with a way to open the folder.</summary>
    private Control? InstalledNote(Session session)
    {
        if (session.InstalledFolders.Count == 0 || session.Project.Length == 0) return null;
        var rows = Kit.Column(2);
        foreach (var folder in session.InstalledFolders.Take(4))
        {
            var full = Path.GetFullPath(Path.Combine(session.Project, folder));
            var words = Kit.Text("Libraries were installed in " + Path.GetFileName(folder), "small", "Text2Brush");
            words.VerticalAlignment = VerticalAlignment.Center;
            rows.Children.Add(Kit.Wrap(words, Directory.Exists(full) ? Kit.Button("Open folder", () => Workspace.Core.Platform.OpenPath(full), "link") : null));
        }
        return rows;
    }

    /// <summary>Execution Overview as a table: #, Task, Agent, Status, Time, Files, and a details arrow at the far right.</summary>
    private Control? ExecutionOverview(Session session)
    {
        if (session.Tasks.Count == 0) return null;
        var rows = ExecutionRows(session, id => Workspace.Core.Registry.Get(id)?.Name ?? id);
        var table = Kit.Column(0, TableLine(TableGrid(ExecutionColumns,
            [Cell("#", "caption", "Text2Brush"), Cell("Task", "caption", "Text2Brush"), Cell("Agent", "caption", "Text2Brush"),
             Cell("Status", "caption", "Text2Brush"), Cell("Time", "caption", "Text2Brush"), Cell("Files", "caption", "Text2Brush"), null], header: true), header: true));
        table.Name = "ExecutionTable";
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var key = session.Id + "|" + session.Tasks[index].Id;
            var detail = Wrapped(row.Details, "small");
            var detailHost = new Border { Child = detail, Padding = new Thickness(36, 2, 8, 8), IsVisible = OpenRows.Contains(key) && row.Details.Length > 0 };
            Button? arrow = null;
            if (row.Details.Length > 0)
            {
                arrow = new Button { Name = Ui.Disclosure.ArrowName };
                arrow.Classes.Add("disclosure");
                void Show(bool open)
                {
                    detailHost.IsVisible = open;
                    arrow.Content = Kit.Icon(open ? Icons.ChevronDown : Icons.Chevron, 12, "Text3Brush");
                    arrow.Tag = open ? "open" : "closed";
                    AutomationProperties.SetName(arrow, (open ? "Hide details for " : "Show details for ") + row.Task);
                    AutomationProperties.SetHelpText(arrow, open ? "expanded" : "collapsed");
                }
                Show(detailHost.IsVisible);
                arrow.Click += (_, _) =>
                {
                    Show(!detailHost.IsVisible);
                    if (detailHost.IsVisible) OpenRows.Add(key); else OpenRows.Remove(key);
                };
            }
            var task = Cell(row.Task); ToolTip.SetTip(task, row.Task);
            var line = TableGrid(ExecutionColumns, [Cell(row.Number, "caption", "Text3Brush"), task, Cell(row.Agent, "small", "Text2Brush"),
                Kit.Badge(row.Status, row.Tone), Cell(row.Duration, "caption", "Text2Brush"), Cell(row.Files == 0 ? "–" : row.Files.ToString(), "caption", "Text2Brush"), arrow], header: false);
            var rowBlock = Kit.Column(0, line, detailHost);
            table.Children.Add(TableLine(rowBlock));
        }
        var done = rows.Count(row => row.Tone == Tone.Success);
        return Kit.Column(6, Kit.Row(8, Kit.Text("Execution overview", "subtitle"), Kit.Text($"{done}/{rows.Count} finished", "caption", "Text2Brush")), TableFrame(table));
    }

    /// <summary>Changes table under the Execution Overview. Shows an empty state when nothing changed.</summary>
    private Control? ChangesTable(Session session)
    {
        if (session.Mode != "build" && session.Changes.Count == 0) return null;
        var rows = ChangeRows(session);
        if (rows.Count == 0 && InstalledNote(session) is { } installed) return installed;
        var heading = Kit.Row(8, Kit.Text("Changes", "subtitle"));
        if (rows.Count == 0)
        {
            var empty = Kit.Text("No file changes in this chat.", "small", "Text2Brush");
            empty.Name = "ChangesEmpty";
            return Kit.Column(6, heading, TableFrame(new Border { Child = empty, Padding = new Thickness(12, 10) }));
        }
        var added = session.Changes.Sum(change => change.Added ?? 0);
        var removed = session.Changes.Sum(change => change.Removed ?? 0);
        heading.Children.Add(Kit.Text($"{rows.Count} file{(rows.Count == 1 ? "" : "s")}" + (added + removed > 0 ? $" · +{added:N0} -{removed:N0}" : ""), "caption", "Text2Brush"));
        heading.Children.Add(Kit.Button("Open in Changes", () => Window.ShowChanges(), "link"));
        var table = Kit.Column(0);
        table.Name = "ChangesTable";
        Control RowOf(ChangeRow row)
        {
            // The name is what people look for; the folder it is in stands behind it.
            var cut = row.Path.LastIndexOf('/');
            var name = Cell(cut < 0 || row.Path.Contains(" -> ") ? row.Path : row.Path[(cut + 1)..]);
            var folder = cut < 0 || row.Path.Contains(" -> ") ? null : Cell(row.Path[..cut], "caption", "Text3Brush");
            var path = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { name } };
            if (folder is not null) { Grid.SetColumn(folder, 1); path.Children.Add(folder); }
            ToolTip.SetTip(path, row.Tooltip);
            return TableLine(TableGrid(ChangeColumns, [path, Kit.Badge(row.Status, row.Tone), LinesCell(row.Lines)], header: false));
        }
        // Five files at a time: the rest sit behind one "Show more" button at the bottom of the table.
        foreach (var row in rows.Take(ChangesShownByDefault)) table.Children.Add(RowOf(row));
        if (rows.Count > ChangesShownByDefault)
        {
            var rest = Kit.Column(0);
            const int most = 60;
            foreach (var row in rows.Skip(ChangesShownByDefault).Take(most)) rest.Children.Add(RowOf(row));
            if (rows.Count > ChangesShownByDefault + most) rest.Children.Add(TableLine(Cell($"{rows.Count - ChangesShownByDefault - most} more are in Changes", "small", "Text2Brush")));
            rest.IsVisible = false;
            var more = new Button { Name = "ChangesShowMore", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, MinHeight = 26, Padding = new Thickness(0, 2) };
            more.Classes.Add("subtle");
            void Label()
            {
                more.Content = Kit.Row(6, Kit.Icon(rest.IsVisible ? Icons.ChevronUp : Icons.ChevronDown, 12, "Text3Brush"),
                    Kit.Text(rest.IsVisible ? "Show less" : $"Show {rows.Count - ChangesShownByDefault} more", "caption", "Text2Brush"));
                AutomationProperties.SetName(more, rest.IsVisible ? "Show fewer changed files" : $"Show {rows.Count - ChangesShownByDefault} more changed files");
            }
            more.Click += (_, _) => { rest.IsVisible = !rest.IsVisible; Label(); };
            Label();
            table.Children.Add(rest);
            table.Children.Add(more);
        }
        return Kit.Column(6, heading, TableFrame(table), InstalledNote(session));
    }

    private const int ChangesShownByDefault = 5;

    /// <summary>Added lines in green and removed lines in red; a binary file shows plain text.</summary>
    private static Control LinesCell(string lines)
    {
        var parts = lines.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !parts[0].StartsWith('+')) return Cell(lines, "caption", "Text2Brush");
        var added = Cell(parts[0], "caption", "SuccessBrush");
        var removed = Cell(parts[1], "caption", "DangerBrush");
        return Kit.Row(6, added, removed);
    }

    private Border? _activityHost, _activityBody;
    private Control? _activitySection;
    private string? _activityState;

    /// <summary>
    /// Live activity while agents work. When every agent has finished cleanly it folds away behind the
    /// standard disclosure arrow; failures, partial work and anything waiting on the user stay open.
    /// </summary>
    private Control ActivityHost(Session session)
    {
        if (_activityHost is null)
        {
            _activityBody = new Border { Child = _homeWork };
            _activitySection = Ui.Disclosure.Create(Kit.Text("Activity", "small", "Text2Brush"), _activityBody, "activity", open: true);
            _activityHost = new Border { Child = _activitySection };
        }
        var finishedCleanly = !Workspace.IsRunning && session.Outcome is not null && SessionStatusText.IsSuccessful(session.Status)
            && Workspace.PendingApprovals.Count == 0 && Workspace.Question is null;
        var state = session.Id + "|" + (finishedCleanly ? "done" : "open");
        if (state != _activityState)
        {
            _activityState = state;
            SetActivityOpen(!finishedCleanly);
        }
        return _activityHost;
    }

    private void SetActivityOpen(bool open)
    {
        if (_activitySection is { } section) Ui.Disclosure.SetOpen(section, open);
    }
}
