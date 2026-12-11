using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// The reading blocks a codex/claude-style activity detail needs: state badges, tool calls collapsed into one block,
/// the command with its output, and the changed files with their line counts. Everything here is derived from what the
/// engine actually recorded; a value it did not report is left out instead of invented.
/// </summary>
internal sealed partial class RuntimeDetailsView
{
    private readonly StackPanel _badges = Kit.Row(6);
    private readonly ContentControl _tools = new(), _changed = new();
    private bool _toolsOpen;

    /// <summary>The session's file changes, so a changed-file chip can carry the real added and removed counts.</summary>
    public IReadOnlyList<FileChange> Changes { get; set; } = [];

    /// <summary>The state badges for a group: Failed, Warning (with its count), Fallback, Completed.</summary>
    public static (string Text, Tone Tone, int Count)[] Badges(ActivityGroup group)
    {
        var badges = new List<(string Text, Tone Tone, int Count)>();
        var failures = group.Events.Count(item => item.Kind == RuntimeEventKind.Error);
        var retries = group.Events.Count(item => item.Kind == RuntimeEventKind.Retry);
        var fallback = group.Events.Count(item => item.State.Contains("fallback", StringComparison.OrdinalIgnoreCase)
            || item.Title.Contains("fallback", StringComparison.OrdinalIgnoreCase));
        var done = group.Events.Any(item => item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.TaskCompleted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.ReviewStarted
            || item is { Kind: RuntimeEventKind.CommandCompleted, ExitCode: 0 });
        if (failures > 0) badges.Add(("Failed", Tone.Danger, failures));
        if (retries > 0) badges.Add(("Warning", Tone.Warning, retries));
        if (fallback > 0) badges.Add(("After a retry", Tone.Warning, fallback));
        if (done && failures == 0) badges.Add((RunOutcomeWords.Completed, Tone.Success, 0));
        return badges.ToArray();
    }

    /// <summary>
    /// The tool calls in a group, one entry per call rather than one per event: a started call and its completion are
    /// the same call. The name is the tool the provider reported; the detail is its path or its own summary.
    /// </summary>
    public static (string Name, string Detail)[] ToolCalls(ActivityGroup group) => group.Events
        .Where(item => item.Kind is RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.McpCall)
        .GroupBy(item => item.NativeId.Length > 0 ? item.NativeId : item.Id, StringComparer.Ordinal)
        .Select(call => call.Last())
        .Select(item => (
            Name: item.NativeType.Length > 0 && item.NativeType != "tool" ? item.NativeType : item.Title,
            Detail: item.Path.Length > 0
                ? item.Path + (item.Detail.Length > 0 && item.Detail != item.Title ? " · " + item.Detail : "")
                : item.Detail != item.Title ? item.Detail : ""))
        .Where(call => call.Name.Length > 0)
        .ToArray();

    /// <summary>What the collapsed tool block reads: the first calls, and how many more there are.</summary>
    public static string ToolSummary(ActivityGroup group)
    {
        var calls = ToolCalls(group);
        var shown = string.Join(" · ", calls.Take(3).Select(call => call.Name));
        return calls.Length > 3 ? shown + " · +" + (calls.Length - 3) + " more" : shown;
    }

    /// <summary>
    /// The changed files this group touched, with the counts the session recorded for them. A path the session has no
    /// change record for is left out: a chip without a real count would be a guess.
    /// </summary>
    public static FileChange[] ChangedFiles(IReadOnlyList<FileChange> changes, ActivityGroup group)
    {
        var touched = group.Events.Where(item => item.Kind == RuntimeEventKind.FileChanged && item.Path.Length > 0)
            .Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (touched.Length == 0) return [];
        return changes.Where(change => touched.Any(path => Same(path, change.Path))).ToArray();

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.EndsWith("/" + b, StringComparison.OrdinalIgnoreCase) || b.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateBlocks(ActivityGroup group)
    {
        _badges.Children.Clear();
        // "Completed" under a line that already says it finished is said twice. Home keeps only the badges that warn.
        foreach (var (text, tone, count) in Badges(group).Where(badge => !_minimal || badge.Tone != Tone.Success))
        {
            _badges.Children.Add(Kit.Badge(text, tone));
            if (count > 1) _badges.Children.Add(Kit.Text(count + "×", "caption", "Text3Brush"));
        }
        _badges.IsVisible = _badges.Children.Count > 0;
        RenderTools(group);
        RenderChanged(group);
    }

    private void RenderTools(ActivityGroup group)
    {
        var calls = ToolCalls(group);
        if (calls.Length < 2) { _tools.Content = null; _tools.IsVisible = false; return; }
        var seconds = group.Events.Sum(item => item.Seconds ?? 0);
        var header = Kit.Row(8, Kit.Text("Using tools", "small"),
            Kit.Text(string.Join(" · ", new[] { group.Representative.Agent, calls.Length + " steps", seconds > 0 ? seconds.ToString("0") + "s" : "" }
                .Where(value => value.Length > 0)), "caption", "Text3Brush"));
        var lines = Kit.Column(6, calls.Select(call => (Control)Kit.Row(8,
            Kit.Text(call.Name, "mono"), Kit.Text(call.Detail, "caption", "Text3Brush"))).ToArray());
        var expander = new TextDisclosure { Header = calls.Length + " tool calls", Content = lines, IsExpanded = _toolsOpen };
        expander.Toggled += open => _toolsOpen = open;
        _tools.Content = Kit.Column(6, header, Kit.Text(ToolSummary(group), "caption", "Text2Brush"), expander);
        _tools.IsVisible = true;
    }

    private void RenderChanged(ActivityGroup group)
    {
        var files = ChangedFiles(Changes, group);
        if (files.Length == 0) { _changed.Content = null; _changed.IsVisible = false; return; }
        var chips = files.Select(Chip).ToArray();
        _changed.Content = Kit.Column(6,
            Kit.Row(8, Kit.Text("Changed " + files.Length + (files.Length == 1 ? " file" : " files"), "small"),
                Kit.Text(string.Join(" · ", new[] { group.Representative.Agent, "You can undo this from Activity" }.Where(value => value.Length > 0)), "caption", "Text3Brush")),
            Kit.Wrap(chips));
        _changed.IsVisible = true;
    }

    private static Control Chip(FileChange file)
    {
        var name = file.Path.Length > 0 ? file.Path : file.OldPath;
        var row = Kit.Row(8, Kit.Text(Path.GetFileName(name), "caption"));
        if (file.Added is { } added) row.Children.Add(Count("+" + added, "SuccessBrush"));
        if (file.Removed is { } removed) row.Children.Add(Count("-" + removed, "DangerBrush"));
        var border = new Border { Child = row, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        border.Res(Border.BackgroundProperty, "Surface2Brush");
        AutomationProperties.SetName(border, name
            + (file.Added is { } a ? " +" + a : "") + (file.Removed is { } r ? "-" + r : ""));
        return border;
    }

    private static TextBlock Count(string text, string brush)
    {
        var block = Kit.Text(text, "mono", brush);
        block.FontWeight = FontWeight.SemiBold;
        return block;
    }
}
