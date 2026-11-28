using Trex.Core.Agents;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Tests;

public sealed class RoleCardinalityTests
{
    [Fact]
    public void Only_one_Leader_a_new_Leader_unsets_the_previous_one()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetLeader(settings, "codex");
        OrchestrationRoles.SetLeader(settings, "claude");
        Assert.True(OrchestrationRoles.IsLeader(settings, "claude"));
        Assert.False(OrchestrationRoles.IsLeader(settings, "codex"));
        Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(settings, "codex"));
    }

    [Fact]
    public void Only_one_Backup_Leader_and_it_cannot_be_the_Leader()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetLeader(settings, "codex");
        Assert.False(OrchestrationRoles.SetBackupLeader(settings, "codex"));
        Assert.True(OrchestrationRoles.SetBackupLeader(settings, "claude"));
        Assert.True(OrchestrationRoles.SetBackupLeader(settings, "opencode"));
        Assert.Equal("opencode", settings.BackupAgent);
        Assert.Equal(AgentRole.Member, OrchestrationRoles.RoleOf(settings, "claude"));
    }

    [Fact]
    public void Many_Backup_Workers_are_kept_in_priority_order()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetLeader(settings, "codex");
        Assert.True(OrchestrationRoles.SetBackupWorker(settings, "claude"));
        Assert.True(OrchestrationRoles.SetBackupWorker(settings, "opencode"));
        Assert.True(OrchestrationRoles.SetBackupWorker(settings, "antigravity"));
        Assert.Equal(["claude", "opencode", "antigravity"], OrchestrationRoles.EffectiveBackupWorkers(settings));
        Assert.Equal("claude", settings.BackupWorker); // the legacy value mirrors the first
        OrchestrationRoles.MoveBackupWorker(settings, "antigravity", -2);
        Assert.Equal(["antigravity", "claude", "opencode"], OrchestrationRoles.WorkerList(settings));
        Assert.Equal("antigravity", settings.BackupWorker);
        Assert.True(OrchestrationRoles.ToggleBackupWorker(settings, "claude"));
        Assert.Equal(["antigravity", "opencode"], OrchestrationRoles.WorkerList(settings));
        Assert.False(OrchestrationRoles.ToggleBackupWorker(settings, "codex")); // the Leader cannot be a Backup Worker
    }

    [Fact]
    public void Changing_an_agent_to_another_role_removes_it_from_the_Backup_Worker_list()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetBackupWorker(settings, "claude");
        OrchestrationRoles.SetBackupWorker(settings, "opencode");
        OrchestrationRoles.SetLeader(settings, "claude");
        Assert.Equal(["opencode"], OrchestrationRoles.WorkerList(settings));
        OrchestrationRoles.SetBackupLeader(settings, "opencode");
        Assert.Empty(OrchestrationRoles.WorkerList(settings));
        Assert.Equal("", settings.BackupWorker);
    }

    [Fact]
    public void A_setting_saved_with_one_Backup_Worker_still_works_and_roles_never_overlap()
    {
        var settings = new TrexSettings { Leader = "codex", BackupAgent = "claude", BackupWorker = "claude" };
        Assert.True(OrchestrationRoles.Normalize(settings));
        Assert.Empty(OrchestrationRoles.WorkerList(settings));
        var legacy = new TrexSettings { BackupWorker = "opencode" };
        Assert.Equal(["opencode"], OrchestrationRoles.WorkerList(legacy));
        Assert.True(OrchestrationRoles.IsBackupWorker(legacy, "opencode"));
    }

    [Fact]
    public void Switching_Backup_Workers_off_leaves_no_effective_worker()
    {
        var settings = new TrexSettings { BackupWorkerEnabled = false };
        OrchestrationRoles.SetBackupWorker(settings, "claude");
        Assert.Empty(OrchestrationRoles.EffectiveBackupWorkers(settings));
        Assert.Equal("", OrchestrationRoles.EffectiveBackupWorker(settings));
    }
}
