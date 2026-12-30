using System.Text;

namespace Trex.Core.Sessions;

/// <summary>
/// What a request did, for the agent that takes the next message of the chat. A finished answer tells it already. A request that ended without
/// one left only "cancelled" behind, so the next agent looked for everything again and started work over that was half done.
/// </summary>
public static class WorkRecord
{
    private const int Steps = 10, CommandLength = 220, OutputLength = 160;

    /// <summary>How it ended, in words, when there is no answer to pass on.</summary>
    public static string Ending(Session turn, DateTimeOffset now)
    {
        var seconds = turn.Outcome?.Seconds ?? 0;
        var after = seconds >= 1 ? " after " + Span(TimeSpan.FromSeconds(seconds)) : "";
        var running = turn.Outcome?.Reason.Contains("did not confirm", StringComparison.Ordinal) == true ? "" : " What it was running stopped with it.";
        var ago = turn.CompletedAt is { } ended && now > ended ? ", " + Span(now - ended) + " ago" : "";
        return turn.Status switch
        {
            SessionStatus.Cancelled when turn.EndedByDenial => "",
            SessionStatus.Cancelled => $"The person stopped it{after}{ago}, before there was an answer.{running}",
            SessionStatus.Interrupted => $"T-Rex was closed or cut off{after}{ago}, before there was an answer.",
            _ => "",
        };
    }

    /// <summary>The steps of a request that did not end well, the latest last, or "".</summary>
    public static string Of(Session turn)
    {
        RuntimeEvent[] events;
        lock (turn) events = [.. turn.Events];
        var lines = new List<string>();
        var read = new List<string>();
        foreach (var start in events.Where(item => item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.ToolStarted))
        {
            var command = start.Command.Length > 0 ? start.Command : start.Detail;
            var name = start.Title.Split(':')[0].Trim();
            if (start.Kind == RuntimeEventKind.ToolStarted && name is not ("PowerShell" or "Bash" or "Shell"))
            {
                if (Uri.TryCreate(start.Url.Length > 0 ? start.Url : start.Detail.Trim(), UriKind.Absolute, out var page) && page.Scheme is "http" or "https") read.Add(page.AbsoluteUri);
                continue;
            }
            if (command.StartsWith(name + ":", StringComparison.Ordinal)) command = command[(name.Length + 1)..];
            var own = start.NativeId.Length == 0 ? [] : events.Where(item => item.Sequence > start.Sequence && item.NativeId == start.NativeId && item.RunId == start.RunId).ToArray();
            var end = own.LastOrDefault(item => item.Kind is RuntimeEventKind.CommandCompleted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.Error);
            var state = end is null ? "had not finished when the request ended"
                : (end.Kind == RuntimeEventKind.Error || end.ExitCode is { } code && code != 0 ? "failed after " : "reported back after ") + Span(end.At - start.At);
            var output = own.Where(item => item.Kind == RuntimeEventKind.CommandOutput).Select(item => LastLine(item.Detail)).LastOrDefault(line => line.Length > 0) ?? "";
            if (turn.Project.Length > 0) command = command.Replace(turn.Project, ".", StringComparison.OrdinalIgnoreCase);
            lines.Add($"- {start.At.ToLocalTime():HH:mm} {Flat(command, CommandLength)}: {state}" + (output.Length > 0 ? $"; last line: {Flat(output, OutputLength)}" : ""));
        }
        var text = new StringBuilder();
        if (lines.Count > 0)
        {
            text.Append("Commands it ran (recorded by T-Rex");
            if (lines.Count > Steps) text.Append($", the last {Steps} of {lines.Count}");
            text.Append("):\n").AppendJoin('\n', lines.TakeLast(Steps));
        }
        if (read.Count > 0) text.Append(text.Length > 0 ? "\n" : "").Append("Pages it read: ").AppendJoin(", ", read.Distinct().TakeLast(5));
        return Runtime.Redactor.Redact(text.ToString());
    }

    private static string LastLine(string text) => text.Split('\n', '\r').LastOrDefault(line => line.Trim().Length > 0)?.Trim() ?? "";

    private static string Flat(string text, int most)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= most ? flat : flat[..(char.IsHighSurrogate(flat[most - 1]) ? most - 1 : most)] + "...";
    }

    private static string Span(TimeSpan span) => span.TotalDays >= 2 ? $"{(int)span.TotalDays} days" : span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min"
        : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min" : $"{Math.Max(1, (int)span.TotalSeconds)} s";
}
