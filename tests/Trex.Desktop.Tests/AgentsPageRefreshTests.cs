using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>Streaming raises SessionChanged constantly. The AI Team page does not rebuild for each event, and not at all while hidden.</summary>
public sealed class AgentsPageRefreshTests
{
    [AvaloniaFact]
    public void Session_events_do_not_rebuild_the_agent_cards_each_time()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-agents-refresh-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        var page = main.Page<AgentsPage>("agents");
        var agents = (StackPanel)typeof(AgentsPage).GetField("_agents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        void RaiseSessionChanged() => ((Action?)typeof(Workspace).GetField("SessionChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace))?.Invoke();
        var host = new Window { Width = 1000, Height = 800 };
        try
        {
            var view = page.View;
            var hiddenCards = agents.Children.ToList();
            for (var i = 0; i < 5; i++) RaiseSessionChanged();
            Assert.Equal(hiddenCards, agents.Children.ToList());

            host.Content = view;
            host.Show();
            var shownCards = agents.Children.ToList();
            for (var i = 0; i < 5; i++) RaiseSessionChanged();
            Assert.Equal(shownCards, agents.Children.ToList());
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
