using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TirexNativeSessionTests
{
    [Fact]
    public void Recovery_is_idempotent_and_rejects_another_project_or_restricted_provenance()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "native.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id) with { ReadGlobal = false, ReadImports = false };
        var session = new Session { Project = box.Project, Request = "Certificate decision", Status = SessionStatus.Complete,
            Messages = [new() { Type = MessageType.Result, Text = "Decision: retain certificate provenance." }] };
        NativeSessionRecorder.Capture(store, grant, session);
        NativeSessionRecorder.Capture(store, grant, session);
        Assert.Single(store.Activities(grant, ""));
        Assert.Single(store.Search(grant, "certificate provenance"));
        var other = MemoryGrant.User(store.Project(Path.Combine(box.Root, "other")).Id);
        Assert.Throws<UnauthorizedAccessException>(() => NativeSessionRecorder.Capture(store, other, session));
        Assert.Empty(store.Activities(other, ""));
        var restricted = new Session { Project = box.Project, Request = "Restricted context", Status = SessionStatus.Complete,
            Messages = [new() { Type = MessageType.Result, Text = "Decision: imported restricted evidence must retain its boundary." }] };
        NativeSessionRecorder.Capture(store, grant with { ReadImports = true }, restricted);
        Assert.Empty(store.Search(grant, "restricted evidence"));
        var recovered = new Session { Project = box.Project, Request = "Recovered restricted session", Status = SessionStatus.Complete,
            MemoryContextHadImports = true, MemoryContextHadGlobal = true,
            Messages = [new() { Type = MessageType.Result, Text = "Decision: private imported source must not escape its original boundary." }] };
        NativeSessionRecorder.Capture(store, grant, recovered);
        Assert.Empty(store.Search(grant, "private imported source"));
        Assert.DoesNotContain(store.Activities(grant, ""), entry => entry.SessionId == recovered.Id);
    }

    [Fact]
    public async Task Direct_session_decisions_become_unverified_project_evidence_without_import()
    {
        using var box = new Sandbox(); box.Mode("codex", "native-decision");
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        profile.MemoryEnabled = true; profile.MemoryAllowAgentWrites = true;
        box.LeaderPlans("Decision: keep certificate signing inside the project boundary.");
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var engine = core.CreateRequest(box.Project, "Explain certificate signing", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Ask);
        await engine.RunAsync(default);
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id) with { ReadImports = false };
        Assert.True(engine.Session.MemoryCaptureError.Length == 0, engine.Session.MemoryCaptureError);
        Assert.Contains(engine.Session.Messages, message => message.Type == MessageType.Result && message.Text.Contains("Decision:"));
        Assert.Contains(core.Memory.Activities(grant, ""), entry => entry.Id == "session-" + engine.Session.Id && entry.Decisions.Length > 0);
        var record = Assert.Single(core.Memory.Search(grant, "certificate signing").Select(hit => hit.Record));
        Assert.Equal(MemoryStatus.NeedsVerification, record.Status);
        Assert.Equal("session", record.Source.Type);
        Assert.Contains(engine.Session.Id, record.Source.Reference);
        Assert.Empty(new MemoryIngestion(core.Memory).Search(MemoryGrant.User(grant.ProjectId), "certificate signing"));
        var other = MemoryGrant.User(core.Memory.Project(Path.Combine(box.Root, "another-project")).Id);
        Assert.Empty(core.Memory.Search(other, "certificate signing"));
    }

    [Fact]
    public async Task Disabled_memory_or_denied_durable_writes_never_promote_a_direct_result()
    {
        using var box = new Sandbox(); box.Mode("codex", "native-decision");
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project);
        profile.MemoryEnabled = true; profile.MemoryAllowAgentWrites = false;
        box.LeaderPlans("Decision: keep analysis artifacts local to this project.");
        var engine = core.CreateRequest(box.Project, "Explain analysis artifacts", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], [], mode: ChatMode.Ask);
        await engine.RunAsync(default);
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id);
        Assert.Empty(core.Memory.Search(grant, "certificate signing"));
        Assert.Contains(core.Memory.Activities(grant, ""), entry => entry.SessionId == engine.Session.Id);
    }

    [Fact]
    public async Task Observed_command_exit_and_output_are_retained_without_inventing_test_success()
    {
        using var box = new Sandbox(); box.Mode("codex", "observed-tests");
        var core = box.Core();
        var profile = core.SettingsStore.LoadProject(box.Project); profile.MemoryEnabled = true;
        box.LeaderPlans("The requested explanation is complete. Claimed 999 tests passed.");
        var engine = core.CreateRequest(box.Project, "Explain test evidence", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]), profile, [], []);
        await engine.RunAsync(default);
        var grant = MemoryGrant.User(core.Memory.Project(box.Project).Id);
        var summary = Assert.Single(core.Memory.Activities(grant, ""), entry => entry.Id == "session-" + engine.Session.Id);
        Assert.Contains(summary.Tests, text => text.Contains("dotnet test") && text.Contains("exit code 0") && text.Contains("2 passed"));
        Assert.DoesNotContain(summary.Tests, text => text.Contains("999"));
    }
}
