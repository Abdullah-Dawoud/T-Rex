using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

public sealed record TaskParticipant(string Agent, string Models, double? ActiveSeconds, long? Tokens,
    bool Partial, string Contribution, string State, bool DurationPartial = false, string Providers = "");
public sealed record TaskContributions(TaskParticipant[] Participants, double? ElapsedSeconds,
    bool TimestampEstimate, long? Tokens, bool Partial, bool TimingPartial = false);

/// <summary>A presentation over the accounting owner and observed participants; configuration never creates participation.</summary>
public static class TaskContributionProjection
{
    public static TaskContributions Build(Session session)
    {
        lock (session)
        {
            var snapshot = UsageLedger.Contributions(session);
            var observed = session.Events.Where(item => item.Agent.Length > 0 && item.Kind is
                RuntimeEventKind.AgentStarted or RuntimeEventKind.AgentCompleted or RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted).ToArray();
            var agents = session.Runs.Select(run => run.Agent).Concat(observed.Select(item => item.Agent)).Where(agent => agent.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            var rows = agents.Select(agent =>
            {
                // Append order is execution order; wall clocks can move backwards during fallback.
                var runs = session.Runs.Where(run => run.Agent == agent).ToArray();
                var models = snapshot.Models.Where(row => row.Agent == agent).ToArray();
                var last = runs.LastOrDefault();
                var events = observed.Where(item => item.Agent == agent).ToArray();
                var modelsReported = models.Where(row => row.ModelReported && row.Model.Length > 0).Select(row => row.Model).Distinct().ToArray();
                var duration = runs.Where(run => double.IsFinite(run.Seconds) && run.Seconds > 0).ToArray();
                var tokens = Reported(models.Select(row => row.Usage));
                var partial = models.Length == 0 || models.Any(row => row.Coverage != "Provider report") || snapshot.OmittedRuns > 0;
                // The run's own word, from the one table, so this table and the card cannot drift apart.
                var state = last?.Outcome switch
                {
                    "Running / completion not recorded" => RunOutcomeWords.Incomplete + " · completion not observed",
                    "Ok" or "Unavailable" or "AuthRequired" or "TimedOut" or "Cancelled" or "Interrupted" or "Failed" or "NoResult" or "StartFailed"
                        => Trex.Core.Sessions.RunOutcomeWords.For(last.Outcome),
                    _ => events.LastOrDefault()?.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.SubAgentCompleted ? RunOutcomeWords.Completed : RunOutcomeWords.Incomplete + " · completion not observed",
                };
                var contribution = string.Join(" · ", runs.Select(run => RunWords.Purpose(run.Purpose)).Where(value => value.Length > 0).Distinct().Take(2));
                if (contribution.Length == 0) contribution = session.Tasks.FirstOrDefault(task => task.Agent == agent)?.Title ?? "Observed participation";
                return new TaskParticipant(agent, modelsReported.Length > 0 ? string.Join(" · ", modelsReported.Take(2)) : "Model not reported",
                    duration.Length > 0 ? duration.Sum(run => run.Seconds) : null, tokens, partial, contribution, state,
                    duration.Length != runs.Length || session.DroppedRuns > 0,
                    string.Join(" · ", models.Select(row => row.Provider).Where(value => value.Length > 0).Distinct().Take(2)));
            }).ToArray();
            var timing = TaskTiming.Build(session);
            return new(rows, timing.TotalElapsedSeconds, timing.TimestampEstimate, Reported(snapshot.Models.Select(row => row.Usage)),
                snapshot.OmittedRuns > 0 || snapshot.OmittedEvents > 0 || rows.Any(row => row.Partial || row.Tokens is null),
                timing.Partial && session.Timing is not null);
        }
    }

    private static long? Reported(IEnumerable<UsageReport?> reports)
    {
        var present = reports.Where(report => report?.InputTokens is not null || report?.OutputTokens is not null).ToArray();
        return present.Length == 0 ? null : present.Sum(report => (report!.InputTokens ?? 0) + (report.OutputTokens ?? 0));
    }

    /// <summary>Like <see cref="Duration"/>, but keeps a decimal under one minute (for example "4.5s"). Anything from 60 seconds up reads "1m 20s".</summary>
    public static string Precise(double seconds) => double.IsFinite(seconds) && seconds >= 0 && seconds < 60 ? $"{seconds:0.#}s" : Duration(seconds);

    public static string Duration(double? seconds)
    {
        if (seconds is null || !double.IsFinite(seconds.Value) || seconds < 0) return "duration unavailable";
        var total = (long)Math.Floor(seconds.Value);
        return total < 60 ? total + "s" : total < 3600 ? $"{total / 60}m {total % 60}s" : $"{total / 3600}h {total % 3600 / 60}m";
    }
}

public static class TaskContributionView
{
    private const string Columns = "1.5*,1.6*,1.2*,0.9*,1*,1.5*";

    /// <summary>
    /// The phases in words for a reader. They follow where the request actually was: an invocation running,
    /// planning, waiting on the person, paused, retrying, or queued. One table for the total row and the breakdown.
    /// </summary>
    private static string PhaseText(TaskTimingPhase phase) => phase switch
    {
        TaskTimingPhase.Active => "Active",
        TaskTimingPhase.Orchestration => "Planning",
        TaskTimingPhase.Waiting => "Waiting on you",
        TaskTimingPhase.Paused => "Paused",
        TaskTimingPhase.Recovery => "Retrying",
        TaskTimingPhase.Queue => "Queued",
        _ => phase.ToString(),
    };

    /// <summary>One rectangular table for the whole run: a row per agent, then a total row. No floating cards.</summary>
    public static Control Build(Session session)
    {
        var snapshot = TaskContributionProjection.Build(session);
        var timing = TaskTiming.Build(session);
        var elapsedText = snapshot.ElapsedSeconds is { } elapsed
            ? TaskContributionProjection.Duration(elapsed) + (snapshot.TimestampEstimate ? " (estimated)" : "") + (snapshot.TimingPartial ? " (partial / last checkpoint)" : "")
            : "Unavailable";
        var tokensText = snapshot.Tokens is { } tokens
            ? tokens.ToString("N0") + (snapshot.Partial ? " (partial)" : "") : "Unavailable";

        var phaseParts = new List<string>();
        foreach (var phase in new[] { TaskTimingPhase.Queue, TaskTimingPhase.Orchestration, TaskTimingPhase.Waiting, TaskTimingPhase.Recovery, TaskTimingPhase.Paused })
            if (timing.PhaseSeconds.TryGetValue(phase, out var phaseSeconds) && phaseSeconds > 0)
                phaseParts.Add(PhaseText(phase) + " " + TaskContributionProjection.Duration(phaseSeconds));
        if (timing.RetainedSeconds > 0) phaseParts.Add("Offline gap " + TaskContributionProjection.Duration(timing.RetainedSeconds) + " (estimated)");
        var phaseText = phaseParts.Count > 0 ? string.Join(" · ", phaseParts) : "–";

        var table = Kit.Column(0);
        table.Name = "ExecutionOverviewTable";
        table.Children.Add(Line(Row(true, "Agent / Provider", "Model", "Status", "Elapsed Time", "Tokens", "Orchestration / Queue"), header: true));
        foreach (var row in snapshot.Participants)
        {
            var tone = row.State.StartsWith("Completed", StringComparison.Ordinal) ? Tone.Success
                : row.State.StartsWith("Failed", StringComparison.Ordinal) ? Tone.Warning : Tone.Neutral;
            var agent = Kit.Column(0, Kit.Selectable(row.Agent, "small"), row.Providers.Length > 0 ? Kit.Selectable(row.Providers, "caption", "Text2Brush") : null);
            var badge = Kit.Badge(row.State, tone, selectable: true);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            table.Children.Add(Line(Cells(agent, Cell(row.Models, "small"), badge,
                Cell(TaskContributionProjection.Duration(row.ActiveSeconds) + (row.DurationPartial ? " (partial)" : ""), "small"),
                Cell(row.Tokens is { } rowTokens ? rowTokens.ToString("N0") + (row.Partial ? " (partial)" : "") : "Unavailable", "small"),
                Cell("–", "small", "Text3Brush")), header: false));
        }
        var verification = session.Outcome?.Verification is { Length: > 0 } text ? text : "";
        var total = Cells(Cell("Total", "small", "TextBrush", bold: true), Cell(verification.Length > 0 ? "Verification: " + verification : "", "caption", "Text2Brush"),
            Cell(timing.CompletedAt is { } completed ? "Finished " + completed.ToLocalTime().ToString("g") : "", "caption", "Text2Brush"),
            Cell(elapsedText, "small", "TextBrush", bold: true), Cell(tokensText, "small", "TextBrush", bold: true), Cell(phaseText, "caption", "Text2Brush"));
        table.Children.Add(Line(total, header: false, total: true));
        var frame = new Border { Child = table, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true };
        frame.Res(Border.BorderBrushProperty, "BorderBrush");

        var breakdown = Kit.Column(8, Kit.Selectable(timing.Source, "caption"));
        breakdown.Children.Add(Kit.Selectable("The phases split the elapsed time. Activity that overlaps is counted once. A pause, or a wait for your input, takes precedence even while a parallel call is still open. Each agent's call time is reported separately.", "caption"));
        foreach (var phase in Enum.GetValues<TaskTimingPhase>())
        {
            breakdown.Children.Add(Kit.Selectable(PhaseText(phase) + " · " + (timing.PhaseSeconds.TryGetValue(phase, out var seconds) ? TaskContributionProjection.Duration(seconds) : "not recorded"), "small"));
        }
        breakdown.Children.Add(Kit.Selectable("Retained / offline gap · " + (session.Timing is null ? "not recorded" : TaskContributionProjection.Duration(timing.RetainedSeconds) + " (timestamp estimate)"), "small"));
        breakdown.Children.Add(Kit.Selectable("Recovery is the time T-Rex spends retrying and handing work over. Retries inside the provider, and time spent waiting on tools, stay in call time when nothing separate is reported.", "caption"));
        (string Stage, double Seconds)[] stages;
        lock (session)
            stages = session.Dispatches.Where(call => call.ActiveSeconds > 0)
                .GroupBy(call => call.Purpose.StartsWith("planning", StringComparison.Ordinal) || call.Purpose.StartsWith("plan repair", StringComparison.Ordinal)
                    ? "Planning calls" : call.Purpose.Contains("review", StringComparison.OrdinalIgnoreCase) ? "Review calls" : "Other calls")
                .Select(group => (group.Key, group.Sum(call => call.ActiveSeconds))).ToArray();
        if (stages.Length > 0)
        {
            breakdown.Children.Add(Kit.Selectable("Active time by dispatch type. Parallel calls can overlap.", "caption"));
            foreach (var (stage, seconds) in stages) breakdown.Children.Add(Kit.Selectable(stage + " · " + TaskContributionProjection.Duration(seconds), "small"));
        }
        var operations = RuntimeEvents.Snapshot(session).Where(item => item.Seconds.HasValue
            && item.NativeType is "dispatch_context_timing" or "artifact_validation" or "media_timing").TakeLast(30).ToArray();
        if (operations.Length > 0)
            breakdown.Children.Add(new Expander { Header = "Observed timings", Content = Kit.Column(4, operations.Select(item =>
                (Control)Kit.Selectable(item.Title + $" · {item.Seconds:0.000}s", "caption")).ToArray()) });
        foreach (var row in snapshot.Participants)
            breakdown.Children.Add(Kit.Selectable(row.Agent + " · " + row.State + " · " + row.Contribution, "small"));
        if (timing.Resumed && session.Timing is null)
            breakdown.Children.Add(Kit.Selectable("Resumed chat from an older run: elapsed includes time since the original submission; offline, wait and recovery durations were not recorded separately.", "small", "WarningBrush"));

        var body = Kit.Column(8, Kit.Selectable("Execution overview", "subtitle"), frame,
            new Expander { Header = "Timing breakdown", Content = breakdown, HorizontalAlignment = HorizontalAlignment.Stretch });
        AutomationProperties.SetName(body, "Task contributions");
        return body;
    }

    private static Control Cell(string text, string style, string brush = "TextBrush", bool bold = false)
    {
        var block = Kit.Selectable(text, style, brush);
        block.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        block.VerticalAlignment = VerticalAlignment.Center;
        if (bold) block.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        return block;
    }

    private static Control[] Row(bool header, params string[] labels) => labels.Select(label => Cell(label, "caption", "Text2Brush", bold: true)).ToArray();

    private static Control[] Cells(params Control[] cells) => cells;

    private static Border Line(Control[] cells, bool header, bool total = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), ColumnSpacing = 10, MinHeight = header ? 24 : 32 };
        for (var index = 0; index < cells.Length; index++)
        {
            cells[index].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[index], index);
            grid.Children.Add(cells[index]);
        }
        var line = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, header ? 3 : 5) };
        line.Res(Border.BorderBrushProperty, "BorderBrush");
        if (header || total) line.Res(Border.BackgroundProperty, "Surface2Brush");
        return line;
    }
}
