using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexChatRecoveryTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task Uncertain_writes_never_lock_the_next_message_in_build_mode()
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

            // An uncertain write never turns the next message into a saved "inspect first" message: each message goes on to the agents.
            foreach (var text in new[] { "What happened?", "Inspect the workspace.", "Try again.", "Use another agent." })
            {
                await workspace.StartAsync(text, agentIds: ["antigravity"], mode: ChatMode.Build);
                Assert.NotEqual(SessionStatus.ExecutionReview, workspace.Session!.Status);
                Assert.NotEqual("Message saved", workspace.Session.Outcome?.Headline);
                Assert.False(checkpoint.BlocksWrites);
            }
            Assert.Empty(project.EnumerateFileSystemInfos().Where(item => !item.Name.StartsWith('.')).Select(item => item.Name));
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
            Assert.Equal(message, workspace.State.DraftRequest);
            Assert.Empty(core.Sessions.List(project.FullName));
        }
        finally { workspace.Shutdown(); }

        var next = new Workspace(new TrexCore(PlatformFactory.Create(profile), releaseUpdatesEnabled: false), project.FullName);
        try
        {
            Assert.Equal(message, next.State.DraftRequest);
            Assert.Equal("network", next.DraftQueueReason);
            Assert.False(next.IsRunning);
        }
        finally { next.Shutdown(); }
    }
}
