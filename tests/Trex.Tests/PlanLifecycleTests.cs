using System.Text;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Artifacts;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Execution plan lifecycle: blocked vs failed, dependency propagation, persistence, verification.</summary>
public class PlanLifecycleTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static Session SessionOf(params TaskItem[] tasks)
    {
        var session = new Session { Request = "Lion and rabbit scene" };
        session.Tasks.AddRange(tasks);
        return session;
    }

    private static TaskItem Task(string id, TaskState state, string phase = "", params string[] deps) =>
        new() { Id = id, Title = id, Objective = "do " + id, Agent = "codex", State = state, Phase = phase, Dependencies = deps.ToList() };

    [Fact]
    public void Progress_is_counted_from_real_states_and_never_hides_unfinished_work()
    {
        var session = SessionOf(Task("task-0001", TaskState.Done, "Planning"), Task("task-0002", TaskState.Failed, "Generation"),
            Task("task-0003", TaskState.Queued, "Generation", "task-0002"), Task("task-0004", TaskState.Running, "Validation"),
            Task("task-0005", TaskState.Blocked, "Validation"), Task("task-0006", TaskState.Queued, "Validation"));
        var plan = PlanSnapshot.Build(session);
        Assert.Equal((6, 1, 1, 1, 1, 2), (plan.Total, plan.Completed, plan.Running, plan.Pending, plan.Failed, plan.Blocked));
        Assert.Equal(16, plan.Percent);
        Assert.True(plan.Unfinished);
        Assert.Equal(["Planning", "Generation", "Validation"], plan.Phases.Select(phase => phase.Name));
        Assert.Equal(PlanStatus.Blocked, plan.Phases[1].Tasks[1].Status);   // queued behind a failed prerequisite: cannot start
        Assert.Contains("task-0002", plan.Phases[1].Tasks[1].Detail);
    }

    [Fact]
    public void Unrequested_optional_review_does_not_count_against_progress()
    {
        var review = Task("task-0002", TaskState.Skipped);
        review.OptionalReview = true;
        var plan = PlanSnapshot.Build(SessionOf(Task("task-0001", TaskState.Done), review));
        Assert.Equal(100, plan.Percent);
        Assert.False(plan.Unfinished);
    }

    [Fact]
    public void Plan_fields_survive_a_save_and_reload()
    {
        using var sandbox = new Sandbox("plan-persist");
        var task = Task("task-0001", TaskState.Blocked, "Generation");
        task.ExpectedOutput = "scene.blend"; task.BlockKind = "permission"; task.Remedy = "Allow commands"; task.ArtifactChecks = ["scene.blend: Valid"];
        task.BlockedBy = ["task-0000"];
        var session = SessionOf(task);
        var store = new SessionStore(sandbox.Platform.Paths.Sessions);
        store.Save(session);
        var loaded = new SessionStore(sandbox.Platform.Paths.Sessions).Load(session.Id)!;
        var restored = loaded.Tasks.Single();
        Assert.Equal(("Generation", "scene.blend", "permission", "Allow commands"), (restored.Phase, restored.ExpectedOutput, restored.BlockKind, restored.Remedy));
        Assert.Equal(["scene.blend: Valid"], restored.ArtifactChecks);
        Assert.Equal(["task-0000"], restored.BlockedBy);
        Assert.Equal(PlanSnapshot.Build(session).Total, PlanSnapshot.Build(loaded).Total);
    }

    [Fact]
    public void Leader_plan_carries_phase_and_expected_output()
    {
        var plan = LeaderPlanParser.Parse("""{"goal_status":"CONTINUE","tasks":[{"id":"a","title":"A","objective":"Do A","executor":"codex","phase":"Scene planning","expected_output":"plan.md"}]}""",
            [], name => name);
        Assert.Equal(("Scene planning", "plan.md"), (plan.Tasks[0].Phase, plan.Tasks[0].ExpectedOutput));
    }

    [Fact]
    public void Glb_check_accepts_a_real_blender_export_and_rejects_truncation_and_empty_scenes()
    {
        var real = ArtifactVerifier.Verify(Fixture("blender-four-colored-boxes.glb"));
        Assert.Equal(ArtifactCheck.Valid, real.Check);
        Assert.Contains("mesh", real.Detail);
        using var sandbox = new Sandbox("glb-verify");
        var truncated = Path.Combine(sandbox.Project, "cut.glb");
        File.WriteAllBytes(truncated, File.ReadAllBytes(Fixture("blender-four-colored-boxes.glb")).AsSpan(0, 200).ToArray());
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(truncated).Check);
        var json = Encoding.UTF8.GetBytes("""{"asset":{"version":"2.0"}}""" + "   ");
        var empty = Path.Combine(sandbox.Project, "empty-scene.glb");
        using (var stream = File.Create(empty))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(20 + json.Length));
            writer.Write((uint)json.Length); writer.Write(0x4E4F534Au); writer.Write(json);
        }
        var result = ArtifactVerifier.Verify(empty);
        Assert.Equal(ArtifactCheck.Invalid, result.Check);
        Assert.Contains("no meshes", result.Detail);
    }

    [Fact]
    public void Blend_png_and_empty_file_checks()
    {
        using var sandbox = new Sandbox("blend-verify");
        var good = Path.Combine(sandbox.Project, "a.blend");
        File.WriteAllBytes(good, Encoding.ASCII.GetBytes("BLENDER-v405").Concat(new byte[2000]).ToArray());
        Assert.Equal(ArtifactCheck.Valid, ArtifactVerifier.Verify(good).Check);
        var fake = Path.Combine(sandbox.Project, "b.blend");
        File.WriteAllText(fake, new string('x', 4000));
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(fake).Check);
        var empty = Path.Combine(sandbox.Project, "c.png");
        File.WriteAllBytes(empty, []);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(empty).Check);
        File.WriteAllBytes(empty, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(empty).Check);
        Assert.Contains("Reopening in Blender was not verified", ArtifactVerifier.Verify(good).Detail);
    }

    [Fact]
    public async Task A_step_that_goes_on_from_an_earlier_ones_file_is_not_a_failure()
    {
        using var box = new Sandbox("plan-builds-on");
        box.Mode("agy", "edits-inputs");
        box.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Three steps on one another.","tasks":[
              {"id":"scene","title":"Scene","objective":"Create scene.txt","executor":"Codex","dependencies":[],"affected_files":["scene.txt"],"capabilities":["none"]},
              {"id":"layout","title":"Layout","objective":"Create layout.txt","executor":"Antigravity","dependencies":["scene"],"affected_files":["layout.txt"]},
              {"id":"final","title":"Final","objective":"Create final.txt","executor":"Codex","dependencies":["scene","layout"],"affected_files":["final.txt"]}]}
            """);
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Chain", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []).RunAsync(default);

        Assert.Contains("more", File.ReadAllText(Path.Combine(box.Project, "scene.txt")));
        Assert.All(session.Tasks, task => Assert.True(task.State == TaskState.Done, task.Title + ": " + task.State + " " + task.Error));
        Assert.Equal(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public void A_file_somebody_else_changed_is_still_noticed()
    {
        var at = DateTimeOffset.UtcNow;
        TaskItem Step(string id, int from, int to, params string[] files) => new() { Id = id, Started = at.AddMinutes(from), Ended = at.AddMinutes(to), AffectedFiles = [.. files] };
        var first = Step("a", 0, 1, "scene.py");
        Assert.True(RequestEngine.WrittenSince(".", [first, Step("b", 2, 3, "other.py")], "scene.py", first)); // a later step that writes
        Assert.False(RequestEngine.WrittenSince(".", [first, Step("b", 2, 3)], "scene.py", first)); // a later step that only reads
        Assert.False(RequestEngine.WrittenSince(".", [first, Step("b", -2, -1, "scene.py")], "scene.py", first)); // an earlier step
        Assert.False(RequestEngine.WrittenSince(".", [first], "scene.py", first)); // nobody in this request
    }

    [Theory]
    [InlineData("gui.err", ArtifactCheck.NotChecked)]
    [InlineData("__init__.py", ArtifactCheck.NotChecked)]
    [InlineData("main.py", ArtifactCheck.Invalid)]
    [InlineData("report.txt", ArtifactCheck.Invalid)]
    public void An_empty_file_counts_against_a_task_only_where_it_should_hold_something(string name, ArtifactCheck expected)
    {
        using var box = new Sandbox("empty-files");
        var path = Path.Combine(box.Project, name);
        File.WriteAllBytes(path, []);
        Assert.Equal(expected, ArtifactVerifier.Verify(path).Check);
    }

    [Fact]
    public async Task Permission_denial_is_blocked_with_a_remedy_dependents_wait_and_unrelated_work_continues()
    {
        using var box = new Sandbox("plan-denied");
        box.Mode("agy", "execution-denied-exit-zero");
        box.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Chain plus independent.","tasks":[
              {"id":"script","title":"Write script","objective":"Create fixture.txt","executor":"Antigravity","phase":"Generation","expected_output":"fixture.txt","dependencies":[],"affected_files":["fixture.txt"]},
              {"id":"render","title":"Render","objective":"Create render.txt","executor":"Antigravity","phase":"Generation","dependencies":["script"],"affected_files":["render.txt"]},
              {"id":"final","title":"Verify","objective":"Check render.txt","executor":"Antigravity","phase":"Validation","dependencies":["render"],"affected_files":[]},
              {"id":"other","title":"Other work","objective":"Create other.txt","executor":"Codex","phase":"Generation","dependencies":[],"affected_files":["other.txt"]}]}
            """);
        var core = box.Core(); core.Settings.AutoFailover = false; // with failover off a blocked command stays blocked
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Chain", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []).RunAsync(default);

        var script = session.Tasks.Single(task => task.Title == "Write script");
        Assert.Equal(TaskState.Blocked, script.State);
        Assert.Equal("permission", script.BlockKind);
        Assert.Contains("will not retry", script.Remedy);
        Assert.StartsWith("Not verified", script.Verification);
        var render = session.Tasks.Single(task => task.Title == "Render");
        Assert.Equal((TaskState.Blocked, "dependency"), (render.State, render.BlockKind));
        Assert.Equal([script.Id], render.BlockedBy);
        Assert.Contains(script.Id.Replace("task-000", "#"), render.Error);
        var final = session.Tasks.Single(task => task.Title == "Verify");
        Assert.Equal((TaskState.Blocked, "dependency"), (final.State, final.BlockKind));
        Assert.Equal(TaskState.Done, session.Tasks.Single(task => task.Title == "Other work").State);
        Assert.True(File.Exists(Path.Combine(box.Project, "other.txt")));
        Assert.False(File.Exists(Path.Combine(box.Project, "render.txt")));

        var plan = PlanSnapshot.Build(session);
        Assert.Equal((1, 3), (plan.Completed, plan.Blocked));
        Assert.NotEqual(SessionStatus.Complete, session.Status);
        Assert.DoesNotContain(session.Tasks, task => task.Error.Contains("Did not run: a task it depends on"));
    }

    [Fact]
    public async Task A_command_blocked_by_one_provider_fails_over_to_another_agent_and_the_chain_completes()
    {
        using var box = new Sandbox("plan-denied-failover");
        box.Mode("agy", "execution-denied-exit-zero");
        box.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Chain.","tasks":[
              {"id":"script","title":"Write script","objective":"Create fixture.txt","executor":"Antigravity","phase":"Generation","expected_output":"fixture.txt","dependencies":[],"affected_files":["fixture.txt"]},
              {"id":"render","title":"Render","objective":"Create render.txt","executor":"Antigravity","phase":"Generation","dependencies":["script"],"affected_files":["render.txt"]}]}
            """);
        var core = box.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var session = await core.CreateRequest(box.Project, "Chain", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []).RunAsync(default);

        Assert.All(session.Tasks, task => Assert.Equal(TaskState.Done, task.State));
        Assert.All(session.Tasks, task => Assert.NotEqual("antigravity", task.Agent));
        Assert.Contains(session.Runs, run => run.AgentId == "antigravity" && run.Outcome == nameof(RunOutcome.Failed));
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.WriteInspectionRequired);
        Assert.True(File.Exists(Path.Combine(box.Project, "render.txt")));
    }

    [Fact]
    public async Task Resume_never_replays_permission_blocked_work_until_the_user_retries_it_then_finishes_only_the_rest()
    {
        using var box = new Sandbox("plan-resume");
        box.Mode("agy", "execution-denied-exit-zero");
        box.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Chain plus independent.","tasks":[
              {"id":"script","title":"Write script","objective":"Create fixture.txt","executor":"Antigravity","dependencies":[],"affected_files":["fixture.txt"]},
              {"id":"render","title":"Render","objective":"Create render.txt","executor":"Antigravity","dependencies":["script"],"affected_files":["render.txt"]},
              {"id":"other","title":"Other work","objective":"Create other.txt","executor":"Codex","dependencies":[],"affected_files":["other.txt"]}]}
            """);
        var core = box.Core(); core.Settings.AutoFailover = false; // with failover off a blocked command stays blocked
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var first = await core.CreateRequest(box.Project, "Chain", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], []).RunAsync(default);

        // Reopened from disk: the plan, the blocks and their causes are all still there.
        var saved = core.Sessions.Load(first.Id)!;
        Assert.Equal(3, PlanSnapshot.Build(saved).Total);
        Assert.Equal(("permission", "dependency"), (saved.Tasks.Single(t => t.Title == "Write script").BlockKind, saved.Tasks.Single(t => t.Title == "Render").BlockKind));
        // Nothing can start by itself, and the blocked task is offered only as an explicit user choice.
        Assert.False(RequestEngine.CanResumePlan(saved));
        Assert.True(RequestEngine.CanRetryPermissionBlocked(saved));
        var otherAttempts = saved.Tasks.Single(t => t.Title == "Other work").Attempts;
        var scriptAttempts = saved.Tasks.Single(t => t.Title == "Write script").Attempts;

        box.Mode("agy", "");                               // the user fixed the provider permission
        Assert.Equal(1, RequestEngine.ReleasePermissionBlocked(saved, core.Sessions));
        Assert.True(RequestEngine.CanResumePlan(saved));
        var resumed = await core.CreateRequest(box.Project, saved.Request, new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["codex", "antigravity"]), profile, [], [], resumeSession: saved).RunAsync(default);

        Assert.True(resumed.Tasks.Single(t => t.Title == "Write script").State == TaskState.Done, string.Join(" | ", resumed.Tasks.Select(t => $"{t.Title} {t.State} {t.BlockKind} {t.Error}").Concat(resumed.Timeline.TakeLast(8).Select(e => e.Text))));
        Assert.Equal(TaskState.Done, resumed.Tasks.Single(t => t.Title == "Render").State);
        Assert.Equal(otherAttempts, resumed.Tasks.Single(t => t.Title == "Other work").Attempts);   // finished work was not run again
        Assert.Equal(scriptAttempts + 1, resumed.Tasks.Single(t => t.Title == "Write script").Attempts);
        Assert.True(File.Exists(Path.Combine(box.Project, "render.txt")));
        Assert.Equal(first.Id, resumed.Id);
    }
}
