using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The Activity list and the card beside it still said "Stopped by you" over a run the person ended by pressing Deny: one fact in two words on two screens.
/// Both read the record's EndedByDenial now. A real Stop on the same screen still says "Stopped by you".
/// </summary>
public sealed class DeclinedOnActivityTests
{
    [AvaloniaFact]
    public void The_activity_list_and_card_say_you_declined_for_a_denied_run_and_stopped_by_you_for_a_stop()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-declined-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            var denied = new Session { Request = "Create r35.txt", Title = "Create r35.txt", Status = SessionStatus.Cancelled, EndedByDenial = true, Projectless = true };
            Assert.True(core.Sessions.Save(denied));
            main.Show();
            main.Navigate("sessions");
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            string[] Words() => main.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            Assert.Contains("You declined", Words());
            Assert.DoesNotContain("Stopped by you", Words());

            var stopped = new Session { Request = "Create r36.txt", Title = "Create r36.txt", Status = SessionStatus.Cancelled, Projectless = true };
            Assert.True(core.Sessions.Save(stopped));
            main.Navigate("home"); main.Navigate("sessions");
            Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            Assert.Contains("Stopped by you", Words());
            Assert.Contains("You declined", Words());
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
