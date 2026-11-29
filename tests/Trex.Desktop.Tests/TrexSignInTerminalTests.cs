using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexSignInTerminalTests
{
    [AvaloniaFact]
    public async Task Sign_in_command_runs_inside_the_in_app_terminal_and_shows_its_output()
    {
        // The headless Linux and macOS test hosts have no pseudo-terminal screen to read back.
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "trex-signin-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
        main.Show();
        try
        {
            // The dotnet CLI that runs the tests exports its own path; PATH may point at a runtime-only install.
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) ? host
                : Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet";
            Assert.True(main.RunInPanelTerminal(dotnet, ["--version"], project));
            var seen = false;
            for (var attempt = 0; attempt < 150 && !seen; attempt++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                seen = System.Text.RegularExpressions.Regex.IsMatch(TerminalText(main), @"\d+\.\d+\.\d+") || main.WorkspacePanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(block => block.Text is { } t && System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d+\.\d+\.\d+"))
                    || main.WorkspacePanel.GetVisualDescendants().OfType<TextBox>().Any(box => box.Text is { } t && System.Text.RegularExpressions.Regex.IsMatch(t, @"\d+\.\d+\.\d+"));
                await Task.Delay(40, TestContext.Current.CancellationToken);
            }
            Assert.True(seen, "The command output never appeared in the in-app terminal. Screen: " + TerminalText(main));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private static string TerminalText(MainWindow main)
    {
        var pane = main.WorkspacePanel.GetVisualDescendants().OfType<Trex.Desktop.Pages.NativeTerminalPane>().FirstOrDefault();
        if (pane is null) return "";
        try
        {
            var terminal = pane.Viewport.Terminal;
            var lines = new List<string>();
            for (var index = 0; index < terminal.Buffer.Lines.Length; index++) lines.Add(terminal.GetLine(index) ?? "");
            return string.Concat(lines);
        }
        catch (Exception) { return ""; }
    }
}
