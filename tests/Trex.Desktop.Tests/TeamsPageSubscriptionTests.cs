using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Integrations;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 187: the Teams page stayed subscribed to a static event after its window closed.</summary>
public sealed class TeamsPageSubscriptionTests
{
    private static int Subscribers(object target) =>
        ((typeof(IntegrationProbe).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as Delegate)?
            .GetInvocationList().Count(handler => ReferenceEquals(handler.Target, target))) ?? 0;

    [AvaloniaFact]
    public void The_static_subscription_follows_the_page_on_screen()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-teams-sub-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var page = main.Page<TeamsPage>("teams");
            main.Navigate("teams"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Subscribers(page));

            main.Navigate("home"); Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            Assert.Equal(0, Subscribers(page));

            main.Navigate("teams"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Subscribers(page));

            // Closing the window while the page is shown releases it too.
            main.Close(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, Subscribers(page));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
