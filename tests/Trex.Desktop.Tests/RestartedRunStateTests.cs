using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The flash: Home opened on a chat as Working, with a clock, a Stop, "No update since 08:48" and a live approval card, for a record the app had
/// marked interrupted the day before. These tests reproduce the restart itself: a record saved as Running with an approval still open and an owner
/// process that no longer exists, then the app starts and opens the chat that was last open. Every state a screen reads is checked on the first draw.
/// </summary>
public sealed class RestartedRunStateTests
{
    private static Session DeadRunWithOpenApproval()
    {
        var session = new Session { Projectless = true, Title = "Write a two-line poem", Status = SessionStatus.Running, OwnerPid = 2_000_000_000, OwnerStarted = DateTimeOffset.UtcNow.AddDays(-1) };
        session.Messages.Add(new() { From = "User", Text = "Write a two-line poem" });
        RuntimeEvents.Append(session, new()
        {
            Kind = RuntimeEventKind.ApprovalRequired, NativeId = "approval-1", State = "Waiting", Title = "Allow agents to change files?",
            Agent = "OpenCode", Source = RuntimeEventSource.Synthetic,
        });
        return session;
    }

    private static void AssertNothingDrawsAsAlive(Workspace workspace)
    {
        var session = workspace.Session;
        Assert.NotNull(session);
        Assert.Equal(SessionStatus.Interrupted, session!.Status);
        Assert.False(workspace.IsRunning);
        Assert.False(workspace.OpenChatAwaitsThePerson);
        Assert.Empty(workspace.PendingApprovals.Where(item => item.SessionId == session.Id));
        Assert.Equal(SessionStatus.Interrupted, workspace.DrawnStatus(session, workspace.OpenChatAwaitsThePerson));
        var snapshot = HomeLiveProjection.Build(session, workspace.IsRunning, workspace.OpenChatAwaitsThePerson);
        Assert.DoesNotContain(snapshot.State, new[] { "Working", "Waiting", "Queued" });
        Assert.False(SessionStore.HasOpenApproval(session));
    }

    [AvaloniaFact]
    public void The_startup_pass_closes_the_record_before_the_chat_is_drawn()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-restart-a-" + Guid.NewGuid().ToString("N"));
        var platform = PlatformFactory.Create(Path.Combine(root, "home"));
        var first = new TrexCore(platform);
        var dead = DeadRunWithOpenApproval();
        first.Sessions.Save(dead);
        var state = first.SettingsStore.LoadState(); state.LastChatSessionId = dead.Id; first.SettingsStore.SaveState(state);
        // The app starts again: the core runs its startup pass, then the workspace opens the chat that was last open.
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        var workspace = new Workspace(core, null);
        try { AssertNothingDrawsAsAlive(workspace); }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void A_record_the_startup_pass_missed_is_closed_when_the_chat_opens()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-restart-b-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        // Saved after the startup pass, so only the open path can notice it.
        var dead = DeadRunWithOpenApproval();
        core.Sessions.Save(dead);
        var state = core.SettingsStore.LoadState(); state.LastChatSessionId = dead.Id; core.SettingsStore.SaveState(state);
        var workspace = new Workspace(core, null);
        try { AssertNothingDrawsAsAlive(workspace); }
        finally { workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task The_column_on_a_dead_record_reads_Interrupted_its_working_time_and_says_the_number_is_working_time()
    {
        // The tester's screen: an interrupted chat whose 17.509 s of work read "Interrupted 00:35", with one bare number and no waited line.
        var root = Path.Combine(Path.GetTempPath(), "trex-restart-col-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var dead = DeadRunWithOpenApproval();
        var sent = DateTimeOffset.UtcNow.AddMinutes(-3);
        dead.CreatedAt = sent;
        dead.CurrentRequestStartedAt = sent;
        dead.Runs.Add(new RunRecord { Agent = "OpenCode", Provider = "fixture", At = sent.AddSeconds(17.5), Seconds = 17.5 });
        dead.Timing = new TaskTimingLedger { StartedAt = sent, LastObservedAt = sent.AddSeconds(17.5), PhaseSeconds = new() { [TaskTimingPhase.Active] = 17.5 } };
        core.Sessions.Save(dead);
        var state = core.SettingsStore.LoadState(); state.LastChatSessionId = dead.Id; core.SettingsStore.SaveState(state);
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace) { Width = 1200, Height = 750 };
        try
        {
            main.Navigate("home"); main.Show();
            RunStatsColumn? column = null;
            for (var index = 0; index < 200 && column is null; index++)
            {
                main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); await Task.Delay(20);
                column = main.GetVisualDescendants().OfType<RunStatsColumn>().FirstOrDefault();
            }
            Assert.NotNull(column);
            var texts = column.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToList();
            Assert.Contains("Interrupted", texts);
            Assert.Contains("00:17", texts);
            Assert.Contains("Working time", texts);
            Assert.DoesNotContain(texts, text => text.StartsWith("Waited on you"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
