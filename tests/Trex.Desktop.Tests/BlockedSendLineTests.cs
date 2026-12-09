using System.Collections;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A send refused because another chat is working in the same folder used to be a toast that vanished, leaving a Send that did nothing and no
/// reason on the screen. The reason is now a line in the composer that stays until that chat finishes.
/// </summary>
public sealed class BlockedSendLineTests
{
    [AvaloniaFact]
    public void The_composer_says_why_a_send_cannot_start_while_another_chat_holds_the_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-blocked-send-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.Notifications.Enabled = false;
        core.SaveSettings(core.Settings);
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            main.Show(); main.UpdateLayout();
            Assert.Equal("", workspace.SendBlockedReason);

            // A run parked exactly as Workspace.ParkRunning parks it, the same way OpenFromActivityTests builds one.
            var adapter = new OllamaAdapter(() => "fixture");
            var member = new TeamMember(adapter, "fixture", null, true, PrivacyKind.Local);
            var engine = new RequestEngine(new RequestOptions { Project = project, Request = "Run the fixture command", Members = [member], Leader = member },
                new AgentRegistry(core.Platform, [adapter]), workspace);
            var busy = engine.Session;
            var workspaceType = typeof(Workspace);
            var parkedType = workspaceType.GetNestedType("ParkedRun", BindingFlags.NonPublic)!;
            var parked = (IDictionary)workspaceType.GetField("_parked", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(workspace)!;
            parked[busy.Id] = Activator.CreateInstance(parkedType, [engine, new CancellationTokenSource()]);

            // This chat is in front, and the folder belongs to the parked one.
            var mine = new Session { Id = "chat-in-front", Project = project, Status = SessionStatus.Complete, Request = "Earlier request" };
            Assert.True(core.Sessions.Save(mine));
            workspace.ShowSession(mine);
            main.Navigate("home");
            Dispatcher.UIThread.RunJobs();
            main.Page<HomePage>("home").OnShown();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // One source: the workspace computes the reason, and the composer line shows that same sentence.
            Assert.NotEqual("", workspace.SendBlockedReason);
            Assert.Contains("Another chat is still working in this folder", workspace.SendBlockedReason);
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? ""),
                text => text.Contains("Another chat is still working in this folder"));

            // The chat finishes and the line goes by itself, because the reason is computed from what is running.
            parked.Clear();
            main.Page<HomePage>("home").OnShown();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", workspace.SendBlockedReason);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? ""),
                text => text.Contains("Another chat is still working in this folder"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
