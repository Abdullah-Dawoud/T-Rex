using Trex.Core.Settings;
using Trex.Core.Sessions;

namespace Trex.Tests;

public class PerChatAgentsAndBackupTests
{
    [Fact]
    public void Two_chats_choose_different_models_for_the_same_agent_without_touching_saved_settings()
    {
        using var sandbox = new Sandbox("chat-models");
        var core = sandbox.Core();
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/saved" };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);

        var chatA = core.BuildMembers(profile, agentIds: ["opencode"], modelOverrides: new Dictionary<string, string> { ["opencode"] = "fixture/chat-a" });
        var chatB = core.BuildMembers(profile, agentIds: ["opencode"], modelOverrides: new Dictionary<string, string> { ["opencode"] = "fixture/chat-b" });
        var plain = core.BuildMembers(profile, agentIds: ["opencode"]);

        Assert.Equal("fixture/chat-a", Assert.Single(chatA).Model);
        Assert.Equal("fixture/chat-b", Assert.Single(chatB).Model);
        Assert.Equal("fixture/saved", Assert.Single(plain).Model);
        Assert.Equal("fixture/saved", core.Settings.AgentOptions["opencode"].Model);
    }

    [Fact]
    public void Each_chat_keeps_its_own_agents_and_models_when_saved_and_loaded()
    {
        using var sandbox = new Sandbox("chat-agents");
        var core = sandbox.Core();
        var a = new Session { Id = "a", Request = "one", AgentIds = ["codex"], AgentModels = new() { ["codex"] = "m-a" } };
        var b = new Session { Id = "b", Request = "two", AgentIds = ["opencode", "antigravity"] };
        Assert.True(core.Sessions.Save(a));
        Assert.True(core.Sessions.Save(b));
        var loadedA = core.Sessions.Load("a")!;
        var loadedB = core.Sessions.Load("b")!;
        Assert.Equal(["codex"], loadedA.AgentIds);
        Assert.Equal("m-a", loadedA.AgentModels!["codex"]);
        Assert.Equal(["opencode", "antigravity"], loadedB.AgentIds);
        Assert.Null(loadedB.AgentModels);
    }

    [Fact]
    public void A_project_backup_model_is_used_and_beats_the_app_backup()
    {
        using var sandbox = new Sandbox("backup-wiring");
        var core = sandbox.Core();
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main", BackupModel = "fixture/app-backup" };
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        Assert.Equal("fixture/app-backup", core.BackupModelsFor(profile)["opencode"]);
        profile.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/p-main", BackupModel = "fixture/p-backup" };
        Assert.Equal("fixture/p-backup", core.BackupModelsFor(profile)["opencode"]);
    }

    /// <summary>Regression: OpenCode's saved backup, opencode/flint-40b-free, was gone from its model list, so the retry after the main
    /// model ran out of quota failed as well. A backup the list no longer has is not used, and a notice says so.</summary>
    [Fact]
    public void A_backup_missing_from_the_model_list_is_not_used_and_is_reported()
    {
        using var sandbox = new Sandbox("backup-missing");
        var core = sandbox.Core();
        Trex.Core.Json.WriteFile(Path.Combine(sandbox.Platform.Paths.CacheRoot, "models", "opencode.json"),
            Trex.Core.Agents.ModelDiscovery.From([new() { Id = "fixture/main" }, new() { Id = "fixture/listed" }], "Fixture", ""));
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main", BackupModel = "fixture/gone" };
        Assert.False(core.BackupModelsFor(null).ContainsKey("opencode"));
        Assert.Contains(core.StartupNotices, notice => notice.Contains("fixture/gone"));
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main", BackupModel = "fixture/listed" };
        Assert.Equal("fixture/listed", core.BackupModelsFor(null)["opencode"]);
    }

    [Fact]
    public void A_backup_equal_to_the_main_model_is_ignored()
    {
        using var sandbox = new Sandbox("backup-same");
        var core = sandbox.Core();
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/x", BackupModel = "fixture/x" };
        Assert.False(core.BackupModelsFor(null).ContainsKey("opencode"));
    }

    [Fact]
    public void One_folder_runs_one_chat_at_a_time_but_other_folders_and_projectless_chats_run_in_parallel()
    {
        var inA = new Session { Id = "1", Project = Path.Combine(Path.GetTempPath(), "folder-a"), Projectless = false };
        var inB = new Session { Id = "2", Project = Path.Combine(Path.GetTempPath(), "folder-b"), Projectless = false };
        var chat = new Session { Id = "3", Project = Path.Combine(Path.GetTempPath(), "chat-folder"), Projectless = true };
        var running = new[] { inA, inB, chat };
        Assert.Same(inA, FolderRunLock.Holder(running, Path.Combine(Path.GetTempPath(), "folder-a")));
        Assert.Same(inB, FolderRunLock.Holder(running, Path.Combine(Path.GetTempPath(), "folder-b")));
        Assert.Null(FolderRunLock.Holder(running, Path.Combine(Path.GetTempPath(), "folder-c")));
        Assert.Null(FolderRunLock.Holder(running, Path.Combine(Path.GetTempPath(), "chat-folder"))); // a projectless chat never blocks a folder
        Assert.Null(FolderRunLock.Holder(running, ""));
    }
}
