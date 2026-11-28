using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using System.Text.Json.Serialization;

namespace Trex.Tests;

public sealed class TrexStorageReliabilityTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(268435455L)]
    [InlineData(null)]
    public async Task Low_or_unknown_storage_blocks_before_any_provider_and_preserves_request(long? free)
    {
        using var box = new Sandbox("storage-preflight"); var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var before = box.FakeLog();
        const string original = "Optimize this game without losing my original request.";
        var engine = new RequestEngine(new RequestOptions
        {
            Project = box.Project, StorageRoot = box.Home, Request = original, Members = members, Leader = members[0],
            StorageAvailableBytes = _ => free,
        }, core.Registry, new ScriptedHost(), core.Sessions);
        var session = await engine.RunAsync(default);
        Assert.Equal(SessionStatus.StartFailed, session.Status); Assert.Equal("Storage needs attention", session.Outcome!.Headline);
        Assert.Equal(original, session.Request); Assert.Empty(session.Runs); Assert.Empty(session.Tasks);
        Assert.Equal(before, box.FakeLog()); Assert.Contains(session.Events, item => item.NativeType == "storage_preflight");
        Assert.Equal(original, core.Sessions.Load(session.Id)!.Request);
        Assert.DoesNotContain("quota", session.Outcome.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Storage_reserve_checks_history_and_project_and_accepts_exact_boundary()
    {
        Assert.Equal("", StorageCapacity.Preflight(["history", "project"], _ => StorageCapacity.MinimumTaskFreeBytes));
        Assert.Contains("Low disk space", StorageCapacity.Preflight(["history", "project"], path => path == "project" ? 0 : long.MaxValue));
        Assert.Contains("could not be verified", StorageCapacity.Preflight(["history"], _ => null));
    }

    [Fact]
    public void Partial_serialization_failure_preserves_original_and_removes_temporary_file()
    {
        using var box = new Sandbox("atomic-storage"); var path = Path.Combine(box.Home, "state.json");
        Json.WriteFile(path, new { retained = "original session evidence" });
        var before = File.ReadAllBytes(path);
        Assert.Throws<IOException>(() => Json.WriteFile(path, new FailingWrite()));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(box.Home, "state.json.*.tmp"));
    }

    [Fact]
    public async Task Concurrent_atomic_writes_use_unique_temporary_names_and_leave_valid_state()
    {
        using var box = new Sandbox("atomic-concurrent"); var path = Path.Combine(box.Home, "state.json");
        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => Json.WriteFile(path, new Payload(index, new string('x', 70000))))));
        var result = Json.ReadFile<Payload>(path)!;
        Assert.InRange(result.Index, 0, 7); Assert.Equal(70000, result.Text.Length);
        Assert.Empty(Directory.GetFiles(box.Home, "state.json.*.tmp"));
    }

    private sealed record Payload(int Index, string Text);
    private sealed class FailingWrite
    {
        [JsonPropertyOrder(0)] public string First => new('x', 100000);
        [JsonPropertyOrder(1)] public string Failure => throw new IOException("Synthetic disk-full write failure.");
    }
}
