using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Work order item 25: Enter must never approve. The approval dialog's default button (the one Enter goes to) is "Don't allow";
/// the four options, their order and their mapping are unchanged.
/// </summary>
public sealed class ApprovalDialogDefaultTests
{
    [AvaloniaTheory]
    [InlineData("Allow agents to change files?", new[] { "Allow", "Trust this session", "Allow and trust this project", "Don't allow" })]
    [InlineData("Allow this command?", new[] { "Allow", "Trust this session", "Don't allow" })]
    public async Task The_default_button_is_Don_t_allow_and_it_denies(string title, string[] expected)
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-approval-dialog-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            var answer = main.ApprovalAsync(new ApprovalRequest(title, "Fixture approval.", ["Fixture"]));
            var buttons = main.Dialogs.GetLogicalDescendants().OfType<Button>().ToArray();
            Assert.Equal(expected, buttons.Select(button => button.Content as string ?? (button.Content as TextBlock)?.Text).ToArray());
            var primary = Assert.Single(buttons, button => button.Classes.Contains("primary"));
            Assert.Same(buttons[^1], primary);

            primary.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(ApprovalDecision.Deny, await answer);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(home, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
