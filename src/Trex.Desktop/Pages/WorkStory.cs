using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>One thing that was done, in words anyone reads.</summary>
internal sealed record StoryStep(string Icon, string Text, double Seconds, bool Failed, int Times = 1);

/// <summary>
/// What was done for an answer, as a short list a person can read: "Installed PyTorch · 9 min", "Read github.com/...". How T-Rex itself
/// worked (routes, checkpoints, waits, identifiers) is not part of it; that stays in the saved log.
/// </summary>
internal static partial class WorkStory
{
    [GeneratedRegex("""^\s*&?\s*"?(?:[^"\s]*[\\/])?(?<name>[^"\\/\s]+?)(?:\.(?:exe|cmd|bat|ps1))?"?(?=\s|$)""", RegexOptions.IgnoreCase)]
    private static partial Regex Program();

    [GeneratedRegex("""(?:[A-Za-z]:|~|the temporary workspace folder)?(?:[\\/][^\\/"'\s]+){2,}[\\/](?<name>[^\\/"'\s]+)""")]
    private static partial Regex LongPath();

    [GeneratedRegex(@"^(?:python|py)\S*\s+-m\s+")]
    private static partial Regex PythonModule();

    public static string Opening(Session session)
    {
        var summary = ExecutionSummary.Build(session);
        var who = summary.Rows.Select(row => row.Agent).Distinct(StringComparer.Ordinal).ToArray();
        var agents = who.Length switch { 0 => "The agent", 1 => who[0], 2 => who[0] + " and " + who[1], _ => who.Length + " agents" };
        var time = summary.TotalSeconds >= 1 ? " worked for " + Time(summary.TotalSeconds) : " worked on this";
        var end = session.EndedByDenial ? " You said no to a step, so it ended there."
            : session.Status switch
            {
                SessionStatus.Cancelled => " You stopped it before the end.",
                SessionStatus.Failed or SessionStatus.StartFailed => " It did not get to the end.",
                SessionStatus.Interrupted => " It was cut off before the end.",
                SessionStatus.Partial => " Part of it is still open.",
                _ => "",
            };
        return agents + time + "." + end;
    }

    public static string Time(double seconds) => seconds < 60 ? $"{Math.Max(1, (int)seconds)} s" : seconds < 3600 ? $"{(int)(seconds / 60)} min" : $"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min";

    public static IReadOnlyList<StoryStep> Steps(Session session)
    {
        var steps = new List<StoryStep>();
        foreach (var group in HomeLiveProjection.GroupOperations(RuntimeEvents.Snapshot(session)))
        {
            if (Step(group) is not { } step) continue;
            if (steps.Count > 0 && steps[^1].Text == step.Text)
                steps[^1] = steps[^1] with { Times = steps[^1].Times + 1, Seconds = steps[^1].Seconds + step.Seconds, Failed = step.Failed };
            else steps.Add(step);
        }
        return steps;
    }

    private static StoryStep? Step(ActivityGroup group)
    {
        var first = group.Events[0];
        var last = group.Events[^1];
        if (first.Source is RuntimeEventSource.FileWatcher) return null;
        var seconds = Math.Max(0, (last.At - first.At).TotalSeconds);
        var failed = group.Events.Any(item => item.Kind == RuntimeEventKind.Error || item.ExitCode is { } code && code != 0);
        StoryStep Made(string icon, string text) => new(icon, text, seconds, failed);
        var name = first.Title.Split(':')[0].Trim();
        switch (first.Kind)
        {
            case RuntimeEventKind.FileRead:
                var read = group.Events.Where(item => item.Path.Length > 0).Select(item => Path.GetFileName(item.Path.TrimEnd('/', '\\'))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return Made(Icons.File, read.Length == 1 ? "Read " + read[0] : $"Read {Math.Max(read.Length, group.Events.Count)} files");
            case RuntimeEventKind.FileChanged:
                var changed = group.Events.Where(item => item.Path.Length > 0).Select(item => Path.GetFileName(item.Path.TrimEnd('/', '\\'))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return changed.Length == 0 ? null : Made(Icons.Pencil, changed.Length == 1 ? "Changed " + changed[0] : $"Changed {changed.Length} files");
            case RuntimeEventKind.CommandStarted:
                return Made(Icons.Terminal, first.Purpose.Length > 0 ? first.Purpose.TrimEnd('.') : Command(first.Command.Length > 0 ? first.Command : first.Detail));
            case RuntimeEventKind.TestStarted:
                return Made(Icons.Check, "Checked the result");
            case RuntimeEventKind.SubAgentStarted:
                return Made(Icons.Agent, first.Detail.Length > 0 ? "A helper: " + Short(first.Detail.Split('\n')[0]) : "Sent a helper");
            case RuntimeEventKind.ReviewStarted:
                return Made(Icons.Eye, "Reviewed the changes");
            case RuntimeEventKind.McpCall:
                return Made(Icons.Tool, "Used " + Tool(name));
            case RuntimeEventKind.ToolStarted:
                if (name is "Agent" or "Task" or "TodoWrite" or "ToolSearch") return null;
                if (name is "Edit" or "MultiEdit" or "Write" or "NotebookEdit") return Made(Icons.Pencil, "Changed " + Path.GetFileName(first.Path.TrimEnd('/', '\\')));
                if (name is "PowerShell" or "Bash" or "Shell") return Made(Icons.Terminal, Command(first.Detail));
                if (Uri.TryCreate(first.Url.Length > 0 ? first.Url : first.Detail.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    return Made(Icons.Globe, "Read " + Short(uri.Host.Replace("www.", "") + uri.AbsolutePath.TrimEnd('/')));
                if (name.Contains("search", StringComparison.OrdinalIgnoreCase)) return Made(Icons.Search, first.Detail.Length > 0 ? "Searched: " + Short(first.Detail) : "Searched");
                return Made(Icons.Tool, "Used " + Tool(name));
            case RuntimeEventKind.ToolCompleted:
                return Made(Icons.Tool, Short(first.Title));
            default:
                return null;
        }
    }

    /// <summary>"mcp__trex__blender_run" is "blender run".</summary>
    private static string Tool(string name) => name.Split("__", StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Replace('_', ' ').Replace('-', ' ') is { Length: > 0 } plain ? plain : "a tool";

    /// <summary>A command without the folders and the program's full address: what is left is what it does.</summary>
    internal static string Command(string command)
    {
        var line = command.Trim().Split('\n')[0];
        if (line.StartsWith("PowerShell:", StringComparison.Ordinal) || line.StartsWith("Bash:", StringComparison.Ordinal)) line = line[(line.IndexOf(':') + 1)..];
        if (Program().Match(line) is { Success: true } program) line = program.Groups["name"].Value + line[program.Length..];
        line = PythonModule().Replace(line, "");
        line = LongPath().Replace(line, "${name}").Trim();
        return line.Length == 0 ? "Ran a command" : "Ran " + Short(line);
    }

    private static string Short(string text)
    {
        text = Trex.Core.Runtime.Redactor.Redact(text.Trim());
        return text.Length <= 90 ? text : text[..88].TrimEnd() + "…";
    }

    private const int Shown = 8;

    public static Control View(Session session)
    {
        var steps = Steps(session);
        var opening = Kit.Selectable(Opening(session), "body");
        opening.TextWrapping = TextWrapping.Wrap;
        var list = Kit.Column(6);
        AutomationProperties.SetName(list, "What was done");
        Control Row(StoryStep step)
        {
            var text = Kit.Selectable(step.Text + (step.Times > 1 ? $" · {step.Times} times" : "") + (step.Failed ? " · did not work" : ""), "body");
            text.TextWrapping = TextWrapping.Wrap;
            var time = Kit.Text(step.Seconds >= 3 ? Time(step.Seconds) : "", "small", "Text2Brush");
            time.VerticalAlignment = VerticalAlignment.Center;
            var icon = Kit.Icon(step.Icon, 15);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 3, 0, 0);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            Grid.SetColumn(text, 1); Grid.SetColumn(time, 2);
            row.Children.AddRange([icon, text, time]);
            return row;
        }
        foreach (var step in steps.Take(Shown)) list.Children.Add(Row(step));
        if (steps.Count > Shown)
        {
            Button more = null!;
            more = Kit.Button($"Show {steps.Count - Shown} more", () =>
            {
                list.Children.Remove(more);
                foreach (var step in steps.Skip(Shown).Take(200)) list.Children.Add(Row(step));
            }, "link");
            more.HorizontalAlignment = HorizontalAlignment.Left;
            list.Children.Add(more);
        }
        return Kit.Column(12, opening, steps.Count > 0 ? list : null);
    }
}
