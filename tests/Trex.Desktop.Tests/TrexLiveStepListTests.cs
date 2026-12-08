using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 4: the live step list keeps the recovery steps the engine emits. A stopped call used to be filtered out, so a call that T-Rex
/// had already stopped looked like one still hanging. Repeated retries of one kind are one row with the attempt count, and a copied conversation
/// keeps the engine's own fallback and warning lines.
/// </summary>
public sealed class TrexLiveStepListTests
{
    private static Session NewSession() => new() { Status = SessionStatus.Running, Request = "Synthetic step list review" };

    [Fact]
    public void A_stopped_call_stays_in_the_step_list_and_unrelated_status_noise_stays_hidden()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "provider_stalled", Agent = "Antigravity", RunId = "run-1",
            TaskId = "task-1", State = "Failed", Title = "Stopped a stalled call", Seconds = 600,
            Detail = "Antigravity reported nothing for 10 minutes. T-Rex stopped the call; files already written are kept." });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "dispatch_context_timing", RunId = "run-1",
            TaskId = "task-1", Title = "Dispatch context prepared", Detail = "Prepared 12,000 prompt characters." });

        var groups = HomeLiveProjection.TimelineGroups(RuntimeEvents.Snapshot(session));
        var group = Assert.Single(groups);
        Assert.Equal("Stopped a stalled call", group.Representative.Title);

        var step = Assert.Single(HomeLiveProjection.Build(session, true).Steps);
        // A stopped call is a problem, so the row is drawn with the warning tone, and it carries the elapsed minutes.
        Assert.True(step.Problem);
        Assert.Contains("10 minutes", step.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unrelated_status_event_alone_still_produces_no_step()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "dispatch_context_timing", RunId = "run-1", Title = "Dispatch context prepared" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.UsageUpdated, RunId = "run-1", Title = "Usage updated" });

        Assert.Empty(HomeLiveProjection.TimelineGroups(RuntimeEvents.Snapshot(session)));
    }

    [Fact]
    public void Consecutive_retries_of_one_kind_on_one_run_collapse_to_a_row_with_the_attempt_count()
    {
        var session = NewSession();
        for (var attempt = 0; attempt < 3; attempt++)
            RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Retry, NativeType = "provider_failure_checkpoint", Agent = "Antigravity",
                RunId = "run-1", TaskId = "task-1", Title = "Recovery checkpoint saved", Detail = "Disconnected: stream interrupted" });
        // A different run is a different episode: it keeps its own row.
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Retry, NativeType = "provider_failure_checkpoint", Agent = "Antigravity",
            RunId = "run-2", TaskId = "task-1", Title = "Recovery checkpoint saved", Detail = "Disconnected: stream interrupted" });

        var groups = HomeLiveProjection.TimelineGroups(RuntimeEvents.Snapshot(session));
        Assert.Equal(2, groups.Count);
        Assert.Equal(3, groups[0].Events.Count);
        Assert.Equal("3 attempts", HomeLiveProjection.Build(session, true).Steps[0].Summary);
    }

    [Fact]
    public void A_copied_conversation_keeps_the_timeline_fallback_and_warning_lines_when_events_exist()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Agent = "Codex", RunId = "run-1", ParentId = "run-1", NativeId = "run-1",
            Title = "Provider failed", Detail = "The provider connection was interrupted." });
        session.Timeline.Add(new() { Kind = TimelineKind.Fallback, Text = "Codex could not run the answer. Claude takes over." });
        session.Timeline.Add(new() { Kind = TimelineKind.Warning, Text = "Provider connection interrupted." });

        var text = HomePage.Transcript(session);

        Assert.Contains("Fallback · Codex could not run the answer. Claude takes over.", text, StringComparison.Ordinal);
        Assert.Contains("Warning · Provider connection interrupted.", text, StringComparison.Ordinal);
        Assert.Contains("The provider connection was interrupted.", text, StringComparison.Ordinal);
    }
}
