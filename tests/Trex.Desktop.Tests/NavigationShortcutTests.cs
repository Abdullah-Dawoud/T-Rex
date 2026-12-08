using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>A digit belongs to a page, and the digit printed beside a sidebar entry is the key that opens it.</summary>
public sealed class NavigationShortcutTests
{
    private static (MainWindow Main, Workspace Workspace, TrexCore Core) Open()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-nav-digits-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        main.Show();
        main.UpdateLayout();
        return (main, workspace, core);
    }

    // The promise, frozen on 8 Dec: the digits run 1 to 9 down the sidebar, a page keeps its digit for good, and
    // a page that arrives later gets no digit rather than renumbering the others.
    [AvaloniaFact]
    public void Every_page_answers_to_its_frozen_digit()
    {
        var (main, workspace, _) = Open();
        try
        {
            var unchanged = new Dictionary<string, Key>
            {
                ["home"] = Key.D1, ["room"] = Key.D2, ["projects"] = Key.D3, ["agents"] = Key.D4,
                ["skills"] = Key.D5, ["memory"] = Key.D6, ["connections"] = Key.D7, ["sessions"] = Key.D8,
                ["downloads"] = Key.D9,
            };
            foreach (var (id, key) in unchanged)
            {
                main.KeyBindings.Single(binding => binding.Gesture?.Key == key).Command!.Execute(null);
                main.UpdateLayout();
                Assert.True(id == main.CurrentPageId, $"Digit {key} should open {id} but opened {main.CurrentPageId}.");
            }
            Assert.Null(MainWindow.NavShortcutKey("settings"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Each_printed_digit_opens_the_page_it_sits_beside()
    {
        var (main, workspace, _) = Open();
        try
        {
            // Read the numbers the sidebar actually prints, and which entry each one sits beside.
            var printed = main.NavigationButtons
                .Select(entry => (entry.Key, Tip: ToolTip.GetTip(entry.Value) as string))
                .Where(entry => entry.Tip is not null && entry.Tip.Contains('('))
                .Select(entry => (entry.Key, Digit: entry.Tip!.Substring(entry.Tip.IndexOf('(') + 1).Trim().TrimEnd(')')))
                .Where(entry => entry.Digit.Length == 1 && char.IsDigit(entry.Digit[0]))
                .ToList();

            Assert.NotEmpty(printed);
            // Every page that has a digit prints that same digit, and nothing prints a digit it does not answer to.
            foreach (var id in MainWindow.PrimaryNavigation)
            {
                var expected = MainWindow.NavShortcutKey(id)?.ToString()[1..];
                var printedDigit = printed.FirstOrDefault(entry => entry.Key == id).Digit;
                Assert.True(expected == printedDigit, $"{id} answers to {expected ?? "no digit"} but prints {printedDigit ?? "no digit"}.");
            }
            Assert.Equal(printed.Count, printed.Select(entry => entry.Digit).Distinct().Count());
            foreach (var (id, digit) in printed)
            {
                var key = Enum.Parse<Key>("D" + digit);
                main.KeyBindings.Single(binding => binding.Gesture?.Key == key).Command!.Execute(null);
                main.UpdateLayout();
                var lit = main.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Classes.Contains("nav") && button.Classes.Contains("active"))
                    .Select(button => AutomationProperties.GetName(button))
                    .ToList();
                Assert.True(id == main.CurrentPageId, $"Digit {digit} is printed beside {id} but opened {main.CurrentPageId} (lit: {string.Join(", ", lit)}).");
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
