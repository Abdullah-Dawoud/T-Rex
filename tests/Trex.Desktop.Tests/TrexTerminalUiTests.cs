using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexTerminalUiTests
{
    [AvaloniaFact]
    public async Task Typed_commands_preserve_cwd_accept_stdin_interrupt_and_restart()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-terminal-typed-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        workspace.OpenProject(project);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 520, Height = 640, Content = terminal };
        host.Show(); host.Activate(); host.UpdateLayout();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var prompt = Assert.Single(terminal.GetVisualDescendants().OfType<TextBox>());
            // Every Kit.Text label is selectable now, so identify the shell output by its automation name.
            var output = Assert.Single(terminal.GetVisualDescendants().OfType<SelectableTextBlock>(), block => AutomationProperties.GetName(block) == "Terminal output");
            void Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            { host.KeyPress(key, modifiers, PhysicalKey.None, null); host.KeyRelease(key, modifiers, PhysicalKey.None, null); }
            async Task Until(Func<bool> condition)
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (!condition())
                {
                    // On timeout, record what the terminal showed so a CI-only failure says which step stalled.
                    if (DateTime.UtcNow > deadline)
                        Assert.Fail("Terminal step timed out. Placeholder: " + prompt.PlaceholderText + ". Output tail: " + (output.Text ?? "")[Math.Max(0, (output.Text ?? "").Length - 600)..]);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30);
                }
            }
            async Task Run(string command, string evidence)
            {
                host.KeyTextInput(command); Key(Avalonia.Input.Key.Enter);
                await Until(() => (output.Text ?? "").Contains(evidence) && prompt.PlaceholderText == "Type a command…");
            }
            await Run("pwd", project);
            // Edit through the native-like key pipeline rather than assigning Text.
            host.KeyTextInput("echo helo"); Key(Avalonia.Input.Key.Left); host.KeyTextInput("l"); Key(Avalonia.Input.Key.Enter);
            await Until(() => (output.Text ?? "").Contains("\nhello") && prompt.PlaceholderText == "Type a command…");
            host.KeyTextInput("cd .."); Key(Avalonia.Input.Key.Enter);
            await Until(() => terminal.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == Trex.Core.Runtime.Redactor.RedactPaths(root)));
            var read = OperatingSystem.IsWindows() ? "$x=[Console]::ReadLine(); Write-Output ('input-answer='+$x)" : "read answer; printf 'input-answer=%s\\n' \"$answer\"";
            host.KeyTextInput(read); Key(Avalonia.Input.Key.Enter);
            await Until(() => prompt.PlaceholderText == "Program input…");
            host.KeyTextInput("input-value"); Key(Avalonia.Input.Key.Enter);
            await Until(() => (output.Text ?? "").Contains("\ninput-answer=input-value") && prompt.PlaceholderText == "Type a command…");
            host.KeyTextInput(OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30"); Key(Avalonia.Input.Key.Enter);
            await Until(() => prompt.PlaceholderText == "Program input…");
            Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
            await Until(() => terminal.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Stopped"));
            var restart = Assert.Single(terminal.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Restart shell");
            restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => terminal.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "Ready"));
            terminal.FocusInput(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Run("echo restarted", "\nrestarted");
            // The real shell output remains a read-only selection scope. Ctrl+C
            // copies selected output instead of interrupting or editing the prompt.
            output.Focus();
            Key(Avalonia.Input.Key.A, RawInputModifiers.Control);
            Assert.Equal(output.Text, output.SelectedText);
            Key(Avalonia.Input.Key.C, RawInputModifiers.Control);
            await Task.Yield(); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(output.Text, await host.Clipboard!.TryGetTextAsync());
            Assert.NotNull(output.ContextMenu);
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Opening_and_clicking_terminal_routes_real_text_input_to_the_prompt()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-terminal-focus-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 420, Height = 540, Content = terminal };
        host.Show(); host.Activate(); host.UpdateLayout();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var prompt = Assert.Single(terminal.GetVisualDescendants().OfType<TextBox>());
            host.KeyTextInput("pwd");
            Assert.Equal("pwd", prompt.Text);
            var options = Assert.Single(terminal.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Terminal options");
            options.Focus();
            var output = Assert.Single(terminal.GetVisualDescendants().OfType<ScrollViewer>(), scroll => scroll.Content is SelectableTextBlock);
            var point = output.TranslatePoint(new Point(output.Bounds.Width / 2, output.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left);
            host.KeyTextInput(" echo hello");
            Assert.Equal("pwd echo hello", prompt.Text);
            Assert.True(prompt.IsFocused);
            terminal.IsVisible = false; options.Focus(); terminal.IsVisible = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            host.KeyTextInput(" again"); Assert.EndsWith(" again", prompt.Text);
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Disabling_history_forgets_commands_and_up_no_longer_recalls_them()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-terminal-history-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        workspace.OpenProject(project);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 420, Height = 540, Content = terminal };
        host.Show(); host.UpdateLayout();
        try
        {
            var prompt = Assert.Single(terminal.GetVisualDescendants().OfType<TextBox>());
            var options = Assert.Single(terminal.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Terminal options");
            void ToggleHistory(string prefix)
            {
                options.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var item = Assert.Single(options.ContextMenu!.Items.OfType<MenuItem>(), item => item.Header?.ToString()?.StartsWith(prefix) == true);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); options.ContextMenu.Close();
            }
            void Key(Key key) => prompt.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            ToggleHistory("Enable command history");
            var command = OperatingSystem.IsWindows() ? "Write-Output 'history-entry'" : "printf history-entry";
            prompt.Text = command; Key(Avalonia.Input.Key.Enter);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                if (prompt.Text == "" && prompt.PlaceholderText == "Type a command…") break;
                await Task.Delay(30, timeout.Token);
            }
            Key(Avalonia.Input.Key.Up); Assert.Equal(command, prompt.Text);
            ToggleHistory("Disable command history"); prompt.Text = "";
            Key(Avalonia.Input.Key.Up); Assert.Equal("", prompt.Text);
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Terminal_prioritizes_output_and_bottom_multiline_prompt_at_compact_width()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-terminal-ui-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 360, Height = 540, Content = terminal };
        host.Show(); host.UpdateLayout();
        try
        {
            var controls = terminal.GetVisualDescendants().ToArray();
            var prompt = Assert.Single(controls.OfType<TextBox>());
            Assert.True(prompt.AcceptsReturn);
            Assert.Empty(controls.OfType<CheckBox>());
            var output = Assert.Single(controls.OfType<SelectableTextBlock>(), block => AutomationProperties.GetName(block) == "Terminal output");
            Assert.True(prompt.TranslatePoint(new Avalonia.Point(), host)!.Value.Y > output.TranslatePoint(new Avalonia.Point(), host)!.Value.Y);
            Assert.DoesNotContain(controls.OfType<TextBlock>(), text => (text.Text ?? "").Contains("No PTY"));
            Assert.Contains(controls.OfType<TextBlock>(), text => (text.Text ?? "").Contains("History off"));
            Assert.True(prompt.Bounds.Width > 200);
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Terminal_toolbar_fits_a_300_pixel_surface_at_150_percent_scale()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-terminal-scale-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var scaled = new LayoutTransformControl { Child = terminal, LayoutTransform = new ScaleTransform(1.5, 1.5) };
        var host = new Window { Width = 300, Height = 600, Content = scaled };
        host.Show(); host.UpdateLayout();
        try
        {
            var prompt = Assert.Single(terminal.GetVisualDescendants().OfType<TextBox>());
            Assert.True(prompt.Bounds.Width > 100);
            foreach (var button in terminal.GetVisualDescendants().OfType<Button>())
            {
                var point = button.TranslatePoint(new Point(), host)!.Value;
                Assert.True(point.X >= -1 && point.X + button.Bounds.Width * 1.5 <= host.ClientSize.Width + 1,
                    "Terminal toolbar control exceeds the scaled viewport.");
            }
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    /// <summary>
    /// The prompt reads ready as soon as a command finishes, a moment before the terminal is free to send again. An Enter pressed in that
    /// moment used to be dropped silently; it has to run the line once the terminal is free.
    /// </summary>
    [AvaloniaFact]
    public async Task Enter_pressed_while_the_last_line_is_still_sending_runs_the_new_line()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-terminal-quick-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        workspace.OpenProject(project);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 520, Height = 640, Content = terminal };
        host.Show(); host.Activate(); host.UpdateLayout();
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var output = Assert.Single(terminal.GetVisualDescendants().OfType<SelectableTextBlock>(), block => AutomationProperties.GetName(block) == "Terminal output");
            void Enter() { host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null); host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null); }
            host.KeyTextInput("echo first-line"); Enter();
            host.KeyTextInput("echo second-line"); Enter(); // no wait: the first send is still in flight
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!(output.Text ?? "").Contains("\nsecond-line"))
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("The second line never ran. Output: " + output.Text);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30);
            }
            Assert.Contains("\nfirst-line", output.Text);
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task A_line_entered_while_the_terminal_is_busy_waits_and_then_runs()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-terminal-held-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        workspace.OpenProject(project);
        var terminal = new TerminalTab(main, usePipeFallback: true);
        var host = new Window { Width = 520, Height = 640, Content = terminal };
        host.Show(); host.Activate(); host.UpdateLayout();
        var busy = typeof(TerminalTab).GetField("_busy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var free = typeof(TerminalTab).GetMethod("SendIfWaiting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var prompt = Assert.Single(terminal.GetVisualDescendants().OfType<TextBox>());
            var output = Assert.Single(terminal.GetVisualDescendants().OfType<SelectableTextBlock>(), block => AutomationProperties.GetName(block) == "Terminal output");
            busy.SetValue(terminal, true); // the moment between a command finishing and the terminal being free
            host.KeyTextInput("echo held-line");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null); host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Assert.Equal("echo held-line", prompt.Text);
            Assert.NotNull(free);
            busy.SetValue(terminal, false);
            free!.Invoke(terminal, null);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!(output.Text ?? "").Contains("\nheld-line"))
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("The held line never ran. Output: " + output.Text);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(30);
            }
        }
        finally { terminal.Close(); host.Close(); main.Close(); workspace.Shutdown(); }
    }
}
