using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Items 54 and 176: the team picker had four ways out, three of them the same kind of thing drawn as competing buttons.
/// </summary>
public sealed class TeamPickerExitTests
{
    [Fact]
    public void The_team_picker_has_one_exit_that_commits_and_one_that_cancels()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var dialog = File.ReadAllText(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Pages", "TeamSelectionDialog.cs"));
        Assert.Contains("[\"Use this team\", \"Cancel\"]", dialog);
        // The two alternatives to a team are choices in the list, not further exits.
        Assert.Contains("new RadioButton { Content = \"General work", dialog);
        Assert.Contains("new RadioButton { Content = AutoTeams.Name", dialog);
        Assert.DoesNotContain("dialog.Close(1)", dialog);
        Assert.DoesNotContain("dialog.Close(2)", dialog);
        Assert.DoesNotContain("dialog.Close(3)", dialog);
        Assert.DoesNotContain("\"primary\"", dialog);
    }

    [AvaloniaFact]
    public async Task The_team_picker_renders_with_one_primary_and_no_extra_exits()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-team-picker-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        var previous = Application.Current!.RequestedThemeVariant;
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        main.Width = 1280;
        main.Height = 800;
        try
        {
            main.Show();
            main.UpdateLayout();
            var shown = TeamSelectionDialog.SelectAsync(workspace, main.Dialogs, _ => { });
            for (var attempt = 0; attempt < 60; attempt++)
            {
                main.UpdateLayout();
                if (main.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Use this team")) break;
                await Task.Delay(50);
            }
            if (shown.IsFaulted) throw shown.Exception!;
            main.UpdateLayout();
            var labels = main.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToArray();
            Assert.Contains("Use this team", labels);
            Assert.True(labels.Contains("Cancel"), "LABELS: " + string.Join(" | ", labels.Reverse().Take(25)));
            Assert.Contains(labels, label => label.StartsWith("General work", StringComparison.Ordinal));
            var dialogHost = main.GetVisualDescendants().OfType<Trex.Desktop.Ui.DialogHost>().Single();
            Assert.Equal(1, dialogHost.GetVisualDescendants().OfType<Button>().Count(button => button.Classes.Contains("primary") && button.IsEffectivelyVisible));
            // The two buttons are a pair: one row, primary first, Cancel next to it.
            var primary = dialogHost.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary") && button.IsEffectivelyVisible);
            var cancel = dialogHost.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Cancel"));
            Assert.Equal(primary.TranslatePoint(default, dialogHost)!.Value.Y, cancel.TranslatePoint(default, dialogHost)!.Value.Y, 1);
            Assert.True(cancel.TranslatePoint(default, dialogHost)!.Value.X - (primary.TranslatePoint(default, dialogHost)!.Value.X + primary.Bounds.Width) < 24);
            // No row is cut through by the list's scroll edge, and the helper sentence has air above it.
            var list = dialogHost.GetVisualDescendants().OfType<ScrollViewer>().Last(viewer => viewer.GetVisualDescendants().OfType<RadioButton>().Any());
            var edge = list.Bounds.Height;
            foreach (var row in list.GetVisualDescendants().OfType<ToggleButton>())
            {
                var top = row.TranslatePoint(default, list)!.Value.Y;
                Assert.False(top < edge - 0.5 && top + row.Bounds.Height > edge + 0.5, $"row '{row.Content}' is cut by the list edge");
            }
            var helper = dialogHost.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text?.StartsWith("Choose a team, or choose", StringComparison.Ordinal) == true || text.Text?.StartsWith("T-Rex reads", StringComparison.Ordinal) == true || text.Text?.StartsWith("Roles:", StringComparison.Ordinal) == true);
            Assert.True(helper.TranslatePoint(default, dialogHost)!.Value.Y - (list.TranslatePoint(default, dialogHost)!.Value.Y + list.Bounds.Height) >= 8);
            // The sentence and the control agree: teams are checkboxes, the alternatives are radios.
            Assert.Contains(labels, label => label.StartsWith("Choose a team, or several", StringComparison.Ordinal));
            Assert.All(list.GetVisualDescendants().OfType<CheckBox>(), box => Assert.Equal(4, ((Avalonia.CornerRadius)box.Resources["ControlCornerRadius"]!).TopLeft));
            // More teams than rows: the list says so, with the real count.
            var teamRows = list.GetVisualDescendants().OfType<ToggleButton>().Count();
            Assert.True(teamRows > 8);
            Assert.Contains(labels, label => label == $"{teamRows - 8} more below. Scroll to see " + (teamRows - 8 == 1 ? "it." : "them."));
            var output = Path.Combine(Path.GetTempPath(), "trex-team-picker-frames");
            Directory.CreateDirectory(output);
            using var frame = main.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(output, "team-picker.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            Application.Current.RequestedThemeVariant = previous;
        }
    }
}
