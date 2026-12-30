using Trex.Core.Downloads;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

public sealed record HomeWorkStep(ActivityGroup Group, string Title, string Summary, bool Milestone, bool Problem)
{
    public string Id => Group.Id;
    public string EventId => Group.Representative.Id;
    public bool Active { get; init; }
}
/// <summary>
/// One run as this surface can show it: agent, provider, model, elapsed and usage, each with an explicit "not reported"
/// state so a provider that reports nothing reads as not reported instead of blank.
/// </summary>
public sealed record HomeRunDetail(string Agent, string Provider, string Model, string Elapsed, string Usage, bool ModelReported)
{
    public const string NotReported = "Not reported";
}

/// <summary>
/// What one request has spent from the moment it was sent: every run's reported tokens added up, the lines the session
/// changed, the time since the send, and the average that follows from the first and the last. A run that reported
/// nothing adds nothing and makes the total partial, so a figure is never completed by a guess.
/// </summary>
public sealed record HomeRequestUsage(long Tokens, long InputTokens, long OutputTokens, decimal? Cost,
    long Added, long Removed, TimeSpan Elapsed, double? TokensPerSecond, bool Partial)
{
    /// <summary>Time the run spent waiting on the person or paused. Already taken out of <see cref="Elapsed"/>, which is working time.</summary>
    public TimeSpan Waited { get; init; }
    public static readonly HomeRequestUsage None = new(0, 0, 0, null, 0, 0, TimeSpan.Zero, null, false);
    public string TokensText => Tokens > 0 ? Tokens.ToString("N0") : "";
    public string RateText => TokensPerSecond is { } rate ? rate.ToString("0.0") : "";
}

public sealed record HomeWorkSnapshot(string State, string Headline, string Agent, string Model, bool Demo,
    HomeWorkStep[] Steps, HomeWorkStep[] Milestones, string CurrentId, int ActiveAgents = 0)
{
    /// <summary>The phase as a value. Screens decide on this, never on <see cref="State"/>: a comparison against a label goes silent when the
    /// label changes, and the screen then simply stops warning. <see cref="WorkflowStage.Unknown"/> is rendered as unknown, not as ordinary.</summary>
    public WorkflowStage Stage { get; init; } = WorkflowStage.Unknown;
    public string[] ActiveAgentNames { get; init; } = [];
    /// <summary>The runs behind this surface, newest last: who ran, on what, for how long, and what it reported.</summary>
    public HomeRunDetail[] Runs { get; init; } = [];
    /// <summary>The narration limitation this session recorded, if any.</summary>
    public string VoiceNotice { get; init; } = "";
    /// <summary>What this request has spent so far, counted from the send.</summary>
    public HomeRequestUsage Usage { get; init; } = HomeRequestUsage.None;
}

/// <summary>A bounded reading projection. All original events and source boundaries remain in Activity.</summary>
public static class HomeLiveProjection
{
    /// <summary>
    /// The files a finished run saved for the person: real files on disk, not scratch files it wrote on the way.
    /// The same test the result card uses, so the headline and the card cannot disagree.
    /// </summary>
    public static int SavedFileCount(Session session) => session.Artifacts.Count(item => item.Kind == ArtifactKind.File && !item.Intermediate && File.Exists(item.Path));

    /// <summary>What the headline says when a finished run saved files: the count, then what to do with them.</summary>
    public static string SavedFilesHeadline(int count) => count == 1 ? "1 file saved, review it below" : $"{count} files saved, review them below";

    public static string Respondent(Session session) => session.Runs.Count == 0 && RuntimeEvents.Snapshot(session).Any(item => item.Source == RuntimeEventSource.Trex && item.State == "production")
        ? "T-Rex local production" : session.Leader.Length > 0 ? session.Leader : "Trex";

    public static string VoiceNotice(Session session) => VoiceNotice(RuntimeEvents.Snapshot(session));

    public static string VoiceNotice(IReadOnlyList<RuntimeEvent> events) => events.FirstOrDefault(item => item.Source == RuntimeEventSource.Trex
        && item.State == "production" && item.Title == "Voice fallback · Jordanian Arabic preset")?.Detail ?? "";

    public static HomeWorkSnapshot Build(Session session, bool live, bool awaitingAction = false, bool stopUnconfirmed = false, DateTimeOffset? now = null)
    {
        var events = RuntimeEvents.Snapshot(session);
        var ended = events.Where(item => (item.NativeId.Length == 0 || item.NativeType == "provider_failure" && item.NativeId == item.RunId)
            && item.Source is RuntimeEventSource.Trex or RuntimeEventSource.Synthetic
            && item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error && (item.ParentId.Length == 0 || item.ParentId == item.RunId))
            .Select(item => (item.RunId, item.Agent)).ToHashSet();
        var awaitingToolApproval = events.Where(item => item.NativeType == "provider_tool_approval").GroupBy(item => item.RunId)
            .Where(group => group.Last().State == "Waiting").Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var active = live ? events.Where(item => item.Kind == RuntimeEventKind.AgentStarted && item.RunId.Length > 0
            && !ended.Contains((item.RunId, item.Agent)) && !awaitingToolApproval.Contains(item.RunId)).ToArray() : [];
        var (stage, state) = awaitingAction && live && active.Length == 0
            ? (WorkflowStage.Waiting, "Waiting")
            : WorkflowPhase.Describe(session, events, live);
        var animating = live && session.Status == SessionStatus.Running && state is not ("Waiting" or "Paused" or "Queued");
        var activeRuns = active.Select(item => item.RunId).ToHashSet(StringComparer.Ordinal);
        var steps = TimelineGroups(events)
            .Select(group => Step(group) with
            {
                Active = IsActive(group.Representative, animating, activeRuns),
            }).ToArray();
        var current = steps.LastOrDefault();
        if (active.Length > 0)
        {
            current = steps.LastOrDefault(item => item.Active && item.Group.Representative.Kind is not (RuntimeEventKind.AgentStarted or RuntimeEventKind.DownloadChanged))
                ?? steps.LastOrDefault(item => item.Group.Events.Any(value => activeRuns.Contains(value.RunId))) ?? current;
        }
        var production = events.LastOrDefault(item => item.Kind == RuntimeEventKind.Status && item.Source == RuntimeEventSource.Trex && item.State == "production");
        // Only a finished run is asked about its files, so the disk check happens once per finished run and not on every tick.
        var savedFiles = state == WorkflowPhase.Finished ? SavedFileCount(session) : 0;
        // The sentence for the stage comes from one function a test can ask, and the arms it leaves to the run's own
        // evidence stay here: a working run shows the step it is on rather than a generic line.
        var headline = awaitingAction && active.Length > 0 && stage == WorkflowStage.Working ? "An approval is pending while other work continues"
            : stage == WorkflowStage.Working && production is not null ? production.Title
            : WorkflowPhaseHeadline.For(stage, stopUnconfirmed, savedFiles) is { Length: > 0 } phaseHeadline ? phaseHeadline
            : current?.Title ?? (live ? "Preparing the next step" : "Task activity");
        var actor = current?.Group.Representative;
        var start = events.LastOrDefault(item => item.Kind == RuntimeEventKind.AgentStarted && (actor is null || item.RunId == actor.RunId));
        var agent = actor?.Agent.Length > 0 ? actor.Agent : start?.Agent ?? "";
        var model = "";
        lock (session)
        {
            var run = session.Runs.LastOrDefault(item => start is not null && actor?.Agent == start.Agent && item.RunId == start.RunId && item.Agent == start.Agent && item.ModelReported);
            if (run is not null) model = run.Model;
        }
        if (production is not null && start is null) { agent = "T-Rex local production"; model = "Local narration and illustrated scenes"; }
        // A phase nobody taught this screen about says so, instead of borrowing the headline of the last step and reading as fine.
        if (stage == WorkflowStage.Unknown) headline = WorkflowPhase.Unrecognised;
        var milestones = steps.Where(item => item.Milestone && item.Id != current?.Id).TakeLast(2).ToArray();
        var activeNames = active.Select(item => item.Agent).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        return new(state, headline, agent, model, events.Any(item => item.Source == RuntimeEventSource.Synthetic), steps, milestones, current?.Id ?? "", activeNames.Length)
            { Stage = stage, ActiveAgentNames = activeNames, Runs = Runs(session, activeRuns), VoiceNotice = VoiceNotice(events), Usage = RequestUsage(session, now ?? DateTimeOffset.UtcNow) };
    }

    /// <summary>
    /// What the request has spent since it was sent: the runs' reported tokens added up, the lines the session changed,
    /// and the average over the elapsed time. A run that reported no usage leaves the total partial rather than counting
    /// as zero, and no rate is shown until there is something to divide.
    /// </summary>
    internal static HomeRequestUsage RequestUsage(Session session, DateTimeOffset now)
    {
        lock (session)
        {
            long input = 0, output = 0, added = 0, removed = 0;
            decimal? cost = null;
            var partial = false;
            // A session is the chat; the request on screen is what these totals are about. Runs from earlier requests in
            // the same chat are history, and counting them made the panel show the previous run's tokens beside this one's.
            var boundary = session.CurrentRequestStartedAt;
            var requestRuns = boundary is { } from ? session.Runs.Where(run => run.At >= from).ToList() : session.Runs.ToList();
            foreach (var run in requestRuns)
            {
                if (run.Usage is not { } usage) { partial = true; continue; }
                if (usage.IsPartialAggregate || usage.InputTokens is null && usage.OutputTokens is null) partial = true;
                input += usage.InputTokens ?? 0;
                output += usage.OutputTokens ?? 0;
                if (usage.CostUsd is { } reported) cost = (cost ?? 0) + reported;
            }
            foreach (var change in session.Changes)
            {
                added += change.Added ?? 0;
                removed += change.Removed ?? 0;
            }
            // The clock is the request's: from its start to now while it runs, and to the last run's own end once it settles,
            // so the settled figure is the same span the execution summary measures.
            // RunRecord.At is stamped when the record is written, which is when the run ENDED. Adding the run's own Seconds on top counted the
            // run twice (an interrupted chat with 17.5 s of work read 00:35). Its end is At.
            var settledAt = requestRuns.Count > 0 && requestRuns[^1].Seconds > 0
                ? requestRuns[^1].At : (DateTimeOffset?)null;
            // While the request is still live (the ledger is running and not completed) the clock ends now, not at the last finished run: a run
            // that ended while the next one waits on an approval left the figure frozen at that run's end, and "Waited on you" was capped by
            // it (00:16 at 28 s and still 00:16 at 88 s on the tester's screen).
            var live = session.Timing is { CompletedAt: null, RunningStamp: not null };
            // A record nothing is running and with no finished run ends where the ledger last observed it, not at "now": a stopped chat's clock does not run on.
            if (!live && settledAt is null && session.Timing is { } stopped && stopped.LastObservedAt > (boundary ?? session.CreatedAt)) settledAt = stopped.LastObservedAt;
            // A request that ended by the person's Stop or by finishing ends where the ledger closed it. The last run record is written when that run
            // ENDS, which for a run parked on an approval is long before the person answers: taking the request's end from it cut a 43 s request
            // to 10 s and the 32 s wait was capped to the same 10. A request cut by a crash is not closed by the person, so its restart-time
            // stamp is never an end.
            if (!live && session.Status != Trex.Core.Sessions.SessionStatus.Interrupted && session.Timing is { CompletedAt: { } closed } && closed > (settledAt ?? boundary ?? session.CreatedAt)) settledAt = closed;
            var elapsed = (live ? now : settledAt ?? now) - (boundary ?? session.CreatedAt);
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            // Working time, not wall time: the clock the person reads excludes the time the run spent waiting on them (an approval, an
            // answer) or paused. The ledger already records those phases; the header, the stats column and the disclosure all read this
            // one value, so "Completed in 5 min 50 s" can no longer describe 17 seconds of work and 5 minutes of deciding.
            var exempt = session.Timing is null ? 0 : Trex.Core.Sessions.TaskTiming.Build(session).PhaseSeconds
                .Where(pair => pair.Key is Trex.Core.Sessions.TaskTimingPhase.Waiting or Trex.Core.Sessions.TaskTimingPhase.Paused).Sum(pair => pair.Value) - session.RequestExemptBaselineSeconds;
            var waited = TimeSpan.FromSeconds(Math.Min(Math.Max(0, exempt), elapsed.TotalSeconds));
            var working = elapsed - waited;
            elapsed = working;
            var tokens = input + output;
            var rate = tokens > 0 && elapsed.TotalSeconds >= 1 ? tokens / elapsed.TotalSeconds : (double?)null;
            return new(tokens, input, output, cost, added, removed, elapsed, rate, partial) { Waited = waited };
        }
    }

    /// <summary>
    /// The runs behind the surface: the active ones while work runs, otherwise the most recent. Every field says
    /// "not reported" when the agent did not report it, so a blank is never mistaken for a value.
    /// </summary>
    internal static HomeRunDetail[] Runs(Session session, IReadOnlySet<string> activeRuns)
    {
        lock (session)
        {
            var runs = session.Runs.Where(run => activeRuns.Count > 0 ? activeRuns.Contains(run.RunId) : true).TakeLast(4).ToArray();
            return runs.Select(run => new HomeRunDetail(
                run.Agent.Length > 0 ? run.Agent : "Unknown agent",
                run.Provider.Length > 0 ? run.Provider : HomeRunDetail.NotReported,
                run.ModelReported && run.Model.Length > 0 ? run.Model : HomeRunDetail.NotReported,
                run.Seconds > 0 ? TaskContributionProjection.Duration(run.Seconds) : "",
                Usage(run.Usage),
                run.ModelReported && run.Model.Length > 0)).ToArray();
        }

        static string Usage(Trex.Core.Agents.UsageReport? usage)
        {
            if (usage is null) return HomeRunDetail.NotReported;
            var parts = new List<string>();
            if (usage.InputTokens is { } input) parts.Add($"{input:N0} in");
            if (usage.OutputTokens is { } output) parts.Add($"{output:N0} out");
            // The same words the Usage view uses: a reported zero says it was reported, and an unreported cost is not a zero.
            if (usage.CostUsd is not null) parts.Add(Trex.Core.Agents.ProviderUsage.Cost(usage));
            return parts.Count == 0 ? HomeRunDetail.NotReported : string.Join(" · ", parts);
        }
    }

    internal static IReadOnlyList<ActivityGroup> TimelineGroups(IReadOnlyList<RuntimeEvent> events)
    {
        var pendingWaits = RuntimeEvents.PendingWaits(events).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        // A recovery step is a Status event that explains a stopped, quiet or resumed call, so it stays visible while the rest of the status
        // noise stays hidden. The set lives in RuntimeEvents, so the engine and this list cannot disagree about what a recovery step is.
        var visible = events.Where(item => RuntimeEvents.IsRecoveryStep(item) || pendingWaits.Contains(item.Id) || item.Kind is not (RuntimeEventKind.Status or RuntimeEventKind.UsageUpdated
            or RuntimeEventKind.SkillUsed or RuntimeEventKind.MemoryRead or RuntimeEventKind.TeamSelected or RuntimeEventKind.RequestStarted)).ToArray();
        return Collapse(GroupOperations(visible).Where(group => group.Events.Any(item => item.Kind != RuntimeEventKind.CommandOutput))).ToArray();
    }

    /// <summary>
    /// Consecutive retries of the same kind on the same run are one step carrying the attempt count, not N identical rows. A different run,
    /// task or native type starts a new row, and the order of the steps is kept.
    /// </summary>
    private static List<ActivityGroup> Collapse(IEnumerable<ActivityGroup> groups)
    {
        var collapsed = new List<ActivityGroup>();
        foreach (var group in groups)
        {
            var first = group.Events[0];
            if (first.Kind == RuntimeEventKind.Retry && collapsed.Count > 0 && collapsed[^1].Events[0] is { Kind: RuntimeEventKind.Retry } previous
                && previous.RunId == first.RunId && previous.TaskId == first.TaskId && previous.NativeType == first.NativeType)
            {
                collapsed[^1] = collapsed[^1] with { Events = collapsed[^1].Events.Concat(group.Events).ToArray() };
                continue;
            }
            collapsed.Add(group);
        }
        return collapsed;
    }

    private static bool IsActive(RuntimeEvent item, bool animating, HashSet<string> activeRuns)
    {
        if (!animating) return false;
        if (item.Kind == RuntimeEventKind.DownloadChanged)
            return Enum.TryParse<DownloadState>(item.State, out var state) && state != DownloadState.Queued && DownloadManager.IsActive(state);
        return activeRuns.Contains(item.RunId) && item.Kind is RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted
            or RuntimeEventKind.CommandStarted or RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall or RuntimeEventKind.TestStarted;
    }

    internal static IReadOnlyList<ActivityGroup> GroupOperations(IReadOnlyList<RuntimeEvent> events)
    {
        var groups = new List<(string Category, string Title, List<RuntimeEvent> Events)>();
        var open = new Dictionary<(string Session, string Run, string Task, string Parent, string Agent, string Provider, string Model, RuntimeEventSource Source, string Native), int>();
        foreach (var group in ActivityProjection.Build(events))
        {
            var first = group.Events[0];
            var agentRun = first.Kind is RuntimeEventKind.AgentStarted or RuntimeEventKind.AgentCompleted;
            var nativeId = agentRun ? first.RunId : first.NativeId;
            var key = (first.SessionId, first.RunId, first.TaskId, agentRun ? "" : first.ParentId, first.Agent, first.Provider,
                agentRun ? "" : first.Model, first.Source, nativeId);
            if (nativeId.Length > 0 && open.TryGetValue(key, out var index) && Matches(groups[index].Events[0].Kind, first.Kind))
            {
                groups[index].Events.AddRange(group.Events);
                if (first.Kind != RuntimeEventKind.DownloadChanged
                    && (first.Kind != RuntimeEventKind.CommandOutput || group.Events.Any(item => item.Kind == RuntimeEventKind.CommandCompleted))) open.Remove(key);
                continue;
            }
            if (nativeId.Length > 0 && group.Representative.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall
                or RuntimeEventKind.TestStarted or RuntimeEventKind.AgentStarted or RuntimeEventKind.SubAgentStarted or RuntimeEventKind.DownloadChanged)
                open.TryAdd(key, groups.Count);
            groups.Add((group.Category, group.Title, new List<RuntimeEvent>(group.Events)));
        }
        return groups.Select(group => new ActivityGroup(group.Category, group.Title, group.Events.ToArray())).ToArray();

        static bool Matches(RuntimeEventKind start, RuntimeEventKind next) => next == RuntimeEventKind.Error || (start, next) switch
        {
            (RuntimeEventKind.CommandStarted, RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted) => true,
            (RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall, RuntimeEventKind.ToolCompleted) => true,
            (RuntimeEventKind.TestStarted, RuntimeEventKind.TestCompleted) => true,
            (RuntimeEventKind.AgentStarted, RuntimeEventKind.AgentCompleted) => true,
            (RuntimeEventKind.SubAgentStarted, RuntimeEventKind.SubAgentCompleted) => true,
            (RuntimeEventKind.DownloadChanged, RuntimeEventKind.DownloadChanged) => true,
            _ => false,
        };
    }

    internal static HomeWorkStep Step(ActivityGroup group)
    {
        var item = group.Representative;
        var kind = group.Events[0].Kind;
        var reported = item.Source is not (RuntimeEventSource.Trex or RuntimeEventSource.FileWatcher);
        var count = group.Events.Where(value => value.Path.Length > 0).Select(value => value.Path).Distinct(StringComparer.Ordinal).Count();
        // An error step keeps the name of the step that failed. "A step needs attention" on its own told a person that something
        // was wrong and nothing about what, so the row is named after the failing step and the reason follows underneath.
        var attention = item.Title.Length > 0 ? item.Title : "A step needs attention";
        var title = RuntimeEvents.IsRecoveryStep(item) || item.NativeType == "scheduler_wait" ? item.Title : item.Kind == RuntimeEventKind.Error ? attention : kind switch
        {
            RuntimeEventKind.FileRead => "Inspecting the project",
            RuntimeEventKind.FileChanged => "Updating the project",
            RuntimeEventKind.TestStarted or RuntimeEventKind.TestCompleted => "Checking the result",
            RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandOutput or RuntimeEventKind.CommandCompleted =>
                item.State == "Blocked" ? "Command blocked" : item.Kind == RuntimeEventKind.CommandCompleted ? "Command finished" : "Running a command",
            RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall or RuntimeEventKind.ToolCompleted => item.Kind == RuntimeEventKind.ToolCompleted ? "Tool response received" : "Using a tool",
            RuntimeEventKind.PlanCreated => "Planning the work",
            RuntimeEventKind.ReviewStarted => "Reviewing the changes",
            RuntimeEventKind.ReviewFinding => "Review finding",
            RuntimeEventKind.Error => attention,
            RuntimeEventKind.Retry => "Recovery update",
            RuntimeEventKind.ApprovalRequired => item.Title,
            RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted => "Parallel work",
            RuntimeEventKind.TaskCompleted => "Task result recorded",
            RuntimeEventKind.AgentCompleted => "Agent finished",
            RuntimeEventKind.AgentStarted => item.Agent.Length > 0 ? item.Agent + " started working" : "Agent started working",
            RuntimeEventKind.DownloadChanged => ActivityProjection.DisplayTitle(group),
            _ => "Starting work",
        };
        var problem = group.Events.Any(value => value.Kind is RuntimeEventKind.Error or RuntimeEventKind.ReviewFinding || value.ExitCode is > 0
            || value is { Kind: RuntimeEventKind.CommandCompleted, State: "Blocked" } || value is { Kind: RuntimeEventKind.Status, State: "Failed" })
            || item is { Kind: RuntimeEventKind.DownloadChanged, State: nameof(DownloadState.Failed) };
        var summary = kind switch
        {
            // The reason the step stopped, said under the step's own name. Without it the row named a problem and gave no cause.
            RuntimeEventKind.Error when item.Detail.Length > 0 => item.Detail,
            RuntimeEventKind.Error when item.State.Length > 0 => item.State == "Failed" ? "" : item.State,
            RuntimeEventKind.Error => "",
            RuntimeEventKind.CommandCompleted or RuntimeEventKind.CommandStarted when item.State == "Blocked" => "Provider denied permission before execution",
            RuntimeEventKind.Status when RuntimeEvents.IsRecoveryStep(item) => item.Detail,
            RuntimeEventKind.Retry when group.Events.Count > 1 => $"{group.Events.Count} attempts",
            RuntimeEventKind.FileRead when count > 0 => $"{count} file{(count == 1 ? "" : "s")} {(reported ? "reported read" : "inspected")}",
            RuntimeEventKind.FileChanged when count > 0 => $"{count} file change{(count == 1 ? "" : "s")}{(reported ? " reported" : " observed")}",
            // An exit code is for developers, and zero is not news (finding 222). A failure says so in words; the
            // code itself stays in the detail where a developer can read it.
            _ when item.ExitCode is 0 => "",
            _ when item.ExitCode is not null => reported ? "Reported a failure" : "The command failed",
            _ when item.Kind == RuntimeEventKind.TestCompleted => "Test completion reported; pass count unavailable",
            _ when item.Kind == RuntimeEventKind.ToolCompleted => "Completion reported",
            _ => "",
        };
        var milestone = !problem && (kind is RuntimeEventKind.FileRead or RuntimeEventKind.FileChanged or RuntimeEventKind.PlanCreated
            || item is { Kind: RuntimeEventKind.DownloadChanged, State: nameof(DownloadState.Ready) or nameof(DownloadState.Installed) }
            || item.Kind is RuntimeEventKind.CommandCompleted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.TestCompleted
                or RuntimeEventKind.AgentCompleted or RuntimeEventKind.SubAgentCompleted or RuntimeEventKind.TaskCompleted);
        return new(group, title, summary, milestone, problem);
    }
}

/// <summary>
/// The clock behind the live indicator. It advances between events, which is the point: a provider that thinks for a
/// minute, or a command that prints nothing for a minute, must still show time moving, and quiet must read as quiet
/// rather than as finished. Kept separate from the control so the acceptance check can drive it without a window.
/// </summary>
public sealed class LiveActivityClock
{
    /// <summary>Quiet for longer than this reads as stalled. Defaults to the engine's own silence limit.</summary>
    public TimeSpan QuietAfter { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The threshold for a settings value, clamped the way the engine clamps it. Zero means the person turned the
    /// silence limit off, so nothing is ever reported as stalled.
    /// </summary>
    public static TimeSpan StallAfter(int stallMinutes) =>
        stallMinutes <= 0 ? TimeSpan.MaxValue : TimeSpan.FromMinutes(Math.Clamp(stallMinutes, 1, 720));

    /// <summary>When inactivity monitoring is off, nothing is ever declared stalled.</summary>
    public bool MonitorInactivity { get; set; } = true;

    private DateTimeOffset? _since, _last;

    /// <summary>Elapsed time for the work in progress; zero while nothing runs.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>Whether the run has been quiet long enough to read as stalled.</summary>
    public bool Stalled { get; private set; }

    /// <summary>How long the run has been quiet; zero while it is reporting.</summary>
    public TimeSpan QuietFor { get; private set; }

    /// <summary>Called on every refresh and every tick: starts the clock when work begins, stops it when work ends.</summary>
    public void Work(bool working, DateTimeOffset now)
    {
        if (!working) { _since = _last = null; Elapsed = TimeSpan.Zero; Stalled = false; QuietFor = TimeSpan.Zero; return; }
        _since ??= now;
        _last ??= now;
        Elapsed = now - _since.Value;
        QuietFor = now - _last.Value;
        // The setting decides, not the constant: a person who allowed ten minutes is never told at twenty seconds that
        // the run has stalled, and with monitoring off it is never said at all.
        // One threshold, the same property the settings path writes: a second copy of it is how a surface ends up judging
        // quiet by a default nobody set.
        Stalled = MonitorInactivity && QuietAfter != Timeout.InfiniteTimeSpan && QuietFor > QuietAfter;
    }

    /// <summary>An event arrived, so the run is not quiet any more. The elapsed clock keeps counting.</summary>
    public void Event(DateTimeOffset now)
    {
        if (_since is not null) _last = now;
        Stalled = false;
        QuietFor = TimeSpan.Zero;
    }
}

/// <summary>Conversation progress with one evidence destination and a bounded semantic timeline.</summary>
public sealed partial class HomeLiveView : UserControl
{
    /// <summary>The live timeline realises at most this many rows; older steps stay available behind "show all".</summary>
    public const int RealisedRowLimit = 40;
    private readonly MainWindow _window;
    private readonly Action _changed;
    // The answer the person asked for. It is the reason the run exists, so it sits at the top of the column, under the
    // headline, and nothing else is allowed to occupy that space while it arrives.
    private readonly LiveMarkdown _answer = new();
    private readonly SelectableTextBlock _headline = Kit.Selectable("", "small"), _byline = Kit.Selectable("", "caption"), _demo = Kit.Selectable("Demo evidence · no live execution implied", "caption");
    private readonly SelectableTextBlock _voiceNotice = Kit.Selectable("", "small");
    private readonly StackPanel _timeline = Kit.Column(2);
    // The work before each message the person sent meanwhile, with that message. The steps and text after the last one stand in _timeline and _answer.
    private readonly StackPanel _earlier = Kit.Column(10);
    private readonly Dictionary<string, LiveMessageView> _messages = new(StringComparer.Ordinal);
    private LiveMessage[] _placed = [];
    private readonly Border _dot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusState = Kit.Text("", "small", "TextBrush"), _statusStep = Kit.Text("", "caption", "Text2Brush"),
        _statusClock = Kit.Text("", "mono", "Text3Brush"), _statusMeta = Kit.Text("", "caption", "Text3Brush");
    private readonly StackPanel _status = Kit.Column(2), _runs = Kit.Column(2);
    private readonly RunningWorkView _commands;
    private readonly Button _more;
    private readonly TextBlock _moreText;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string _runsKey = "", _stepElapsed = "", _moreLabel = "";
    private readonly LiveActivityClock _liveClock = new();
    private bool _showAll, _statusQuiet;
    private readonly ContentControl _attention = new();
    private readonly ContentControl _inlineEvidence = new();
    /// <summary>
    /// The opened step's detail hangs under its line, stepped in to the right behind a thin guide rule, the way a
    /// professional agent's log nests output under the line that made it. No box and no background around it.
    /// </summary>
    private readonly Border _inlineHost = new() { Margin = new Thickness(6, 2, 0, 8), Padding = new Thickness(14, 2, 0, 2), BorderThickness = new Thickness(2, 0, 0, 0) };
    /// <summary>The running T-Rex under the last line: the run is alive while it runs.</summary>
    private readonly RunningDino _dino = new() { Margin = new Thickness(2, 6, 0, 0), IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _toggle;
    private readonly TextShimmer _shimmer;
    private string _headlineBrush = "TextBrush";
    private bool _working;
    private readonly Dictionary<string, TimelineRow> _rows = new();
    private HomeWorkSnapshot? _snapshot;
    private (Session Session, long Sequence, SessionStatus Status, bool IsRunning, bool AwaitingAction)? _projectionKey;
    private string? _sessionId, _inspectedGroup, _inspectedEvent;
    public bool DetailsOpen => _timeline.IsVisible;
    public event Action<string, bool>? DisclosureChanged;

    public HomeLiveView(MainWindow window, Action changed)
    {
        _window = window; _changed = changed;
        _liveClock.QuietAfter = LiveActivityClock.StallAfter(window.Workspace.Settings.TimeLimits.StallMinutes);
        AutomationProperties.SetName(this, "Live work");
        _headline.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetName(_voiceNotice, "Narration voice limitation");
        _toggle = Kit.Button(DetailedLabel(window.Workspace.Settings.ShowDetailedActivity), ToggleDetails, "link");
        _more = Kit.Button("", ToggleShowAll, "link");
        _moreText = (TextBlock)_more.Content!;
        _more.IsVisible = false;
        _shimmer = new TextShimmer(this);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8 };
        line.Children.Add(_dot);
        var current = Kit.Row(6, _statusState, _statusStep);
        Grid.SetColumn(current, 1); line.Children.Add(current);
        Grid.SetColumn(_statusClock, 3); line.Children.Add(_statusClock);
        _status.Children.Add(line);
        _status.Children.Add(_statusMeta);
        _status.IsVisible = false;
        _runs.IsVisible = false;
        _answer.IsVisible = false;
        _inlineHost.Child = _inlineEvidence;
        _inlineHost.Res(Border.BorderBrushProperty, "BorderBrush");
        AutomationProperties.SetName(_dino, "Working");
        _commands = new RunningWorkView(() => _working ? window.Workspace.RunningCommands : [], window.Workspace.StopRunningCommand) { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6) };
        _commands.Bind(WidthProperty, new Avalonia.Data.Binding("Bounds.Width") { Source = this });
        Content = Kit.Column(6, _headline, _byline, _earlier, _answer, _demo, _voiceNotice, _status, _commands, _runs, _attention, _toggle, _more, _timeline, _dino);
        _headline.Res(TextBlock.ForegroundProperty, _headlineBrush);
        _dot.Res(Border.BackgroundProperty, "Text3Brush");
        _tick.Tick += (_, _) => Tick();
        AttachedToVisualTree += (_, _) => { RefreshHighlight(); if (_working) _tick.Start(); };
        DetachedFromVisualTree += (_, _) => _tick.Stop();
        ActualThemeVariantChanged += (_, _) => RefreshHighlight();
    }

    /// <summary>The control's own words: which view is on now, not which one a click would get.</summary>
    internal static string DetailedLabel(bool open) => open ? "Detailed activity: on" : "Detailed activity: off";

    public void ToggleDetails()
    {
        _timeline.IsVisible = !_timeline.IsVisible;
        if (_sessionId is { } id) DisclosureChanged?.Invoke(id, DetailsOpen);
        // The choice is theirs from now on, on every chat, not a decision this view makes for them each time it opens.
        if (_window.Workspace.Settings.ShowDetailedActivity != DetailsOpen)
        {
            _window.Workspace.Settings.ShowDetailedActivity = DetailsOpen;
            _window.Workspace.SaveSettings();
        }
        _toggle.Content = DetailedLabel(DetailsOpen);
        foreach (var view in _messages.Values) view.Steps.IsVisible = DetailsOpen;
        UpdateRows(); RefreshInlineEvidence(); RefreshHighlight(); _changed();
    }

    /// <summary>Set before a refresh: the stop has gone unconfirmed past the window, so the words change and nothing is closed on the person's behalf.</summary>
    public bool StopUnconfirmed { get; set; }

    public void Refresh()
    {
        var workspace = _window.Workspace;
        if (workspace.Session is not { } session) { IsVisible = false; _working = false; RefreshHighlight(); return; }
        if (_sessionId != session.Id)
        {
            _sessionId = session.Id;
            _inspectedGroup = _inspectedEvent = null;
            _inlineEvidence.Content = null;
            _rows.Clear();
            _timeline.Children.Clear();
            _messages.Clear();
            _earlier.Children.Clear();
            _placed = [];
            // A chat opens on the view this person last chose. It used to force the detailed tree on for everyone, which
            // is the wall of internal text the trial rejected; the toggle is still there for anyone who wants it.
            _timeline.IsVisible = workspace.Settings.ShowDetailedActivity;
            _toggle.Content = DetailedLabel(_timeline.IsVisible);
        }
        IsVisible = true;
        // Approvals are counted for this chat only: an approval from another chat is not something to look for under this one.
        var mine = workspace.PendingApprovals.Count(item => item.SessionId == session.Id);
        var elsewhere = workspace.PendingApprovals.Count - mine;
        var awaitingAction = workspace.Question is not null || mine > 0;
        var key = (session, session.EventSequence, session.Status, workspace.IsRunning, awaitingAction);
        var projectionChanged = key != _projectionKey;
        if (projectionChanged)
        {
            _projectionKey = key;
            _snapshot = HomeLiveProjection.Build(session, workspace.IsRunning, awaitingAction, StopUnconfirmed);
            _voiceNotice.Text = HomeLiveProjection.VoiceNotice(session);
            _voiceNotice.IsVisible = _voiceNotice.Text.Length > 0;
        }
        var snapshot = _snapshot!;
        _headline.Text = snapshot.State + " · " + snapshot.Headline;
        // Finding 20: decided on the stage, not on the words. The fallback used to be the ordinary brush, so a failed run whose phase word
        // changed lost its warning and the screen simply stopped warning. An unrecognised phase is warned about too.
        var headlineBrush = WorkflowPhase.IsFailure(snapshot.Stage) || snapshot.Stage == WorkflowStage.Unknown ? "WarningBrush" : "TextBrush";
        if (_headlineBrush != headlineBrush)
        {
            _headlineBrush = headlineBrush;
            _headline.Res(TextBlock.ForegroundProperty, headlineBrush);
        }
        _working = workspace.IsRunning && session.Status == SessionStatus.Running && snapshot.State is not ("Waiting" or "Paused" or "Queued");
        SyncClockLimits();
        _liveClock.Work(_working, Clock.GetUtcNow());
        if (projectionChanged) _liveClock.Event(Clock.GetUtcNow());
        if (_working) { if (!_tick.IsEnabled) _tick.Start(); } else _tick.Stop();
        _dino.IsVisible = _working;
        _dino.Running = _working;
        RefreshByline(snapshot);
        projectionChanged |= RefreshMessages(session);
        RefreshAnswer(session);
        RefreshStatus(snapshot, projectionChanged);
        _demo.IsVisible = snapshot.Demo;
        var warning = ApprovalLine(mine, elsewhere, workspace.Question is not null);
        if ((_attention.Content as TextBlock)?.Text != warning)
            _attention.Content = warning.Length > 0 ? Kit.Selectable(warning, "small") : null;
        _attention.IsVisible = warning.Length > 0;
        if (projectionChanged)
        {
            UpdateRows();
            RefreshInlineEvidence();
        }
        // The highlight follows the tick as well as the event stream: a quiet provider must not look like a stopped one.
        RefreshHighlight();
        _changed();
    }

    /// <summary>
    /// The answer itself, as it arrives. The engine keeps the text a call streamed until the next call starts, so the same
    /// block serves a run that is still talking and a run that has finished: the person sees the words appear rather than
    /// waiting for a summary of tokens and timings.
    /// </summary>
    private void RefreshAnswer(Session session)
    {
        string written;
        lock (session) written = LiveMessage.Since(session.LiveMessages, session.PartialResponse);
        // Provider text arrives with its terminal colour and cursor sequences. They are instructions to a terminal, not
        // words, and this is the one place the answer reaches the screen, so no surface can inherit them.
        var answer = Trex.Core.Runtime.Redactor.StripAnsi(written).Trim();
        // What agents hand to T-Rex at the end of a call is for T-Rex; the person gets it as the result.
        if (HandOver().Match(answer) is { Success: true } form) answer = answer[..form.Index].TrimEnd();
        // The finished answer stands below, with its files. Saying it here as well would print it twice.
        if (!_working && _placed.Length > 0 && session.Outcome?.Reason.Trim() is { Length: > 0 } final && answer.EndsWith(final, StringComparison.Ordinal))
            answer = answer[..^final.Length].TrimEnd();
        if (answer.Length == 0 && !_working && session.Outcome is not null && SessionStatusText.IsSuccessful(session.Status))
            answer = NoAnswerLine(_snapshot?.Runs.FirstOrDefault()?.Usage ?? "", _snapshot?.Steps.Length ?? 0);
        _answer.Text = answer;
        _answer.IsVisible = answer.Length > 0;
    }

    [System.Text.RegularExpressions.GeneratedRegex("""(?m)^\s*(?:```(?:json)?\s*)?\{\s*"(?:goal_status|result|messages|verdict|tasks|summary)"\s*:[\s\S]*\z""", System.Text.RegularExpressions.RegexOptions.None, 200)]
    private static partial System.Text.RegularExpressions.Regex HandOver();

    /// <summary>Puts each message sent during the work in its place. Returns whether one came or went.</summary>
    private bool RefreshMessages(Session session)
    {
        LiveMessage[] now;
        // Once it is done the answer below carries them, in the same order; the steps stand together again.
        var told = !_working && session.Outcome is not null && SessionStatusText.IsSuccessful(session.Status);
        lock (session) now = told ? [] : [.. session.LiveMessages];
        var changed = !now.Select(message => message.Id).SequenceEqual(_placed.Select(message => message.Id));
        if (changed)
        {
            foreach (var gone in _messages.Keys.Where(id => now.All(message => message.Id != id)).ToArray())
            {
                // Its steps go back to the live list; UpdateRows finds each one its place.
                _messages[gone].Steps.Children.Clear();
                _earlier.Children.Remove(_messages[gone]);
                _messages.Remove(gone);
            }
            foreach (var message in now)
                if (!_messages.ContainsKey(message.Id))
                {
                    var view = new LiveMessageView(message);
                    view.Steps.IsVisible = DetailsOpen;
                    _messages[message.Id] = view;
                    _earlier.Children.Add(view);
                }
            _placed = now;
        }
        var agent = _snapshot?.ActiveAgentNames.FirstOrDefault() ?? _snapshot?.Agent ?? "";
        foreach (var message in now) _messages[message.Id].Refresh(_working, agent);
        _earlier.IsVisible = now.Length > 0;
        return changed;
    }

    /// <summary>The list a step stands in: before the first message sent after it began, or the live one.</summary>
    private StackPanel PlaceOf(HomeWorkStep step)
    {
        var began = step.Group.Events[0].Sequence;
        foreach (var message in _placed) if (began <= message.After) return _messages[message.Id].Steps;
        return _timeline;
    }

    /// <summary>
    /// What the answer area says when a run finished and produced no text. A run that reported tokens and wrote nothing is
    /// not a failure and not a success the person can read, so the line says both facts plainly: it finished, and it ran.
    /// </summary>
    internal static string NoAnswerLine(string usage, int steps)
    {
        if (usage.Length == 0 || usage == HomeRunDetail.NotReported) return "";
        var work = steps > 1 ? " over " + steps + " steps" : "";
        return "This run finished without an answer. The agent reported " + usage + work + ", so it did run.";
    }

    /// <summary>
    /// The one line that asks for something. An approval waiting in another chat is named as such instead of being
    /// counted here, where there is nothing to find.
    /// </summary>
    internal static string ApprovalLine(int mine, int elsewhere, bool question) =>
        mine > 0 ? "Needs your approval"
        : elsewhere > 0 ? "Needs your approval in another chat"
        : question ? "Reply to the question below to continue."
        : "";

    /// <summary>
    /// The independent 250 ms tick. Elapsed time, the current step clock, the stall reading and the running highlight
    /// all advance here, so a long command or a thinking model keeps the surface moving with no events at all.
    /// </summary>
    public void Tick()
    {
        if (_snapshot is not { } snapshot) return;
        if (!_working) { _tick.Stop(); _dino.IsVisible = _dino.Running = false; RefreshHighlight(); return; }
        SyncClockLimits();
        _liveClock.Work(_working, Clock.GetUtcNow());
        var changed = RefreshByline(snapshot);
        changed |= RefreshStatus(snapshot, projectionChanged: false);
        RefreshHighlight();
        if (changed) _changed();
    }

    /// <summary>
    /// The row and the header read one state. A run the header has called stalled does not keep saying "Running"
    /// underneath it; it says how long it has been quiet.
    /// </summary>
    internal static string RunningText(bool stalled, TimeSpan quiet) => stalled ? "No update for " + ClockText(quiet) : "Running";

    /// <summary>The clock this surface reads. The app uses the wall clock; a test supplies its own to advance time.</summary>
    internal TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>What the status row shows, for the acceptance check that it moves without events.</summary>
    public string StatusClock => _statusClock.Text ?? "";
    public bool StatusStalled => _liveClock.Stalled;
    /// <summary>How many step rows are realised right now; the acceptance check for the bounded window.</summary>
    public int RealisedRows => _rows.Count;
    /// <summary>The "show all" label, or empty when every step is already realised.</summary>
    public string ShowAllLabel => _more.IsVisible ? _moreLabel : "";

    /// <summary>The elapsed time for the running work: the engine's own clock when there is one, otherwise the view's.</summary>
    internal TimeSpan LiveElapsed()
    {
        if (_window.Workspace.Engine is { } engine) return TimeSpan.FromSeconds(engine.LiveElapsedSeconds);
        return _liveClock.Elapsed;
    }

    /// <summary>
    /// The one rule for turning a length of time into whole seconds. The clock and the sentence that says the same run's
    /// length both read it, so 6.6 s cannot be "00:06" in one place and "7 s" in the other.
    /// </summary>
    internal static long ElapsedSeconds(TimeSpan elapsed) => Math.Max(0, (long)elapsed.TotalSeconds);

    public static string ClockText(TimeSpan elapsed)
    {
        var seconds = ElapsedSeconds(elapsed);
        return seconds < 3600 ? $"{seconds / 60:00}:{seconds % 60:00}" : $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}";
    }

    /// <summary>
    /// Called by the page's one-second clock. It runs the same tick as the view's own timer, so the two clocks can
    /// never disagree: elapsed time, the current step and the highlight all advance together.
    /// </summary>
    public void RefreshClock()
    {
        if (_snapshot is not { } snapshot || _window.Workspace.Session?.Id != _sessionId) return;
        var visible = _byline.IsVisible;
        Tick();
        if (visible != _byline.IsVisible) _changed();
    }

    /// <summary>
    /// The status row: what is running, how long, how far, and who is running it with what reported. Rebuilt only when
    /// the runs change; the clock part is refreshed on every tick.
    /// </summary>
    private bool RefreshStatus(HomeWorkSnapshot snapshot, bool projectionChanged)
    {
        // A request that did not get there says so in the run header and why in its answer; repeating the state here said it three more times.
        var said = _window.Workspace.Session?.Status is SessionStatus.Failed or SessionStatus.StartFailed;
        _headline.IsVisible = !said;
        _status.IsVisible = IsVisible && !said;
        var elapsed = _working ? ClockText(LiveElapsed()) : "";
        if (_stepElapsed != elapsed) { _stepElapsed = elapsed; projectionChanged = true; }
        // A command that is running is what the agent waits for: the line names it and how far it is, and silence is no stall.
        var commands = _working ? _window.Workspace.RunningCommands : [];
        if ((commands.Count > 0) != _commands.IsVisible) _commands.Refresh();
        var quiet = _working && _liveClock.Stalled && !commands.Any(command => command.Working);
        if (_statusQuiet != quiet) { _statusQuiet = quiet; projectionChanged = true; }
        var state = _working ? (quiet ? "Stalled" : commands.Count > 0 ? RunningWorkText.State(commands) : "Working") : snapshot.State;
        var dot = !_working ? "Text3Brush" : quiet ? "WarningBrush" : "AccentBrush";
        var step = snapshot.Steps.LastOrDefault(item => item.Active)?.Title
            ?? (_working ? "Starting…" : snapshot.Steps.Length > 0 ? snapshot.Steps[^1].Title : "");
        if (commands.Count > 0) step = RunningWorkText.Step(commands);
        var count = snapshot.Steps.Length;
        var clock = _working && _stepElapsed.Length > 0
            ? _stepElapsed + " · " + count + (count == 1 ? " step" : " steps") : count > 0 ? count + (count == 1 ? " step" : " steps") : "";
        if (!projectionChanged && _statusClock.Text == clock && _statusState.Text == state && _statusStep.Text == step) return false;
        _statusState.Text = state;
        _statusStep.Text = step.Length > 0 ? step : "";
        _statusClock.Text = clock;
        _dot.Res(Border.BackgroundProperty, dot);
        _statusMeta.Text = Meta(snapshot);
        _statusMeta.IsVisible = false;
        SyncRuns(snapshot);
        return true;
    }

    private static string Meta(HomeWorkSnapshot snapshot) => string.Join(" / ", snapshot.Runs.Select(run => RunLine(run)));

    /// <summary>
    /// One run on one line: what was reported, then what was not, in that order. A run whose model or figures were never
    /// reported used to open with the word "Not reported" and then print numbers, which reads as a contradiction; the
    /// numbers come first and the gap is named in words at the end.
    /// </summary>
    private static string RunLine(HomeRunDetail run, bool withElapsed = false)
    {
        var known = new List<string> { run.Agent };
        if (run.Provider.Length > 0 && run.Provider != HomeRunDetail.NotReported) known.Add(run.Provider);
        if (run.Model.Length > 0 && run.Model != HomeRunDetail.NotReported) known.Add(run.Model);
        if (withElapsed && run.Elapsed.Length > 0) known.Add(run.Elapsed);
        if (run.Usage.Length > 0 && run.Usage != HomeRunDetail.NotReported) known.Add(run.Usage);
        if (run.Provider == HomeRunDetail.NotReported) known.Add("provider not reported");
        if (run.Model == HomeRunDetail.NotReported) known.Add("model not reported");
        if (run.Usage == HomeRunDetail.NotReported) known.Add("usage not reported");
        return string.Join(" · ", known);
    }

    private void SyncRuns(HomeWorkSnapshot snapshot)
    {
        var key = string.Join("|", snapshot.Runs.Select(run => run.Agent + ":" + run.Provider + ":" + run.Model + ":" + run.Elapsed + ":" + run.Usage));
        _runs.IsVisible = false;
        if (_runsKey == key) return;
        _runsKey = key;
        _runs.Children.Clear();
        foreach (var run in snapshot.Runs)
            _runs.Children.Add(Kit.Text(RunLine(run, withElapsed: true), "caption", "Text3Brush"));
    }

    /// <summary>Opens or closes the full step history behind the bounded row window.</summary>
    public void ToggleShowAll()
    {
        _showAll = !_showAll;
        UpdateRows();
        RefreshInlineEvidence();
        _changed();
    }

    /// <summary>Sets the byline from the snapshot and the engine's timers. Returns whether the text changed.</summary>
    private bool RefreshByline(HomeWorkSnapshot snapshot)
    {
        var workspace = _window.Workspace;
        var completed = snapshot.Steps.Count(step => step.Milestone && step.Group.Representative.Kind != RuntimeEventKind.TaskCompleted);
        var text = string.Join(" · ", new[] { snapshot.ActiveAgents > 0 ? string.Join(", ", snapshot.ActiveAgentNames) : snapshot.Agent, snapshot.Model,
            workspace.Engine is { } engine ? TaskContributionProjection.Duration(engine.LiveElapsedSeconds) + (engine.TimingResumed ? " since resume" : " elapsed")
                + " · " + TaskContributionProjection.Duration(engine.ExecutionElapsedSeconds) + " execution" : "",
            completed > 0 ? completed + (completed == 1 ? " recorded milestone" : " recorded milestones") : "" }.Where(value => value.Length > 0));
        // The byline's facts (agents, timers, milestone counts) stay readable to automation but off the screen: the live
        // view shows what is happening, not a ledger of it.
        _byline.IsVisible = false;
        if (_byline.Text == text) return false;
        _byline.Text = text;
        return true;
    }

    private void RefreshHighlight()
    {
        if (!_working) { _shimmer.Clear(); return; }
        var labels = new List<(TextBlock Label, string Resource)>();
        if (DetailsOpen && _snapshot is { } snapshot)
            foreach (var step in snapshot.Steps.Where(step => step.Active)
                .GroupBy(step => step.Group.Representative.RunId).Select(group => group.Last()))
                if (_rows.TryGetValue(step.Id, out var row)) labels.Add((row.Label, "TextBrush"));
        // The newest line is where the eye goes while work streams in, so it carries the light even when no step is
        // marked active (a provider thinking between calls).
        if (DetailsOpen && _snapshot is { Steps.Length: > 0 } latest && _rows.TryGetValue(latest.Steps[^1].Id, out var last)
            && labels.All(item => item.Label != last.Label))
            labels.Add((last.Label, "TextBrush"));
        if (labels.Count == 0 && _snapshot is { ActiveAgents: > 0 }) labels.Add((_headline, _headlineBrush));
        _shimmer.Update(labels);
    }

    private void UpdateRows()
    {
        if (!DetailsOpen || _snapshot is not { } snapshot) { _more.IsVisible = false; return; }
        // The realised window is bounded: a long session keeps its newest steps live and puts the rest behind "show all",
        // so the number of controls never grows with history.
        var all = snapshot.Steps;
        var windowed = _showAll || all.Length <= RealisedRowLimit;
        var steps = windowed ? all : all[^RealisedRowLimit..];
        _more.IsVisible = !windowed || _showAll;
        var more = _showAll ? "Show the last " + RealisedRowLimit + " steps" : "Show all " + all.Length + " steps";
        if (_moreLabel != more) { _moreLabel = more; _moreText.Text = more; AutomationProperties.SetName(_more, more); }
        var retained = steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _rows.Keys.Where(key => !retained.Contains(key)).ToArray())
        { (_rows[key].Button.Parent as Panel)?.Children.Remove(_rows[key].Button); _rows.Remove(key); }
        var controlIndex = 0;
        StackPanel? list = null;
        foreach (var step in steps)
        {
            var place = PlaceOf(step);
            if (!ReferenceEquals(place, list)) { list = place; controlIndex = 0; }
            if (controlIndex < place.Children.Count && ReferenceEquals(place.Children[controlIndex], _inlineHost))
                controlIndex++;
            if (!_rows.TryGetValue(step.Id, out var row))
            {
                // The shape a coding agent's activity list has: a bullet in column one, then the verb and what it acted
                // on, and nothing on the right. Output hangs under the line behind a tree connector.
                var bullet = Kit.Text("\u2022", "small", "Text3Brush");
                bullet.VerticalAlignment = VerticalAlignment.Center;
                var label = Kit.Text("", "small", "TextBrush");
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                // The state is no longer a column; it lives in the line's own text. This block carries it for the
                // automation name, so a screen reader still hears "subject · state".
                var status = Kit.Text("", "caption");
                var head = new Grid { ColumnDefinitions = new ColumnDefinitions("14,*"), ColumnSpacing = 6 };
                head.Children.Add(bullet);
                Grid.SetColumn(label, 1); head.Children.Add(label);
                var output = Kit.Text("", "caption", "Text3Brush");
                output.Margin = new Thickness(20, 0, 0, 2);
                output.IsVisible = false;
                output.TextTrimming = TextTrimming.CharacterEllipsis;
                var grid = Kit.Column(1, head, output);
                var button = new Button { Content = grid, Tag = step.Id, Padding = new Thickness(0, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                button.Classes.AddRange(["link", "activity-step"]); var id = step.Id;
                button.Click += (_, _) =>
                {
                    _inspectedGroup = _inspectedGroup == id ? null : id;
                    _inspectedEvent = null;
                    _inlineEvidence.Content = null;
                    RefreshInlineEvidence();
                    _changed();
                };
                row = new TimelineRow(button, label, status, step.Milestone, step.Problem)
                { Bullet = bullet, Output = output };
                _rows.Add(id, row);
            }
            if (!ReferenceEquals(row.Button.Parent, place))
            {
                (row.Button.Parent as Panel)?.Children.Remove(row.Button);
                place.Children.Insert(Math.Min(controlIndex, place.Children.Count), row.Button);
            }
            controlIndex++;
            var item = step.Group.Representative;
            if (row.Milestone != step.Milestone || row.Problem != step.Problem)
            {
                // The bullet carries the state: quiet while a step is recorded, accent while it runs, danger when it failed.
                row.Bullet.Res(TextBlock.ForegroundProperty, step.Problem ? "WarningBrush" : step.Active ? "AccentBrush" : "Text3Brush");
                row.Milestone = step.Milestone;
                row.Problem = step.Problem;
            }
            var first = step.Group.Events[0];
            // The row says what the step did. The exact command is evidence and lives in the step's own detail, not in a
            // line a person scans.
            var context = item.Kind == RuntimeEventKind.Error ? item.Title
                : first.Title.Length > 0 ? first.Title : first.Command.Length > 0 ? first.Command : item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandCompleted
                    or RuntimeEventKind.ToolStarted or RuntimeEventKind.ToolCompleted or RuntimeEventKind.McpCall or RuntimeEventKind.TestStarted
                    or RuntimeEventKind.PlanCreated or RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted
                    ? first.Title : "";
            var labelText = item.NativeType == "scheduler_wait" ? item.Detail + " · " + item.Title
                : RuntimeEvents.IsRecoveryStep(item) ? step.Title + (item.Agent.Length > 0 ? " · " + item.Agent : "")
                : context.Length > 0 && !ActivityProjection.IsProtocol(context) ? context
                : first.Kind == RuntimeEventKind.FileRead ? ActivityProjection.DisplayTitle(step.Group) : step.Title;
            // A command reads as what it did to the project, not as the shell line that did it.
            if (first.Command.Length > 0 && item.Kind is RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandCompleted)
                labelText = PlainCommand(first.Command, _window.Workspace.Project?.Path ?? "");
            var statusText = item.Kind == RuntimeEventKind.DownloadChanged || item.NativeType == "scheduler_wait" ? item.State
                : RuntimeEvents.IsRecoveryStep(item) ? item.Seconds is { } waited ? $"{waited / 60:0} min" : item.State
                : step.Active ? RunningText(_liveClock.Stalled, _liveClock.QuietFor) : step.Problem ? (item.ExitCode is { } code && code != 0 ? "The command failed" : "Needs attention")
                : item.Kind == RuntimeEventKind.CommandCompleted && item.ExitCode is { } exit && exit != 0 ? "The command failed" : step.Milestone ? "Recorded" : "";
            // The running clock belongs to agent work. A download or a scheduler wait reports its own state instead.
            row.Active = step.Active && item.Kind != RuntimeEventKind.DownloadChanged && item.NativeType != "scheduler_wait";
            row.StatusBase = statusText;
            // Present tense while it runs, past tense once it finished, the way an agent's own log reads. A parenthetical
            // appears only when the state is not the ordinary finished one, so a normal line carries no status word.
            var stoppedRun = _window.Workspace.Session?.Status is SessionStatus.Cancelled or SessionStatus.Interrupted;
            var verb = Verb(step, labelText, stoppedRun);
            // A refused or failed action may not read as one that happened. The entry carries its own state, and the line
            // says what did not happen instead of leaving the failure to a planning error further down the feed.
            if (step.Problem && !stoppedRun && labelText.Length > 0 && verb is "Ran" or "Called")
            {
                verb = "Could not";
                labelText = char.ToLowerInvariant(labelText[0]) + labelText[1..];
            }
            // A download already states its own word as the line's state, so it is not repeated in the text.
            var aside = step.Problem && _window.Workspace.Session?.Status is not (SessionStatus.Cancelled or SessionStatus.Interrupted) ? " (failed)" : "";
            var shown = verb + aside;
            // One word once: when the row's state and its label say the same thing, it is printed in one place, not twice ("Failed Failed").
            if (statusText.Length > 0 && string.Equals(statusText, shown, StringComparison.OrdinalIgnoreCase))
            {
                statusText = "";
                row.StatusBase = "";
            }
            if (row.Label.Text != shown) row.Label.Text = shown;
            var preview = OutputPreview(step);
            if (row.Output.Text != preview) { row.Output.Text = preview; row.Output.IsVisible = preview.Length > 0; }
            SetStatus(row);
        }
    }

    /// <summary>Reads the person's time limits, so the surface describes quiet and only judges it at their own limit.</summary>
    private void SyncClockLimits()
    {
        var limits = _window.Workspace.Settings.TimeLimits;
        _liveClock.MonitorInactivity = limits.MonitorInactivity;
        _liveClock.QuietAfter = limits.MonitorInactivity && limits.StallMinutes > 0
            ? TimeSpan.FromMinutes(Math.Clamp(limits.StallMinutes, 1, 720)) : Timeout.InfiniteTimeSpan;
    }

    /// <summary>Advances the running clock on the active rows without rebuilding any of them.</summary>
    private bool RefreshStepElapsed()
    {
        var elapsed = _working ? ClockText(LiveElapsed()) : "";
        if (_stepElapsed == elapsed) return false;
        _stepElapsed = elapsed;
        if (!DetailsOpen || _snapshot is not { } snapshot) return true;
        foreach (var step in snapshot.Steps.Where(step => step.Active))
            if (_rows.TryGetValue(step.Id, out var row)) SetStatus(row);
        return true;
    }

    /// <summary>
    /// What a shell command did, in one sentence a person can read. A raw command line is a developer's record: it carries
    /// redirections, absolute sandbox paths and three programs chained together, and it says nothing about the project.
    /// The sentence names the action and the file, never the sandbox path, and the raw command stays available on the row.
    /// </summary>
    internal static string PlainCommand(string command, string projectPath)
    {
        var text = command.Trim();
        if (text.Length == 0) return "Ran a command";
        // Changing directory is where the work happened, not what it did: the sentence describes the next program.
        while (text.StartsWith("cd ", StringComparison.Ordinal))
        {
            var boundary = text.IndexOf("&&", StringComparison.Ordinal);
            if (boundary < 0) { text = ""; break; }
            text = text[(boundary + 2)..].Trim();
        }
        if (text.Length == 0) return "Opened the project folder";
        // The first program in the chain decides the sentence: the rest is how it was done, not what happened.
        var first = text.Split(["&&", ";", "|"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        var words = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "Ran a command";
        var program = words[0];
        var rest = string.Join(" ", words.Skip(1));
        var file = FirstFile(rest, projectPath);
        if (file.Length > 0 && projectPath.Length > 0 && file == projectPath.TrimEnd('/', '\\').Split('/').Last()) file = "";
        // A chain that inspects a file is a check, whatever it started with: listing, then reading, then hashing is one
        // question asked three ways.
        if (new[] { " cat ", " wc ", " od ", " sha256sum ", " head ", " tail " }.Any(text.Contains))
            return file.Length > 0 ? "Checked " + file : "Checked the project files";
        return program switch
        {
            "ls" or "dir" or "find" or "tree" => file.Length > 0 ? "Read " + file : "Read the project folder",
            "cat" or "head" or "tail" or "wc" or "od" or "sha256sum" or "md5sum" or "file" or "stat" or "sed" or "grep" or "awk"
                => file.Length > 0 ? "Checked " + file : "Checked the project files",
            "echo" or "printf" or "tee" or "touch" => Redirect(text) is { Length: > 0 } written ? "Wrote " + written : "Ran a command",
            "mkdir" => file.Length > 0 ? "Created the folder " + file : "Created a folder",
            "rm" => file.Length > 0 ? "Deleted " + file : "Deleted files",
            "mv" => "Moved " + (file.Length > 0 ? file : "files"),
            "cp" => "Copied " + (file.Length > 0 ? file : "files"),
            "cd" or "pwd" => "Opened the project folder",
            "dotnet" when rest.Contains("test", StringComparison.Ordinal) => "Ran the tests",
            "npm" or "pnpm" or "yarn" when rest.Contains("test", StringComparison.Ordinal) => "Ran the tests",
            "pytest" or "ctest" or "vitest" or "jest" => "Ran the tests",
            "dotnet" when rest.Contains("build", StringComparison.Ordinal) => "Built the project",
            "npm" or "pnpm" or "yarn" when rest.Contains("install", StringComparison.Ordinal) => "Installed the project's packages",
            "git" => "Checked the project's history",
            _ => "Ran a command",
        };
    }

    /// <summary>The file a redirect wrote, as a name rather than a path. Empty when the command writes nothing.</summary>
    private static string Redirect(string command)
    {
        var index = command.IndexOf('>', StringComparison.Ordinal);
        if (index < 0 || index + 1 >= command.Length) return "";
        var target = command[(index + 1)..].TrimStart('>', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return Name(target);
    }

    /// <summary>The first thing in the arguments that names a file, without its directory.</summary>
    private static string FirstFile(string arguments, string projectPath)
    {
        foreach (var word in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var value = word.Trim('\'', '"');
            if (value.Length == 0 || value.StartsWith('-')) continue;
            var name = Name(value);
            if (name.Length > 0 && (name.Contains('.') || value.Contains('/'))) return name;
        }
        return "";
    }

    /// <summary>A path as a person says it: the last part, and the folder itself when the path is the project root.</summary>
    private static string Name(string value)
    {
        var trimmed = value.TrimEnd('/', '\\');
        if (trimmed.Length == 0) return "";
        var name = trimmed.Split('/').Last();
        return name.Length > 24 ? name[..24] + "…" : name;
    }

    /// <summary>The verb a line reads as, in the tense of the step: "Running dotnet test" while it runs, "Ran dotnet test" once it finished.</summary>
    private static string Verb(HomeWorkStep step, string labelText, bool stopped = false)
    {
        var first = step.Group.Events[0];
        var kind = step.Group.Representative.Kind == RuntimeEventKind.CommandCompleted ? RuntimeEventKind.CommandStarted : first.Kind;
        var (running, done) = kind switch
        {
            RuntimeEventKind.FileRead => ("Reading", "Read"),
            RuntimeEventKind.FileChanged => ("Editing", "Edited"),
            RuntimeEventKind.CommandStarted or RuntimeEventKind.CommandOutput => ("Running", "Ran"),
            RuntimeEventKind.TestStarted or RuntimeEventKind.TestCompleted => ("Testing", "Tested"),
            RuntimeEventKind.ToolStarted or RuntimeEventKind.McpCall or RuntimeEventKind.ToolCompleted => ("Calling", "Called"),
            RuntimeEventKind.PlanCreated => ("Planning", "Planned"),
            RuntimeEventKind.Retry => ("Retrying", "Retried"),
            RuntimeEventKind.DownloadChanged => ("Downloading", "Downloaded"),
            RuntimeEventKind.AgentStarted or RuntimeEventKind.AgentCompleted => ("Working", "Worked"),
            RuntimeEventKind.ReviewStarted or RuntimeEventKind.ReviewFinding => ("Reviewing", "Reviewed"),
            // A step inside a run the person stopped did not fail: it was stopped with the run, and the line says so.
            RuntimeEventKind.Error => stopped ? ("Stopping", "Cancelled") : ("Could not finish", "Could not finish"),
            _ => ("Working", "Done"),
        };
        return (step.Active ? running : done) + " " + labelText;
    }

    /// <summary>The first line a command printed, for the tree-connector line under it. Empty when it printed nothing.</summary>
    private static string OutputPreview(HomeWorkStep step)
    {
        var line = step.Group.Events.Where(value => value.Kind == RuntimeEventKind.CommandOutput && value.Detail.Length > 0)
            .SelectMany(value => value.Detail.Replace("\r", "").Split('\n'))
            .Select(value => value.TrimEnd()).FirstOrDefault(value => value.Trim().Length > 0);
        return line is null ? "" : "\u2514 " + line;
    }

    /// <summary>Writes a row's status text, including the running clock, and only touches it when the text changes.</summary>
    private void SetStatus(TimelineRow row)
    {
        // The clock belongs to the request, not to a step: it lives in the status line and the column, so a row never
        // repeats the request total time as if it were that step own duration.
        var text = row.StatusBase;
        if (row.Status.Text == text) return;
        row.Status.Text = text;
        AutomationProperties.SetName(row.Button, text.Length > 0 ? row.Label.Text + " · " + text : row.Label.Text);
    }

    private static Control StepIcon(HomeWorkStep step) => Kit.Icon(
        step.Problem ? Icons.Alert : step.Milestone ? Icons.Check : Icons.Pulse, 14, step.Problem ? "WarningBrush" : "Text2Brush");

    private sealed class TimelineRow(Button button, TextBlock label, TextBlock status, bool milestone, bool problem)
    {
        public Button Button { get; } = button;
        public TextBlock Label { get; } = label;
        public TextBlock Status { get; } = status;
        /// <summary>The bullet in column one, which carries the state by its colour.</summary>
        public TextBlock Bullet { get; init; } = null!;
        /// <summary>The tree-connector line under the entry, showing the first line of what it printed.</summary>
        public TextBlock Output { get; init; } = null!;
        public bool Milestone { get; set; } = milestone;
        public bool Problem { get; set; } = problem;
        public bool Active { get; set; }
        public string StatusBase { get; set; } = "";
    }

    private void RefreshInlineEvidence()
    {
        // Only a step the person opened shows its detail. Opening the newest step's detail by itself filled the live view
        // with a terminal box nobody asked for; the lines alone say what is happening.
        var target = _inspectedGroup;
        var group = _snapshot?.Steps.FirstOrDefault(step => step.Id == target)?.Group;
        if (!DetailsOpen || group is null || !_rows.TryGetValue(group.Id, out var row))
        {
            (_inlineHost.Parent as Panel)?.Children.Remove(_inlineHost);
            return;
        }
        var list = (Panel)row.Button.Parent!;
        if (!ReferenceEquals(_inlineHost.Parent, list) || list.Children.IndexOf(_inlineHost) != list.Children.IndexOf(row.Button) + 1)
        {
            (_inlineHost.Parent as Panel)?.Children.Remove(_inlineHost);
            list.Children.Insert(list.Children.IndexOf(row.Button) + 1, _inlineHost);
        }
        var item = group.Events.FirstOrDefault(value => value.Id == _inspectedEvent) ?? group.Representative;
        var changes = _window.Workspace.Session?.Changes;
        if (_inlineEvidence.Content is RuntimeDetailsView view) { view.Changes = changes ?? []; view.Update(group, item); }
        else _inlineEvidence.Content = new RuntimeDetailsView(group, item, compact: true, select: id =>
        {
            _inspectedEvent = id;
            RefreshInlineEvidence();
        }, showEvidence: true, changes: changes, minimal: true);
    }

}
