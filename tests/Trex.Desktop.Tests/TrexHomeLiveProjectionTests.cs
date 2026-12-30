using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexHomeLiveProjectionTests
{
    [Fact]
    public void Approval_wait_excludes_only_the_blocked_provider_from_active_agents()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "read", Agent = "Reader" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "write", Agent = "Writer" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "provider_tool_approval", RunId = "write", State = "Waiting" });
        Assert.Equal(["Reader"], HomeLiveProjection.Build(session, true, awaitingAction: true).ActiveAgentNames);
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "provider_tool_approval", RunId = "write", State = "Resolved" });
        Assert.Equal(["Reader", "Writer"], HomeLiveProjection.Build(session, true).ActiveAgentNames);
    }

    [Fact]
    public void Provider_silence_is_visible_and_its_terminal_failure_clears_the_active_agent()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, RunId = "run-1", Agent = "Antigravity" });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, NativeType = "provider_inactivity",
            RunId = "run-1", Agent = "Antigravity", Title = "Waiting for Antigravity to answer", Detail = "Still open." });
        Assert.Equal("Waiting for Antigravity to answer", HomeLiveProjection.Build(session, true).Steps.Last().Title);

        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, NativeType = "provider_failure",
            RunId = "run-1", ParentId = "run-1", NativeId = "run-1", Agent = "Antigravity" });
        Assert.Equal(0, HomeLiveProjection.Build(session, true).ActiveAgents);
    }

    [Fact]
    public void Host_production_stage_is_visible_without_promoting_provider_status_to_verified_progress()
    {
        var session=NewSession(); session.Status=SessionStatus.Running;
        RuntimeEvents.Append(session,new() {Kind=RuntimeEventKind.Status,Source=RuntimeEventSource.Trex,State="production",Title="Generating local Arabic narration"});
        Assert.Equal("Generating local Arabic narration",HomeLiveProjection.Build(session,true).Headline);
        Assert.Equal("T-Rex local production", HomeLiveProjection.Build(session,true).Agent);
        Assert.Equal("T-Rex local production", HomeLiveProjection.Respondent(session));
        RuntimeEvents.Append(session,new() {Kind=RuntimeEventKind.Status,Source=RuntimeEventSource.Provider,State="production",Title="Unverified success"});
        Assert.Equal("Generating local Arabic narration",HomeLiveProjection.Build(session,true).Headline);
        session.Status=SessionStatus.Complete;
        Assert.Equal("Review the result below",HomeLiveProjection.Build(session,false).Headline);
    }

    [Fact]
    public void Voice_disclosure_survives_later_narration_and_frame_progress()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Trex, State = "production", Title = "Voice fallback · Jordanian Arabic preset", Detail = "Jordanian, not verified Egyptian." });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Trex, State = "production", Title = "Rendering illustrated lesson frames" });
        Assert.Equal("Jordanian, not verified Egyptian.", HomeLiveProjection.VoiceNotice(session));
        session.Status = SessionStatus.Complete;
        Assert.Equal("Jordanian, not verified Egyptian.", HomeLiveProjection.VoiceNotice(session));
    }
    [Fact]
    public void Noise_is_hidden_without_mutating_original_evidence_or_claiming_skill_execution()
    {
        var session = NewSession();
        foreach (var kind in new[] { RuntimeEventKind.Status, RuntimeEventKind.SkillUsed, RuntimeEventKind.UsageUpdated, RuntimeEventKind.MemoryRead })
            Append(session, kind, "Context supplied");
        Append(session, RuntimeEventKind.FileRead, "Read one", path: "src/one.cs");
        Append(session, RuntimeEventKind.FileRead, "Read two", path: "src/two.cs");
        var before = RuntimeEvents.Snapshot(session);
        var snapshot = HomeLiveProjection.Build(session, true);
        var step = Assert.Single(snapshot.Steps);
        Assert.Equal("Inspecting the project", step.Title);
        Assert.Equal("2 files reported read", step.Summary);
        Assert.Equal(2, step.Group.Events.Count);
        Assert.Equal(before[^2].Id, step.Id);
        Assert.Equal(before[^1].Id, step.EventId);
        Assert.Equal(before, RuntimeEvents.Snapshot(session));
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("run")]
    [InlineData("task")]
    [InlineData("provider")]
    [InlineData("model")]
    [InlineData("parent")]
    [InlineData("source")]
    public void Different_scope_or_provenance_never_merges(string changed)
    {
        var session = NewSession();
        var first = Append(session, RuntimeEventKind.FileRead, "First file", path: "one.cs");
        RuntimeEvents.Append(session, first with
        {
            Id = Guid.NewGuid().ToString("N"),
            Agent = changed == "agent" ? "Another engineer" : first.Agent,
            RunId = changed == "run" ? "another-run" : first.RunId,
            TaskId = changed == "task" ? "another-task" : first.TaskId,
            Provider = changed == "provider" ? "another-provider" : first.Provider,
            Model = changed == "model" ? "another-model" : first.Model,
            ParentId = changed == "parent" ? "another-parent" : first.ParentId,
            Source = changed == "source" ? RuntimeEventSource.Trex : first.Source,
            Path = "two.cs",
        });
        Assert.Equal(2, HomeLiveProjection.Build(session, true).Steps.Length);
    }

    [Fact]
    public void Commands_preserve_distinct_native_operations_and_output_never_becomes_current_action()
    {
        var session = NewSession();
        var start = Append(session, RuntimeEventKind.CommandStarted, "first command", native: "one");
        Append(session, RuntimeEventKind.CommandOutput, "12 passed, imaginary success", native: "one");
        var snapshot = HomeLiveProjection.Build(session, true);
        var only = Assert.Single(snapshot.Steps);
        Assert.Equal(start.Id, only.EventId);
        Assert.Equal("Running a command", snapshot.Headline);
        Assert.Empty(snapshot.Milestones);
        Append(session, RuntimeEventKind.CommandStarted, "second command", native: "two");
        Append(session, RuntimeEventKind.CommandCompleted, "second command", native: "two", exit: 0);
        Assert.Equal(2, HomeLiveProjection.Build(session, true).Steps.Length);
        Assert.Equal(4, RuntimeEvents.Snapshot(session).Select(item => item.NativeId).Count());
    }

    [Fact]
    public void Unknown_test_result_and_recovery_checkpoint_never_claim_passes_or_successful_recovery()
    {
        var session = NewSession();
        Append(session, RuntimeEventKind.TestStarted, "Tests", native: "test");
        Append(session, RuntimeEventKind.TestCompleted, "12 tests passed according to free text", native: "test");
        var test = Assert.Single(HomeLiveProjection.Build(session, true).Steps);
        Assert.Equal("Test completion reported; pass count unavailable", test.Summary);
        Append(session, RuntimeEventKind.Retry, "Recovery checkpoint saved");
        var current = HomeLiveProjection.Build(session, true).Steps.Last();
        Assert.Equal("Recovery update", current.Title);
        Assert.False(current.Milestone);
    }

    [Fact]
    public void Failure_and_original_identity_remain_available_after_later_work()
    {
        var session = NewSession();
        var failed = Append(session, RuntimeEventKind.CommandCompleted, "tool failed", native: "failed-tool", exit: 2);
        for (var index = 0; index < 15; index++) Append(session, RuntimeEventKind.ToolStarted, "Next operation " + index, native: "tool-" + index);
        var snapshot = HomeLiveProjection.Build(session, true);
        var problem = Assert.Single(snapshot.Steps, item => item.Problem);
        Assert.Equal(failed.Id, problem.EventId);
        Assert.DoesNotContain(problem, snapshot.Milestones);
    }

    [Theory]
    [InlineData(SessionStatus.Running, false, false, "Saved work")]
    [InlineData(SessionStatus.Running, true, true, "Waiting")]
    [InlineData(SessionStatus.WaitingForApproval, true, false, "Waiting")]
    [InlineData(SessionStatus.WaitingForApproval, false, false, "Saved work")]
    [InlineData(SessionStatus.Failed, false, false, "Not finished")]
    [InlineData(SessionStatus.CompleteWithFallback, false, false, "Finished")]
    public void Lifecycle_does_not_treat_saved_work_as_a_live_process(SessionStatus status, bool live, bool awaiting, string expected)
    {
        var session = NewSession(); session.Status = status;
        Append(session, RuntimeEventKind.ApprovalRequired, "Historical permission request");
        var snapshot = HomeLiveProjection.Build(session, live, awaiting);
        Assert.Equal(expected, snapshot.State);
        Assert.True(snapshot.Demo);
    }

    [Fact]
    public void Long_history_stays_bounded_and_projection_does_not_drop_retained_events()
    {
        var session = NewSession();
        for (var index = 0; index < 2400; index++) Append(session, RuntimeEventKind.ToolStarted, "Tool " + index, native: "tool-" + index);
        var before = RuntimeEvents.Snapshot(session);
        var snapshot = HomeLiveProjection.Build(session, true);
        Assert.Equal(RuntimeEvents.MaximumEvents, snapshot.Steps.Length);
        Assert.Equal(400, session.DroppedEvents);
        Assert.Equal(before.Select(item => item.Id), snapshot.Steps.SelectMany(item => item.Group.Events).Select(item => item.Id));
        Assert.Equal(before, RuntimeEvents.Snapshot(session));
    }

    [Fact]
    public void Completed_parallel_root_does_not_replace_still_active_root_identity()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Engineer", RunId = "active", Source = RuntimeEventSource.Trex });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Reviewer", RunId = "finished", Source = RuntimeEventSource.Trex });
        var action = RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Agent = "Engineer", RunId = "active", Path = "src/live.cs", Source = RuntimeEventSource.Provider });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentCompleted, Agent = "Reviewer", RunId = "finished", ParentId = "finished", Source = RuntimeEventSource.Trex });
        var snapshot = HomeLiveProjection.Build(session, true);
        Assert.Equal("Engineer", snapshot.Agent);
        Assert.Equal(action.Id, snapshot.CurrentId);
        Assert.Equal(1, snapshot.ActiveAgents);
    }

    [Fact]
    public void Concurrent_root_count_and_reported_model_use_exact_actor_and_run()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Engineer", RunId = "root", Source = RuntimeEventSource.Trex });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Reviewer", RunId = "review", Source = RuntimeEventSource.Trex });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.FileRead, Agent = "Engineer", RunId = "root", Path = "src/live.cs", Source = RuntimeEventSource.Provider });
        session.Runs.Add(new() { RunId = "root", Agent = "Engineer", Model = "reported-root-model", ModelReported = true });
        session.Runs.Add(new() { RunId = "root", Agent = "Wrong actor", Model = "wrong-model", ModelReported = true });
        var snapshot = HomeLiveProjection.Build(session, true);
        Assert.Equal(2, snapshot.ActiveAgents);
        Assert.Equal("reported-root-model", snapshot.Model);
    }

    [Fact]
    public void Native_child_never_inherits_parent_model_or_ends_root_lifecycle()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Engineer", RunId = "root", Source = RuntimeEventSource.Trex });
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.SubAgentStarted, Agent = "Native child", RunId = "root", ParentId = "root", NativeId = "child", Source = RuntimeEventSource.Provider });
        session.Runs.Add(new() { RunId = "root", Agent = "Engineer", Model = "parent-model", ModelReported = true });
        var snapshot = HomeLiveProjection.Build(session, true);
        Assert.Equal("Native child", snapshot.Agent);
        Assert.Empty(snapshot.Model);
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Agent = "Engineer", RunId = "root", ParentId = "root", NativeId = "tool-error", Source = RuntimeEventSource.Synthetic });
        Assert.Equal(1, HomeLiveProjection.Build(session, true).ActiveAgents);
    }

    [Fact]
    public void Selected_model_is_not_reported_model_identity()
    {
        var session = NewSession();
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.AgentStarted, Agent = "Engineer", RunId = "root", Model = "configured-selection", Source = RuntimeEventSource.Trex });
        session.Runs.Add(new() { RunId = "root", Agent = "Engineer", Model = "configured-selection", ModelReported = false });
        Assert.Empty(HomeLiveProjection.Build(session, true).Model);
    }

    [Fact]
    public void Projection_benchmark_records_450_retained_operations_without_UI_or_provider_calls()
    {
        var session = NewSession();
        for (var index = 0; index < 450; index++) Append(session, RuntimeEventKind.ToolStarted, "Operation " + index, native: "operation-" + index);
        for (var index = 0; index < 10; index++) HomeLiveProjection.Build(session, true);
        var milliseconds = new double[100];
        for (var index = 0; index < milliseconds.Length; index++)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var snapshot = HomeLiveProjection.Build(session, true);
            milliseconds[index] = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Assert.Equal(450, snapshot.Steps.Length);
        }
        Array.Sort(milliseconds);
        var result = new
        {
            Scope = "HomeLiveProjection only; excludes layout, rendering, input, native DPI, and provider execution",
            RetainedEvents = 450, WarmupIterations = 10, MeasuredIterations = 100,
            MedianMilliseconds = (milliseconds[49] + milliseconds[50]) / 2,
            P95Milliseconds = milliseconds[94], MaximumMilliseconds = milliseconds[^1],
        };
        var json = System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        var output = Environment.GetEnvironmentVariable("TREX_PREMIUM_VISUAL_OUTPUT");
        if (!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "home-projection-benchmark.json"), json);
        }
    }

    [Fact]
    public void A_finished_run_that_saved_files_says_how_many_before_it_points_at_the_result()
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-saved-" + Guid.NewGuid().ToString("N") + ".md");
        File.WriteAllText(path, "saved");
        try
        {
            var session = NewSession();
            session.Status = SessionStatus.Complete;
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Path = path });
            Assert.Equal("1 file saved, review it below", HomeLiveProjection.Build(session, false).Headline);

            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Path = path });
            Assert.Equal("2 files saved, review them below", HomeLiveProjection.Build(session, false).Headline);

            // A scratch file is not something the run saved for the person, so the headline stays the general one.
            session.Artifacts.Clear();
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Path = path, Intermediate = true });
            Assert.Equal("Review the result below", HomeLiveProjection.Build(session, false).Headline);
        }
        finally { File.Delete(path); }
    }

    private static Session NewSession() => new() { Status = SessionStatus.Running, Request = "Synthetic projection review" };
    private static RuntimeEvent Append(Session session, RuntimeEventKind kind, string title, string path = "", string native = "", int? exit = null)
        => RuntimeEvents.Append(session, new() { Kind = kind, Title = title, Source = RuntimeEventSource.Synthetic,
            Agent = "Engineer", Provider = "Local fixture", Model = "selected-model", RunId = "run", TaskId = "task", ParentId = "run", NativeId = native, Path = path, ExitCode = exit });
}
