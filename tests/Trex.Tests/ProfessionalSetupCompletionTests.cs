using Trex.Core.Settings;
using Trex.Core.Skills;
using Trex.Core.Memory;
using Trex.Core.Connections;

namespace Trex.Tests;

public sealed class ProfessionalSetupCompletionTests
{
    [Fact]
    public async Task Setup_journal_survives_restart_and_undo_keeps_shared_and_preexisting_installs()
    {
        using var box = new Sandbox(); var manager = new SkillManager(box.Platform); var settings = new TrexSettings();
        settings.EnabledAgents.Add("codex"); // This attachment fixture explicitly chooses a compatible worker.
        var service = new SkillSetupService(manager, settings, () => { });
        await service.ApplyAsync("tirex-design-workflow", "design", true, true, null, default);
        var journal = new SkillSetupJournal(manager, settings, () => { });
        var job = journal.Begin("software-builder", ["tirex-design-workflow", "tirex-software-workflow"]);
        await journal.ExecuteAsync(job.Id, "tirex-design-workflow", "Attach", () => service.ApplyAsync("tirex-design-workflow", "software-builder", true, true, null, default));
        await journal.ExecuteAsync(job.Id, "tirex-software-workflow", "Install and attach", () => service.ApplyAsync("tirex-software-workflow", "software-builder", true, true, null, default));
        var restarted = new SkillSetupJournal(new SkillManager(box.Platform), settings, () => { });
        Assert.All(restarted.Latest("software-builder")!.Items, item => Assert.Equal(SetupItemState.Completed, item.State));
        settings.TeamSkills["another-team"] = ["tirex-software-workflow"];
        await restarted.UndoAsync(job.Id, new HashSet<string> { "tirex-design-workflow", "tirex-software-workflow" });
        Assert.Equal(2, manager.Installed().Count);
        Assert.Empty(settings.TeamSkills["software-builder"]);
        Assert.Contains("tirex-design-workflow", settings.TeamSkills["design"]);
        Assert.Contains("tirex-software-workflow", settings.TeamSkills["another-team"]);
    }

    [Fact]
    public async Task Journal_records_failed_actions_and_undo_only_removes_approved_new_unused_install()
    {
        using var box = new Sandbox(); var manager = new SkillManager(box.Platform); var settings = new TrexSettings();
        var journal = new SkillSetupJournal(manager, settings, () => { });
        var service = new SkillSetupService(manager, settings, () => { });
        var job = journal.Begin("software-builder", ["tirex-software-workflow"]);
        await Assert.ThrowsAsync<IOException>(() => journal.ExecuteAsync(job.Id, "tirex-software-workflow", "Failure", () => throw new IOException("offline")));
        Assert.Equal(SetupItemState.Failed, journal.Latest("software-builder")!.Items[0].State);
        await journal.ExecuteAsync(job.Id, "tirex-software-workflow", "Retry", () => service.ApplyAsync("tirex-software-workflow", "software-builder", true, true, null, default));
        await journal.UndoAsync(job.Id, new HashSet<string> { "tirex-software-workflow" });
        Assert.Empty(manager.Installed());
    }

    [Fact]
    public async Task Undo_preserves_new_install_when_content_was_changed_after_setup()
    {
        using var box = new Sandbox(); var manager = new SkillManager(box.Platform); var settings = new TrexSettings();
        var journal = new SkillSetupJournal(manager, settings, () => { }); var setup = new SkillSetupService(manager, settings, () => { });
        var job = journal.Begin("design", ["tirex-design-workflow"]);
        await journal.ExecuteAsync(job.Id, "tirex-design-workflow", "Install", () => setup.ApplyAsync("tirex-design-workflow", "design", true, true, null, default));
        var installed = Assert.Single(manager.Installed()); File.AppendAllText(Path.Combine(installed.Folder, "SKILL.md"), "\nUser edit to preserve.\n");
        await journal.ExecuteAsync(job.Id, installed.Id, "Validate without changing content", () => Task.CompletedTask);
        await journal.UndoAsync(job.Id, new HashSet<string> { installed.Id });
        Assert.Single(manager.Installed()); Assert.True(File.Exists(Path.Combine(installed.Folder, "SKILL.md")));
    }

    [Fact]
    public async Task Undo_reports_managed_package_cleanup_failure_and_does_not_claim_success_on_retry()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows FileShare.None provides this fixture's locked-delete semantics.
        using var box = new Sandbox(); var manager = new SkillManager(box.Platform); var settings = new TrexSettings();
        var journal = new SkillSetupJournal(manager, settings, () => { }); var setup = new SkillSetupService(manager, settings, () => { });
        var job = journal.Begin("design", ["tirex-design-workflow"]);
        await journal.ExecuteAsync(job.Id, "tirex-design-workflow", "Install", () => setup.ApplyAsync("tirex-design-workflow", "design", true, true, null, default));
        var tools = Path.Combine(box.Platform.Paths.DataRoot, "tools", "tirex-design-workflow"); Directory.CreateDirectory(tools);
        using var locked = new FileStream(Path.Combine(tools, "locked.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<IOException>(() => journal.UndoAsync(job.Id, new HashSet<string> { "tirex-design-workflow" }));
        Assert.Equal(SetupItemState.Failed, journal.Latest("design")!.Items[0].State);
        await Assert.ThrowsAsync<IOException>(() => journal.UndoAsync(job.Id, new HashSet<string> { "tirex-design-workflow" }));
    }

    [Theory]
    [InlineData("\"]")]
    [InlineData("\\q\"}")]
    [InlineData("\" \"missing separator\"}")]
    public async Task Oversized_exclusion_still_rejects_invalid_JSON_grammar(string ending)
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var file = Path.Combine(box.Root, "malformed.json");
        await File.WriteAllTextAsync(file, "[{\"oversized\":\"" + new string('x', MemoryStreamingReview.MaxItemBytes) + ending + "]");
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => new MemoryStreamingReview(store).PreviewAsync(file));
    }

    [Fact]
    public async Task Oversized_entry_with_invalid_UTF8_is_not_accepted_as_a_skippable_record()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var file = Path.Combine(box.Root, "invalid-utf8.json");
        var bytes = System.Text.Encoding.UTF8.GetBytes("[{\"oversized\":\"" + new string('x', MemoryStreamingReview.MaxItemBytes) + "\"}]"); bytes[100] = 0xFF;
        await File.WriteAllBytesAsync(file, bytes);
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => new MemoryStreamingReview(store).PreviewAsync(file));
    }

    [Fact]
    public async Task Oversized_valid_JSON_keeps_numbers_literals_escapes_and_split_UTF8_valid()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var file = Path.Combine(box.Root, "valid-large.json");
        await File.WriteAllTextAsync(file, "[{\"large\":\"" + new string('é', MemoryStreamingReview.MaxItemBytes) + "\",\"extra\":[true,false,null,-0,1.2e-3,{\"key\":\"\\u4e2d\\n\\\"\"}]}]");
        var preview = await new MemoryStreamingReview(store).PreviewAsync(file);
        Assert.NotNull(Assert.Single(preview.Summaries).Problem);
    }

    [Fact]
    public async Task Team_probe_cancel_stops_new_work_and_timeout_does_not_report_success()
    {
        var started = 0;
        var requests = Enumerable.Range(0, 12).Select(index => new TeamProbeRequest(index.ToString(), async token =>
        { Interlocked.Increment(ref started); await Task.Delay(10000, token); return new McpProbeResult(true, "never", [], "", TimeSpan.Zero); })).ToArray();
        using var cancellation = new CancellationTokenSource(30);
        var results = await new TeamProbeScheduler().RunAsync(requests, cancellation.Token);
        Assert.InRange(started, 1, 4); Assert.All(results, result => Assert.Equal(TeamProbeState.Cancelled, result.State));
        var timed = await new TeamProbeScheduler().RunAsync(requests, default, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100));
        Assert.DoesNotContain(timed, result => result.State == TeamProbeState.Passed);
    }

    [Fact]
    public void Interrupted_journal_reopens_as_cancelled_without_claiming_completion()
    {
        using var box = new Sandbox(); var manager = new SkillManager(box.Platform); var settings = new TrexSettings();
        var journal = new SkillSetupJournal(manager, settings, () => { }); var job = journal.Begin("design", ["tirex-design-workflow"]);
        Trex.Core.Json.WriteFile(Path.Combine(box.Platform.Paths.Skills, "setup-jobs", job.Id + ".json"), job with { Items = [job.Items[0] with { State = SetupItemState.Running }] });
        Assert.Equal(SetupItemState.Cancelled, new SkillSetupJournal(manager, settings, () => { }).Latest("design")!.Items[0].State);
    }

    [Fact]
    public async Task Oversized_export_entry_is_visible_and_other_explicit_selections_can_import()
    {
        using var box = new Sandbox(); var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var file = Path.Combine(box.Root, "export.json");
        const string chat = """{"id":"good","title":"Decision","current_node":"m","mapping":{"m":{"parent":null,"message":{"id":"m","author":{"role":"user"},"content":{"parts":["Keep source authority"]}}}}}""";
        await File.WriteAllTextAsync(file, "[" + chat + ", {\"oversized\":\"" + new string('x', MemoryStreamingReview.MaxItemBytes) + "\"}," + chat.Replace("good", "other") + "]");
        var service = new MemoryStreamingReview(store); var preview = await service.PreviewAsync(file);
        Assert.Equal(3, preview.Summaries.Count); Assert.NotNull(preview.Summaries[1].Problem);
        var result = await service.ImportAsync(preview, MemoryGrant.User(store.Project(box.Project).Id), new HashSet<int> { 0, 2 });
        Assert.Equal(2, result.Imported);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(preview, MemoryGrant.User(store.Project(box.Project).Id), new HashSet<int> { 1 }));
    }

    [Fact]
    public void Handshake_result_cannot_replace_an_agent_tool_check()
    {
        using var box = new Sandbox(); var checks = new ConnectionCheckStore(box.Platform);
        checks.Record(new() { SkillId = "fixture", Agent = "codex", Ok = true, ToolSeen = true, Configuration = "original" });
        checks.RecordHandshake(new() { SkillId = "fixture", Agent = "T-Rex handshake", Ok = false, Message = "Failed handshake" });
        Assert.True(checks.Get("fixture")!.ToolSeen);
        Assert.False(checks.GetHandshake("fixture")!.Ok);
    }

    [Fact]
    public async Task Aggregate_probe_scheduler_bounds_concurrency_and_cancellation_without_AI()
    {
        var running = 0; var maximum = 0;
        var requests = Enumerable.Range(0, 10).Select(i => new TeamProbeRequest(i.ToString(), async token =>
        {
            var count = Interlocked.Increment(ref running); int prior;
            do { prior = maximum; } while (count > prior && Interlocked.CompareExchange(ref maximum, count, prior) != prior);
            try { await Task.Delay(30, token); return new(true, "fixture", [], "handshake only", TimeSpan.Zero); }
            finally { Interlocked.Decrement(ref running); }
        })).ToArray();
        var results = await new TeamProbeScheduler().RunAsync(requests, default);
        Assert.InRange(maximum, 1, 4); Assert.All(results, result => Assert.Equal(TeamProbeState.Passed, result.State));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var cancelled = await new TeamProbeScheduler().RunAsync(requests, cancellation.Token);
        Assert.All(cancelled, result => Assert.Equal(TeamProbeState.Cancelled, result.State));
        Assert.Equal(0, running);
    }
}
