using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Trex.Desktop.Pages;

/// <summary>User-owned terminal workspace. Agent command surfaces remain read-only.</summary>
public sealed class TerminalTab : UserControl
{
    private readonly MainWindow _window;
    private NativeTerminalPane? _native;
    private TerminalTab? _pipeReplacement;
    private readonly TextBox _command = new()
    {
        PlaceholderText = "Type a command…", AcceptsReturn = true, MinLines = 1, MaxLines = 5,
        TextWrapping = TextWrapping.Wrap, FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace"),
        BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4, 8),
    };
    private readonly TextBlock _status = Kit.Text("Ready", "caption");
    private readonly TextBlock _directory = Kit.Text("", "caption");
    private readonly TextBlock _shell = Kit.Text("Terminal", "small");
    private readonly TextBlock _prompt = Kit.Text(">", "mono", "AccentBrush");
    private readonly TextBlock _hint = Kit.Text("Enter to run · Shift+Enter for a new line", "caption");
    private readonly SelectableTextBlock _output = Kit.Selectable("", "mono");
    private readonly ScrollViewer _outputScroll;
    private readonly ConcurrentQueue<string> _pending = new();
    private readonly StringBuilder _shown = new();
    private readonly List<string> _history = [];
    private readonly Avalonia.Threading.DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private InteractiveTerminalSession? _session;
    private int _queued, _historyIndex;
    private bool _busy, _closed, _started, _rememberInput, _rawInput, _showWelcome = true;
    // Enter pressed while the previous send was still finishing: the prompt already read ready, so the line runs as soon as it can.
    private bool _sendWhenFree;
    private string _draft = "";
    private static readonly Regex EscapeSequences = new(@"\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\))", RegexOptions.Compiled);

    public TerminalTab(MainWindow window, bool usePipeFallback = false)
    {
        _window = window;
        _window.Closed += WindowClosed;
        if (OperatingSystem.IsWindows() && !usePipeFallback)
        {
            _outputScroll = new ScrollViewer();
            _native = new NativeTerminalPane(window, SwitchToPipeFallback);
            Content = _native;
            return;
        }
        _output.FontFamily = FontFamily.Parse("Cascadia Code,Consolas,monospace");
        _output.FontSize = 13;
        _output.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetName(_command, "Terminal command prompt");
        AutomationProperties.SetName(_output, "Terminal output");
        // Intercept before TextBox consumes Enter/Up/Down for multiline editing.
        _command.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            { e.Handled = true; _ = SendAsync(); }
            else if ((e.Key == Key.Up || e.Key == Key.Down) && e.KeyModifiers == KeyModifiers.None && _rememberInput && !(_command.Text ?? "").Contains('\n') && !ProgramInput)
            { e.Handled = true; Recall(e.Key == Key.Up ? -1 : 1); }
            else if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _command.SelectionStart == _command.SelectionEnd)
            { e.Handled = true; _ = StopAsync(); }
            else if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control)
            { e.Handled = true; Clear(); }
        }, RoutingStrategies.Tunnel);
        _outputScroll = new ScrollViewer
        {
            Content = _output, Padding = new Thickness(14, 12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        // Clicking empty terminal space must return typing to the prompt. Text
        // selection stays on the output so Ctrl+C still copies selected output.
        Point? viewportPress = null;
        _outputScroll.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_outputScroll).Properties.IsLeftButtonPressed)
                viewportPress = e.GetPosition(_outputScroll);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _outputScroll.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && viewportPress is { } start)
            {
                var distance = e.GetPosition(_outputScroll) - start;
                if (Math.Abs(distance.X) < 4 && Math.Abs(distance.Y) < 4 && string.IsNullOrEmpty(_output.SelectedText)) FocusInput();
            }
            viewportPress = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        var actions = Kit.Row(2,
            Kit.IconButton(Icons.Stop, "Interrupt shell and child processes", () => _ = StopAsync(), "Ctrl+C"),
            Kit.IconButton(Icons.Refresh, "Restart shell", () => _ = RestartAsync()),
            Kit.IconButton(Icons.External, "Open current folder in external terminal", OpenExternally));
        var options = Kit.IconButton(Icons.Settings, "Terminal options", () => { });
        options.Click += (_, _) => ShowOptions(options);
        actions.Children.Add(options);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 7) };
        _shell.MaxWidth = 110; _shell.TextWrapping = TextWrapping.NoWrap; _shell.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(Kit.Row(7, Kit.Icon(Icons.Terminal, 16), _shell));
        Grid.SetColumn(actions, 1); header.Children.Add(actions);
        bool? wasCompact = null;
        SizeChanged += (_, _) =>
        {
            var compact = Bounds.Width < 330;
            // Only crossing the breakpoint changes the layout; a drag does not rebuild it per pixel.
            if (wasCompact == compact) return;
            wasCompact = compact;
            header.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,Auto");
            header.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
            Grid.SetColumn(actions, compact ? 0 : 1); Grid.SetRow(actions, compact ? 1 : 0);
        };
        _status.MaxWidth = 100; _status.TextWrapping = TextWrapping.NoWrap; _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _directory.TextTrimming = TextTrimming.CharacterEllipsis;
        _directory.TextWrapping = TextWrapping.NoWrap;
        var context = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(14, 0, 14, 5) };
        context.Children.Add(_directory); Grid.SetColumn(_status, 1); context.Children.Add(_status);
        var input = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Margin = new Thickness(14, 0, 12, 0) };
        _prompt.VerticalAlignment = VerticalAlignment.Top; _prompt.Margin = new Thickness(0, 9, 0, 0);
        input.Children.Add(_prompt); Grid.SetColumn(_command, 1); input.Children.Add(_command);
        var promptPanel = new Border { Child = Kit.Column(0, context, input), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 9, 0, 3) };
        promptPanel.Res(Border.BorderBrushProperty, "BorderBrush");
        var footer = new Border { Child = _hint, Padding = new Thickness(14, 3, 14, 8) };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        layout.Children.Add(header); Grid.SetRow(_outputScroll, 1); layout.Children.Add(_outputScroll);
        Grid.SetRow(promptPanel, 2); layout.Children.Add(promptPanel); Grid.SetRow(footer, 3); layout.Children.Add(footer);
        Content = layout;
        _flush.Tick += (_, _) => Flush();
        AttachedToVisualTree += (_, _) =>
        {
            if (_closed) return;
            _flush.Start();
            if (!_started && _window.Workspace.Project is not null)
            {
                try { StartSession(); }
                catch (Exception ex) { _status.Text = Redactor.Redact(ex.Message); }
            }
            RefreshPrompt();
            FocusInput();
        };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) FocusInput(); };
        DetachedFromVisualTree += (_, _) => _flush.Stop();
        RefreshPrompt();
    }

    private bool ProgramInput => _rawInput || _session?.IsCommandRunning == true;

    public void ShowOutput()
    {
        if (_closed) return;
        if (_native is not null) _native.ShowOutput();
        else if (_pipeReplacement is not null) _pipeReplacement.ShowOutput();
        else NativeTerminalPane.ShowOutputDialog(_window, _output.Text ?? "", this);
    }

    /// <summary>Focuses the prompt after tab selection, utility changes or pop-out layout.</summary>
    public void FocusInput()
    {
        if (_native is not null) { _native.FocusInput(); return; }
        if (_pipeReplacement is not null) { _pipeReplacement.FocusInput(); return; }
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && !_window.Dialogs.IsOpen && IsVisible && TopLevel.GetTopLevel(this) is Window window && !window.OwnedWindows.Any(owned => owned.IsVisible) && this.GetVisualAncestors().All(ancestor => ancestor.IsVisible))
            _command.Focus();
    }, Avalonia.Threading.DispatcherPriority.Input);
    }

    private void SwitchToPipeFallback()
    {
        if (_closed) return;
        if (_native is { } native) { _ = native.DisposeAsync(); _native = null; }
        _pipeReplacement = new TerminalTab(_window, usePipeFallback: true);
        Content = _pipeReplacement;
        _pipeReplacement.FocusInput();
    }

    private void RefreshPrompt()
    {
        var directory = _session?.CurrentDirectory ?? _window.Workspace.Project?.Path;
        _directory.Text = directory is null ? "Choose a project to open a terminal" : Redactor.ForReading(directory);
        ToolTip.SetTip(_directory, directory is null ? null : Redactor.Redact(directory));
        _shell.Text = _session?.ShellName ?? "User terminal";
        if (_session is { IsRunning: false }) _status.Text = "Stopped";
        else if (_session?.IsCommandRunning == true) _status.Text = "Running";
        else _status.Text = "Ready";
        _prompt.Text = ">";
        _command.PlaceholderText = ProgramInput ? "Program input…" : "Type a command…";
        _hint.Text = ProgramInput ? "Input goes to the active program · Ctrl+C stops the shell"
            : "Enter to run · Shift+Enter for a new line · " + (_rememberInput ? "up/down arrows for history" : "History off · enable in options");
    }

    private void StartSession()
    {
        if (_closed) throw new InvalidOperationException("Terminal tab is closed.");
        var session = new InteractiveTerminalSession(_window.Workspace.Core.Platform, NativeTerminalPane.StartDirectory(_window.Workspace.Project?.Path), _window.Workspace.Core.Log);
        session.Output += (_, text) => Enqueue(text);
        session.PromptChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_session, session)) RefreshPrompt(); });
        session.Start(); _session = session; _started = true;
        if (_showWelcome) { Enqueue(session.ShellName + " · user session\n" + Redactor.ForReading(session.CurrentDirectory) + "\n\n"); _showWelcome = false; }
        RefreshPrompt(); _ = ObserveExitAsync(session);
    }

    private async Task ObserveExitAsync(InteractiveTerminalSession session)
    {
        try { await session.Completion; }
        catch (Exception ex) { Enqueue("\nShell error: " + Redactor.Redact(ex.Message) + "\n"); }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_session, session)) { Enqueue("\n[Shell stopped. Restart to continue.]\n"); RefreshPrompt(); } });
    }

    /// <summary>Starts the shell if needed and runs one command, echoing it like typed input.</summary>
    public async Task RunAsync(string text)
    {
        if (_native is not null) { await _native.RunCommandAsync(text); return; }
        try
        {
            if (!_started) StartSession();
            if (_session is not { IsRunning: true } session) throw new InvalidOperationException("Shell stopped.");
            Enqueue("\n" + Redactor.ForReading(session.CurrentDirectory) + " > " + Redactor.Redact(text) + "\n");
            await session.SendCommandAsync(text);
            RefreshPrompt();
        }
        catch (Exception ex) { _status.Text = Redactor.Redact(ex.Message); Enqueue("\n" + Redactor.Redact(ex.Message) + "\n"); }
    }

    private async Task SendAsync()
    {
        if (_closed) return;
        if (_busy) { _sendWhenFree = true; return; }
        _sendWhenFree = false;
        var text = _command.Text ?? "";
        if (!ProgramInput && string.IsNullOrWhiteSpace(text)) return;
        _busy = true;
        try
        {
            if (!_started) StartSession();
            if (_session is not { IsRunning: true } session) throw new InvalidOperationException("Shell stopped. Choose Restart shell.");
            var programInput = ProgramInput;
            _command.Text = "";
            if (programInput) await session.SendLineAsync(text);
            else
            {
                Enqueue("\n" + Redactor.ForReading(session.CurrentDirectory) + " > " + Redactor.Redact(text) + "\n");
                var sending = session.SendCommandAsync(text);
                // Show the running-input state before yielding to the UI. Otherwise
                // the cleared prompt briefly still claims it is ready for history.
                RefreshPrompt();
                await sending;
                if (_rememberInput && Redactor.Redact(text) == text)
                {
                    _history.Add(text); if (_history.Count > 100) _history.RemoveAt(0);
                }
            }
            _historyIndex = _history.Count; _draft = ""; RefreshPrompt();
        }
        catch (Exception ex) { _status.Text = Redactor.Redact(ex.Message); Enqueue("\n" + Redactor.Redact(ex.Message) + "\n"); }
        finally { _busy = false; FocusInput(); SendIfWaiting(); }
    }

    private void SendIfWaiting()
    {
        if (!_sendWhenFree || _closed) return;
        _sendWhenFree = false;
        _ = SendAsync();
    }

    private void Recall(int direction)
    {
        if (!_rememberInput) return;
        if (_historyIndex == _history.Count) _draft = _command.Text ?? "";
        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        _command.Text = _historyIndex == _history.Count ? _draft : _history[_historyIndex];
        _command.CaretIndex = _command.Text?.Length ?? 0;
    }

    private void ShowOptions(Button anchor)
    {
        var menu = new ContextMenu();
        MenuItem Item(string title, Action action)
        { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); return item; }
        menu.Items.Add(Item("Clear scrollback  ·  Ctrl+L", Clear));
        menu.Items.Add(Item((_rememberInput ? "Disable" : "Enable") + " command history for this tab", () =>
        {
            _rememberInput = !_rememberInput;
            if (!_rememberInput) { _history.Clear(); _historyIndex = 0; _draft = ""; }
            RefreshPrompt();
        }));
        menu.Items.Add(Item("Forget command history", () => { _history.Clear(); _historyIndex = 0; _draft = ""; }));
        menu.Items.Add(Item((_rawInput ? "Automatic" : "Force raw") + " program input", () => { _rawInput = !_rawInput; RefreshPrompt(); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Terminal compatibility…", () => _ = _window.ConfirmAsync("Terminal compatibility", "This is a persistent shell over UTF-8 pipes, not a PTY. Commands, multiline input, streaming and line-based program prompts work. Fullscreen apps, cursor addressing, shell completion and raw key input require the external terminal. Ctrl+C stops the entire shell tree; Restart starts a fresh shell. Command history is opt-in, kept only in this tab, and never records program input. The folder is reported by the shell after each completed command.", "Close", "Close")));
        anchor.ContextMenu = menu;
        menu.Closed += (_, _) => FocusInput();
        menu.Open(anchor);
    }

    private void Enqueue(string text)
    {
        _pending.Enqueue(text);
        if (Interlocked.Increment(ref _queued) <= 500) return;
        if (_pending.TryDequeue(out _)) Interlocked.Decrement(ref _queued);
    }

    private void Flush()
    {
        if (!IsVisible) return;
        var changed = false;
        var follow = _outputScroll.Extent.Height - _outputScroll.Viewport.Height - _outputScroll.Offset.Y < 36;
        for (var count = 0; count < 200 && _pending.TryDequeue(out var text); count++)
        { Interlocked.Decrement(ref _queued); _shown.Append(text); changed = true; }
        if (!changed) return;
        var safe = EscapeSequences.Replace(Redactor.Redact(_shown.ToString()), "");
        if (_shown.Length > 100_000)
        {
            var cut = _shown.ToString().IndexOf('\n', _shown.Length - 80_000);
            _shown.Remove(0, cut >= 0 ? cut + 1 : _shown.Length - 80_000);
        }
        if (safe.Length > 100_000) safe = safe[^80_000..];
        _output.Text = safe;
        if (follow) Avalonia.Threading.Dispatcher.UIThread.Post(() => _outputScroll.ScrollToEnd());
    }

    private async Task StopAsync()
    {
        if (_session is { } session) await session.StopAsync();
        RefreshPrompt();
    }

    public void Close()
    {
        if (_closed) return; _closed = true; _window.Closed -= WindowClosed;
        if (_native is { } native) _ = native.DisposeAsync();
        _pipeReplacement?.Close();
        _flush.Stop(); _history.Clear(); if (_session is { } session) _ = session.DisposeAsync();
    }
    private void WindowClosed(object? sender, EventArgs args) => Close();

    private async Task RestartAsync()
    {
        if (_busy || _closed) return;
        if (_session?.IsRunning == true && !await _window.ConfirmAsync("Restart shell?", "The shell and its child processes stop. Variables and directory changes reset.", "Restart", "Cancel")) return;
        _busy = true;
        try
        {
            if (_session is { } session) await session.DisposeAsync(); _session = null;
            _rawInput = false; Enqueue("\n[New shell session]\n"); StartSession();
        }
        catch (Exception ex) { _status.Text = Redactor.Redact(ex.Message); }
        finally { _busy = false; FocusInput(); SendIfWaiting(); }
    }

    private void Clear()
    { _shown.Clear(); while (_pending.TryDequeue(out _)) Interlocked.Decrement(ref _queued); _output.Text = ""; }

    private void OpenExternally()
    {
        var directory = _session?.CurrentDirectory ?? _window.Workspace.Project?.Path;
        if (directory is not null && Directory.Exists(directory)) _window.Workspace.Core.Platform.OpenTerminal(directory);
    }
}
/// <summary>Read-only view of one command reported by an agent. It never reruns the command.</summary>
public sealed class ObservedTerminalTab : UserControl
{
    private readonly FollowScrollView _follow;
    private readonly TextBlock _status = Kit.Text("Running", "caption");
    private readonly TextBlock _output = Kit.Selectable("", "mono");
    private readonly StringBuilder _shown = new();

    public ObservedTerminalTab(string agent, string directory, string command = "")
    {
        _output.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var title = Kit.Text(command.Length > 0 ? Redactor.Redact(Trex.Core.Sessions.CommandText.Display(command.Split('\n')[0])) : agent + " command", "mono");
        title.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        title.MaxLines = 3;
        var clear = Kit.Button("Clear", () => { _shown.Clear(); _output.Text = ""; }, "subtle");
        var scroll = new ScrollViewer
        {
            Padding = new Thickness(12, 8),
            Content = Kit.Column(6,
                title,
                Kit.Text($"{agent} · {Redactor.ForReading(directory)}", "caption"),
                Kit.Row(8, _status, clear),
                _output),
        };
        Content = _follow = new FollowScrollView(scroll);
    }

    private string? _ended;

    /// <summary>The command's program is still there, or is gone. The agent's own report can come long before the program ends.</summary>
    public void Follow(Trex.Core.Runtime.RunningCommand? running)
    {
        if (running is not null)
        {
            _ended ??= _status.Text == "Running" ? null : _status.Text;
            _status.Text = (running.Background ? "Running in the background" : "Running") + (running.LastLine.Length > 0 ? " · " + running.LastLine : "");
        }
        else if (_status.Text?.StartsWith("Running in", StringComparison.Ordinal) == true) _status.Text = _ended ?? "Finished";
        else if (_status.Text?.StartsWith("Running ·", StringComparison.Ordinal) == true) _status.Text = "Running";
    }

    /// <summary>The request ended: a command that never reported its end is shown as finished.</summary>
    public void MarkEnded()
    {
        Follow(null);
        if (_status.Text == "Running") _status.Text = "Finished (the agent reported no exit code)";
    }

    public void Observe(Trex.Core.Agents.AgentActivity activity)
    {
        if (activity.Kind == Trex.Core.Agents.ActivityKind.ToolStarted) return; // the command is the title
        else if (activity.Kind == Trex.Core.Agents.ActivityKind.Output) Append(activity.Text);
        else if (activity.Kind == Trex.Core.Agents.ActivityKind.ToolFinished)
            _status.Text = activity.ExitCode is { } code ? "Exited: " + code : "Finished (exit code unavailable)";
    }

    private void Append(string text)
    {
        _shown.AppendLine(Redactor.Redact(text));
        if (_shown.Length > 100_000) _shown.Remove(0, _shown.Length - 80_000);
        _output.Text = _shown.ToString();
        _follow.ContentChanged();
    }
}
