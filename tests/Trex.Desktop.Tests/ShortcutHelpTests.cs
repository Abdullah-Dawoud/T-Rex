using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Item 168: the shortcut help said 1 to 7 while eight digit keys were bound,
/// and left out the workspace panel, terminal, command palette and surface keys.
/// </summary>
public sealed class ShortcutHelpTests
{
    [AvaloniaFact]
    public void The_help_lists_every_bound_shortcut_and_nothing_else()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-shortcut-help-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            var help = main.ShortcutHelp();
            var keys = help.Select(row => row.Keys).ToList();

            var digits = main.KeyBindings.Select(b => b.Gesture!).Where(g => g.Key is >= Key.D0 and <= Key.D9).ToList();
            // A page that has a digit is bound to it; Settings has none because "," is its only key.
            Assert.Equal(MainWindow.PrimaryNavigation.Count(id => MainWindow.NavShortcutKey(id) is not null), digits.Count);
            Assert.Contains("1 ... " + digits.Count.ToString(), keys);

            var others = main.KeyBindings.Select(b => b.Gesture!).Where(g => g.Key is not (>= Key.D0 and <= Key.D9)).ToList();
            foreach (var gesture in others)
                Assert.Contains(Kit.ShortcutText(MainWindow.KeyText(gesture.Key), gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)), keys);

            var panel = main.GetVisualDescendants().OfType<WorkspacePanel>().Single();
            var surfaceKeys = panel.KeyBindings.Select(b => b.Gesture!).Where(g => g.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)).ToList();
            Assert.Equal(WorkspacePanel.QuickSurfaces.Count, surfaceKeys.Count);
            foreach (var gesture in surfaceKeys) Assert.Contains("Ctrl+Shift+" + MainWindow.KeyText(gesture.Key), keys);

            // Nothing listed that is not bound: window rows, the digit range, panel rows, and Enter and Esc.
            Assert.Equal(others.Count + 1 + surfaceKeys.Count + 2, help.Count);
            Assert.Equal(help.Count, keys.Distinct().Count());
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Theory]
    [InlineData(Key.D8, "8")]
    [InlineData(Key.OemComma, ",")]
    [InlineData(Key.Oem3, "`")]
    [InlineData(Key.K, "K")]
    public void Keys_are_shown_as_typed(Key key, string text) => Assert.Equal(text, MainWindow.KeyText(key));
}
