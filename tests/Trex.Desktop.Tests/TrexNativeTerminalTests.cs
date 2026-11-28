using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexNativeTerminalTests
{
    [Fact]
    public void Terminal_protocols_cannot_access_clipboard_or_host_window()
    {
        var options = NativeTerminalPane.SafeOptions();
        Assert.False(options.ClipboardReadEnabled); Assert.False(options.ClipboardWriteEnabled);
        Assert.False(options.SixelEnabled); Assert.False(options.KittyGraphicsEnabled); Assert.False(options.KittyNotificationsEnabled);
    }

    [Fact]
    public void Renderer_alternate_screen_preserves_and_restores_main_buffer()
    {
        using var renderer = new XTerm.Terminal(NativeTerminalPane.SafeOptions());
        renderer.Write("main-buffer-marker");
        renderer.Write("\u001b[?1049h\u001b[2J\u001b[Halt-buffer-marker");
        Assert.True(renderer.IsAlternateBufferActive);
        Assert.Contains("alt-buffer-marker", renderer.GetLine(0));
        Assert.DoesNotContain("main-buffer-marker", renderer.GetLine(0));
        renderer.Write("\u001b[?1049l");
        Assert.False(renderer.IsAlternateBufferActive);
        Assert.Contains("main-buffer-marker", renderer.GetLine(0));
    }

    [AvaloniaFact]
    public async Task Real_conpty_viewport_accepts_typed_commands_stdin_interrupt_and_reparent()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "trex-native-ui-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project space"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        workspace.OpenProject(project);
        // Reproduce a fresh Application after the package's static style flag was set.
        using (var prior = new Iciclecreek.Terminal.TerminalControl { Process = "" }) { }
        var rendererTheme = new Uri("avares://Iciclecreek.Avalonia.Terminal/Themes/Generic.axaml");
        foreach (var style in Application.Current!.Styles.OfType<StyleInclude>().Where(style => style.Source == rendererTheme).ToArray())
            Application.Current.Styles.Remove(style);
        var terminal = new TerminalTab(main);
        Assert.Contains(Application.Current.Styles.OfType<StyleInclude>(), style => style.Source == rendererTheme);
        terminal.ShowOutput(); // Safe even before Loaded/ApplyTemplate.
        Assert.True(main.Dialogs.IsOpen); main.Dialogs.Close(0);
        var host = new Window { Width = 900, Height = 640, Content = terminal };
        host.Show(); host.Activate(); host.UpdateLayout();
        NativeTerminalPane? pane = null;
        try
        {
            pane = Assert.Single(terminal.GetVisualDescendants().OfType<NativeTerminalPane>());
            Assert.False(pane.Viewport.AllowWindowOps);
            string Screen() => !pane.IsRendererReady ? "Renderer template not ready" : string.Join("\n", Enumerable.Range(0, pane.Viewport.Terminal.Buffer.Lines.Length)
                .Select(index => pane.Viewport.Terminal.GetLine(index)));
            async Task Until(Func<bool> condition)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { while (!condition()) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30, timeout.Token); } }
                catch (OperationCanceledException) { throw new Xunit.Sdk.XunitException("Native viewport timeout. Directory=" + pane.CurrentDirectory + "\n" + Screen()); }
            }
            void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            { host.KeyPress(key, modifiers, PhysicalKey.None, null); host.KeyRelease(key, modifiers, PhysicalKey.None, null); }
            void Command(string text) { host.KeyTextInput(text); Key(Avalonia.Input.Key.Enter); }
            await Until(() => pane.IsRendererReady);
            await Until(() => pane.IsRunning && Screen().Contains("PS "));
            await Until(() => Path.TrimEndingDirectorySeparator(pane.CurrentDirectory).Equals(project, StringComparison.OrdinalIgnoreCase));
            terminal.FocusInput(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Command("pwd");
            await Until(() => Screen().Contains("Path") && Screen().Replace("\n", "").Contains(project));
            Command("echo hello");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^hello\\s*$"));
            var helloCount = System.Text.RegularExpressions.Regex.Matches(Screen(), "(?m)^hello\\s*$").Count;
            Key(Avalonia.Input.Key.Up); Key(Avalonia.Input.Key.Enter);
            await Until(() => System.Text.RegularExpressions.Regex.Matches(Screen(), "(?m)^hello\\s*$").Count > helloCount);
            host.KeyTextInput("echo cursr");
            await Until(() => Screen().Replace("\n", "").TrimEnd().EndsWith("echo cursr", StringComparison.Ordinal));
            var cursor = pane.Viewport.Terminal.Buffer.Y * pane.Viewport.Terminal.Cols + pane.Viewport.Terminal.Buffer.X;
            Key(Avalonia.Input.Key.Left);
            await Until(() => pane.Viewport.Terminal.Buffer.Y * pane.Viewport.Terminal.Cols + pane.Viewport.Terminal.Buffer.X == cursor - 1);
            // TextInput supplies the printable character, just as for the rest of
            // the command. Sending a printable KeyPress too duplicates it in Win32 input mode.
            host.KeyTextInput("o");
            await Until(() => Screen().Replace("\n", "").TrimEnd().EndsWith("echo cursor", StringComparison.Ordinal));
            Key(Avalonia.Input.Key.Enter);
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^cursor\\s*$"));
            Command("Write-Output ('early-'+'sleeping'); Start-Sleep -Seconds 30");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^early-sleeping\\s*$"));
            Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
            await Until(() => Screen().TrimEnd().EndsWith('>'));
            Command("echo early-interrupted");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^early-interrupted\\s*$"));
            Command("cd ..");
            await Until(() => Path.TrimEndingDirectorySeparator(pane.CurrentDirectory).Equals(root, StringComparison.OrdinalIgnoreCase));
            Command("[Console]::Write('stdin-ready'); $answer=[Console]::ReadLine(); [Console]::WriteLine('reply='+$answer)");
            await Until(() => Screen().TrimEnd().EndsWith("stdin-ready", StringComparison.Ordinal));
            host.KeyTextInput("native-answer"); Key(Avalonia.Input.Key.Enter);
            await Until(() => Screen().Contains("reply=native-answer"));
            Command("[Console]::Write([string][char]27+'[?1049h'+[char]27+'[2J'+[char]27+'[H'+'alt-ready'); [void][Console]::ReadLine(); [Console]::Write([string][char]27+'[?1049l'); [Console]::WriteLine('alt-returned')");
            // Windows ConPTY owns the alternate buffer and projects screen redraws:
            // its output need not forward 1049 mode changes to the host renderer.
            // Verify the real fullscreen content and restoration across raw stdin.
            await Until(() => Screen().Contains("alt-ready") && !Screen().Contains("reply=native-answer"));
            Key(Avalonia.Input.Key.Enter);
            await Until(() => Screen().Contains("reply=native-answer") && Screen().Contains("alt-returned") && Screen().TrimEnd().EndsWith('>'));
            var pid = pane.Viewport.Pid;
            host.Content = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            host.Content = terminal; host.UpdateLayout(); terminal.FocusInput();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(pid, pane.Viewport.Pid); Assert.True(pane.IsRunning);
            Command("Write-Output ('reparent-'+'sleeping'); Start-Sleep -Seconds 30");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^reparent-sleeping\\s*$"));
            await pane.InterruptAsync();
            await Until(() => Screen().TrimEnd().EndsWith('>'));
            Command("echo interrupted");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^interrupted\\s*$"));
            Assert.True(pane.IsRunning);
            Command("1..300 | ForEach-Object { 'chunk-' + $_ }; Write-Output ('bulk-'+'done')");
            await Until(() => System.Text.RegularExpressions.Regex.IsMatch(Screen(), "(?m)^bulk-done\\s*$"));
            terminal.ShowOutput();
            Assert.True(main.IsVisible);
            Assert.True(main.Dialogs.IsOpen);
            var snapshot = Assert.Single(main.Dialogs.GetLogicalDescendants().OfType<TextBox>());
            Assert.True(snapshot.IsReadOnly);
            Assert.Contains("interrupted", snapshot.Text);
            Assert.Contains("chunk-300", snapshot.Text);
            main.Dialogs.Close(0);
            host.Width = 600; host.UpdateLayout();
            Assert.True(pane.Viewport.Terminal.Cols >= 20);
            var reviewOutput = Environment.GetEnvironmentVariable("TREX_RESET_VISUAL_OUTPUT");
            if (!string.IsNullOrWhiteSpace(reviewOutput))
            {
                Directory.CreateDirectory(reviewOutput);
                using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(reviewOutput, "terminal-native.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            terminal.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
