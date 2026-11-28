using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexOwnershipRegressionTests
{
    [AvaloniaFact]
    public void Projects_can_open_repeatedly_with_saved_project_and_provider_options()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-ownership-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "project"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        workspace.OpenProject(Path.Combine(root, "project"));
        var main = new MainWindow(workspace) { Width = 1280, Height = 850 };
        try
        {
            main.Show();
            core.Sessions.Save(new Session { Id = "projectless-history", Projectless = true, Project = "", Title = "Chat history" });
            var first = Record.Exception(() => main.Navigate("projects"));
            var second = Record.Exception(() => main.Navigate("projects"));
            Assert.True(first is null && second is null, $"First Projects navigation: {first}\nSecond Projects navigation: {second}");
            for (var index = 0; index < 5; index++)
            {
                main.Navigate("projects");
                main.UpdateLayout();
                main.Navigate("home");
                main.UpdateLayout();
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
