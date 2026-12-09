using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexChatRecoveryTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Uncertain_writes_keep_the_conversation_open_in_build_mode()
    {
        var root = Directory.CreateTempSubdirectory("trex-chat-recovery-");
        var project = root.CreateSubdirectory("Project");
        var core = new TrexCore(PlatformFactory.Create(root.CreateSubdirectory("Profile").FullName), releaseUpdatesEnabled: false);
        core.Settings.EnabledAgents = ["antigravity"];
        var workspace = new Workspace(core, project.FullName);
        try
        {
            var checkpoint = new RecoveryCheckpoint { WriteInspectionRequired = true, Reason = "Last provider stopped." };
            var failed = new Session
            {
                Project = project.FullName, Status = SessionStatus.Failed, Request = "Change fixture.txt",
                RecoveryCheckpoints = [checkpoint],
            };
            Assert.True(core.Sessions.Save(failed));
            workspace.ShowSession(failed);
            workspace.SetMode(ChatMode.Build);

            foreach (var text in new[] { "What happened?", "Inspect the workspace.", "Try again.", "Use another agent." })
            {
                var previousId = workspace.Session!.Id;
                Assert.True(await workspace.StartAsync(text, agentIds: ["antigravity"], mode: ChatMode.Build));
                var saved = core.Sessions.Load(workspace.Session!.Id)!;
                Assert.Equal(previousId, saved.ContinuedFrom);
                Assert.Equal(text, saved.Request);
                Assert.Equal(SessionStatus.ExecutionReview, saved.Status);
                Assert.Equal(checkpoint.Id, Assert.Single(saved.RecoveryCheckpoints).Id);
                Assert.Empty(saved.Dispatches);
            }
            Assert.Empty(project.EnumerateFileSystemInfos());
            Assert.Equal(ChatMode.Build, workspace.Mode);
        }
        finally { workspace.Shutdown(); }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Offline_cloud_message_stays_as_an_editable_draft_after_restart()
    {
        var root = Directory.CreateTempSubdirectory("trex-offline-chat-");
        var project = root.CreateSubdirectory("Project");
        var profile = root.CreateSubdirectory("Profile").FullName;
        var core = new TrexCore(PlatformFactory.Create(profile), releaseUpdatesEnabled: false);
        core.Settings.EnabledAgents = ["antigravity"];
        var workspace = new Workspace(core, project.FullName) { NetworkAvailable = () => false };
        const string message = "Explain the purpose of this disposable project.";
        try
        {
            if (workspace.Members().Count == 0) return; // Needs the agent installed on this machine; CI runners have none.
            Assert.False(await workspace.StartAsync(message, agentIds: ["antigravity"], mode: ChatMode.Ask));
            Assert.Equal("network", workspace.DraftQueueReason);
            Assert.Equal(message, workspace.DraftFor(workspace.ComposerChatId));
            Assert.Empty(core.Sessions.List(project.FullName));
        }
        finally { workspace.Shutdown(); }

        var next = new Workspace(new TrexCore(PlatformFactory.Create(profile), releaseUpdatesEnabled: false), project.FullName);
        try
        {
            Assert.Equal(message, next.DraftFor(next.ComposerChatId));
            Assert.Equal("network", next.DraftQueueReason);
            Assert.False(next.IsRunning);
        }
        finally { next.Shutdown(); }
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void The_deferred_offline_message_is_announced_once_when_the_network_returns()
    {
        var root = Directory.CreateTempSubdirectory("trex-network-notice-");
        var project = root.CreateSubdirectory("Project");
        var core = new TrexCore(PlatformFactory.Create(root.CreateSubdirectory("Profile").FullName), releaseUpdatesEnabled: false);
        var online = false;
        var workspace = new Workspace(core, project.FullName) { NetworkAvailable = () => online };
        try
        {
            workspace.QueueComposerMessage("Explain the fixture.", "network");
            Assert.False(workspace.TakeNetworkRestoredNotice()); // offline: nothing to say yet

            online = true;
            Assert.True(workspace.TakeNetworkRestoredNotice());
            Assert.False(workspace.TakeNetworkRestoredNotice()); // said once, not every three seconds

            online = false;
            Assert.False(workspace.TakeNetworkRestoredNotice());
            online = true;
            Assert.True(workspace.TakeNetworkRestoredNotice()); // a new offline stretch is a new notice

            workspace.QueueComposerMessage("Another one.", "busy");
            Assert.False(workspace.TakeNetworkRestoredNotice()); // saved for another reason, not the network
        }
        finally { workspace.Shutdown(); }
    }
}
