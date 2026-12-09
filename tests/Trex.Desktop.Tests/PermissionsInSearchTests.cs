using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The one page that holds saved approvals could not be found by its own name: typing "permissions" into Search and commands returned nothing, while
/// "settings" returned Settings. It is a command now, and the palette finds it by the word a person would type.
/// </summary>
public sealed class PermissionsInSearchTests
{
    [AvaloniaFact]
    public void Typing_permissions_finds_the_page_that_holds_saved_approvals()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-permissions-search-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("home");
            Pump(main);

            // The command exists, so the palette has something to match.
            Assert.Contains(main.Commands(), command => command.Title.Contains("permissions", StringComparison.OrdinalIgnoreCase));

            // And the palette really matches it for that word.
            var palette = Assert.IsType<CommandPalette>(main.Palette);
            palette.Open();
            Pump(main);
            var query = Assert.Single(palette.GetLogicalDescendants().OfType<TextBox>()
                .Where(box => AutomationProperties.GetName(box) == "Command search"));
            query.Text = "permissions";
            Pump(main);
            var results = palette.GetLogicalDescendants().OfType<Control>()
                .Select(control => AutomationProperties.GetName(control) ?? "").Where(name => name.Length > 0).ToArray();
            Assert.Contains(results, name => name.Contains("Permissions", StringComparison.Ordinal));

            // Running it opens the Permissions window, which is where the saved approvals are listed.
            var command = main.Commands().First(item => item.Title.Contains("permissions", StringComparison.OrdinalIgnoreCase));
            command.Run();
            Pump(main);
            var texts = main.Dialogs.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains("Permissions", texts);
            Assert.Contains("Saved approvals", texts);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
