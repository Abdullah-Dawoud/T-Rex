using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 184: saving a team with no name closed the dialog and lost every choice.</summary>
public sealed class TeamNameValidationTests
{
    [AvaloniaFact]
    public async Task An_empty_name_keeps_the_dialog_open_with_its_choices()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-team-name-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var page = main.Page<AgentsPage>("agents"); _ = page.View;
            var before = core.Settings.Teams.Count;
            var edit = page.EditTeamAsync(null);
            Dispatcher.UIThread.RunJobs();
            var box = main.GetLogicalDescendants().OfType<CheckBox>().First(item => item.Tag is string);
            box.IsChecked = true;

            main.Dialogs.Close(0);
            Dispatcher.UIThread.RunJobs();
            Assert.True(main.Dialogs.IsOpen);
            Assert.True(box.IsChecked);
            Assert.Contains(main.GetLogicalDescendants().OfType<TextBlock>(), text => text.IsVisible && text.Text == AgentsPage.TeamNameRequiredText);

            main.GetLogicalDescendants().OfType<TextBox>().First(item => item.PlaceholderText == "Team name").Text = "Builders";
            main.Dialogs.Close(0);
            await edit;
            Assert.Equal(before + 1, core.Settings.Teams.Count);
            Assert.Contains(core.Settings.Teams, team => team.Name == "Builders" && team.Agents.Contains((string)box.Tag!));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
