using Trex.Core.Runtime;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Iciclecreek.Terminal;
using Porta.Pty;
using XTerm.Options;

namespace Trex.Desktop.Pages;

/// <summary>A user-owned ConPTY and VT renderer. Never receives agent tool requests.</summary>
public sealed class NativeTerminalPane : UserControl, IAsyncDisposable
{
    private readonly MainWindow _window;
    private readonly Action _fallback;
    private readonly TerminalControl _terminal;
    private readonly TextBlock _status = Kit.Text("Starting", "caption");
    private readonly TextBlock _directory = Kit.Text("", "caption");
    private readonly TextBlock _shell = Kit.Text("PowerShell", "small");
    private readonly TextBlock _error = Kit.Text("", "small", "DangerBrush");
    private readonly StackPanel _recovery;
    private IPtyConnection? _connection;
    private CancellationTokenSource? _starting;
    private bool _disposed, _changing, _rendererReady;
    private long _generation;
    private string _initialDirectory = "";

    public NativeTerminalPane(MainWindow window, Action fallback)
    {
        _window = window; _fallback = fallback;
        // The package's process-static style flag outlives Avalonia applications
        // (notably headless test applications). Ensure this actual app has its theme.
        if (Application.Current is { } app)
        {
            var theme = new Uri("avares://Iciclecreek.Avalonia.Terminal/Themes/Generic.axaml");
            if (!app.Styles.OfType<StyleInclude>().Any(style => style.Source == theme))
                app.Styles.Insert(0, new StyleInclude(theme) { Source = theme });
        }
        _terminal = new TerminalControl
        {
            // Prevent the renderer's Loaded hook from spawning an unowned default process.
            Process = "", BufferSize = 2000, FontSize = 14,
            FontFamily = FontFamily.Parse("Cascadia Mono,Consolas,monospace"),
            AllowWindowOps = false,
            Options = SafeOptions(),
        };
        _terminal.TemplateApplied += (_, e) => _rendererReady = e.NameScope.Find<TerminalView>("PART_TerminalView") is not null;
        _terminal.Res(TemplatedControl.BackgroundProperty, "TerminalSurfaceBrush");
        _terminal.Res(TemplatedControl.ForegroundProperty, "TerminalTextBrush");
        AutomationProperties.SetName(_terminal, "Native terminal viewport");
        _terminal.ProcessExited += (_, e) =>
        {
            if (_disposed || e.SessionId != _terminal.SessionId) return;
            SetStatus("The shell stopped · exit code " + e.ExitCode, e.ExitCode != 0);
            _window.Workspace.Core.Log.Write("user_native_terminal_exited", new { origin = "user", exit = e.ExitCode });
        };
        _terminal.PropertyChanged += (_, e) => { if (e.Property == TerminalControl.CurrentDirectoryProperty) UpdateDirectory(); };
        var actions = Kit.Row(2,
            Kit.IconButton(Icons.Copy, "Copy terminal selection", () => _ = _terminal.CopyAsync()),
            Kit.IconButton(Icons.Stop, "Stop the running program", () => _ = InterruptAsync(), "Ctrl+C"),
            Kit.IconButton(Icons.Refresh, "Restart shell", () => _ = RestartAsync()),
            Kit.IconButton(Icons.External, "Open current folder in external terminal", OpenExternally));
        var options = Kit.IconButton(Icons.Settings, "Terminal options", () => { });
        options.Click += (_, _) => ShowOptions(options); actions.Children.Add(options);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 6) };
        _shell.MaxWidth = 100; _shell.TextWrapping = TextWrapping.NoWrap; _shell.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(Kit.Row(7, Kit.Icon(Icons.Terminal, 16), _shell)); Grid.SetColumn(actions, 1); header.Children.Add(actions);
        SizeChanged += (_, _) =>
        {
            var compact = Bounds.Width < 330;
            header.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,Auto");
            header.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
            Grid.SetColumn(actions, compact ? 0 : 1); Grid.SetRow(actions, compact ? 1 : 0);
        };
        _directory.TextWrapping = TextWrapping.NoWrap; _directory.TextTrimming = TextTrimming.CharacterEllipsis;
        var context = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(12, 0, 12, 6) };
        // The shell prompt already shows the folder, so no second path line is drawn here. UpdateDirectory still keeps the text for tooltips and automation.
        Grid.SetColumn(_status, 0); context.Children.Add(_status);
        _status.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) context.IsVisible = !string.IsNullOrEmpty(_status.Text); };
        context.IsVisible = !string.IsNullOrEmpty(_status.Text);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 0 };
        layout.Children.Add(header); Grid.SetRow(context, 1); layout.Children.Add(context);
        var viewport = new Border { Child = _terminal, Padding = new Thickness(8, 5), BorderThickness = new Thickness(0, 1, 0, 0) };
        viewport.Res(Border.BorderBrushProperty, "BorderBrush");
        viewport.Res(Border.BackgroundProperty, "TerminalSurfaceBrush");
        Grid.SetRow(viewport, 2); layout.Children.Add(viewport);
        var recovery = _recovery = Kit.Column(6, _error, Kit.Button("Use the simple terminal", _fallback, "subtle"));
        recovery.IsVisible = false; Grid.SetRow(recovery, 3); layout.Children.Add(recovery);
        Content = layout;
        Loaded += async (_, _) =>
        {
            if (_disposed) return;
            try
            {
                _terminal.ApplyTemplate();
                if (!_rendererReady) throw new InvalidOperationException("Native terminal renderer template is unavailable.");
                // T-Rex, not visual-tree detach, owns the connection. Tab switches and
                // pop-out must not terminate or detach the active reader/process.
                _terminal.BeginReparent();
                if (_connection is null) await StartAsync();
                FocusInput();
            }
            catch (Exception ex)
            {
                if (_disposed) return;
                SetStatus("The terminal did not start", true);
                _error.Text = "The terminal could not start: " + Redactor.Redact(ex.Message);
                recovery.IsVisible = true;
                _window.Workspace.Core.Log.Write("user_native_terminal_start_failed", new { origin = "user", error = ex.GetType().Name });
            }
        };
    }

    public static TerminalOptions SafeOptions() => new()
    {
        ClipboardReadEnabled = false, ClipboardWriteEnabled = false,
        SixelEnabled = false, KittyGraphicsEnabled = false, KittyNotificationsEnabled = false,
        Scrollback = 2000,
        // The renderer paints erased and backspaced cells with the theme background. Its default is opaque black,
        // which showed as black blocks on the dark-blue terminal surface. Match the surface exactly.
        Theme = new ThemeOptions
        {
            Background = "#111720", Foreground = "#EEF3FA", Cursor = "#EEF3FA", CursorAccent = "#111720",
            Selection = "#3A4A66", SelectionInactive = "#2A3548",
        },
    };

    public TerminalControl Viewport => _terminal;
    /// <summary>The status line ("Starting shell", "Shell ready", an error). Tests record it when the shell is slow.</summary>
    public string StatusText => _status.Text ?? "";
    public bool IsRendererReady => _rendererReady;
    public bool IsRunning => !_disposed && _rendererReady && _terminal.IsLive;
    public string CurrentDirectory
    {
        get
        {
            var directory = _terminal.CurrentDirectory ?? _initialDirectory;
            if (Uri.TryCreate(directory, UriKind.Absolute, out var uri) && uri.IsFile) directory = uri.LocalPath;
            // OSC 7 is a file URI; XTerm may report its /C:/path AbsolutePath.
            if (OperatingSystem.IsWindows() && directory.Length > 3 && directory[0] == '/' && char.IsAsciiLetter(directory[1]) && directory[2] == ':') directory = directory[1..];
            return directory.Replace('/', Path.DirectorySeparatorChar);
        }
    }

    public void FocusInput() => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed && !_window.Dialogs.IsOpen && IsVisible && TopLevel.GetTopLevel(this) is Window top && !top.OwnedWindows.Any(item => item.IsVisible)
            && this.GetVisualAncestors().All(item => item.IsVisible)) _terminal.Focus();
    }, DispatcherPriority.Input);

    private async Task StartAsync()
    {
        if (_disposed || _starting is not null || _connection is not null) return;
        var platform = _window.Workspace.Core.Platform;
        // Without a project the shell starts in the user's home folder instead of refusing to start.
        var project = StartDirectory(_window.Workspace.Project?.Path);
        var shell = platform.FindExecutable("pwsh") ?? platform.FindExecutable("powershell") ?? throw new FileNotFoundException("No PowerShell found.");
        _initialDirectory = Path.GetFullPath(project); _shell.Text = Path.GetFileNameWithoutExtension(shell);
        SetStatus("Starting shell"); UpdateDirectory();
        var generation = ++_generation;
        using var starting = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _starting = starting;
        try
        {
            var connection = await PtyProvider.SpawnAsync(new PtyOptions
            {
                Name = "T-Rex user terminal", App = shell, Cwd = _initialDirectory,
                Cols = Math.Max(20, _terminal.Terminal.Cols), Rows = Math.Max(5, _terminal.Terminal.Rows),
                CommandLine = ["-NoLogo", "-NoProfile", "-NoExit", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(PowerShellBootstrap))],
                Environment = platform.ChildEnvironment().Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value!),
            }, starting.Token);
            if (_disposed || generation != _generation) { connection.Kill(); connection.Dispose(); return; }
            _connection = connection;
            _terminal.AttachConnection(connection); _terminal.BeginReparent();
            SetStatus("Shell ready"); _recovery.IsVisible = false; FocusInput();
            _window.Workspace.Core.Log.Write("user_native_terminal_started", new { origin = "user", pid = connection.Pid, transport = "ConPTY" });
        }
        catch
        {
            if (_disposed || generation != _generation) return;
            if (_connection is not null) { _connection.Kill(); _connection.Dispose(); _connection = null; }
            throw;
        }
        finally { if (ReferenceEquals(_starting, starting)) _starting = null; }
    }

    /// <summary>Project folder when it exists, otherwise the user's home folder.</summary>
    internal static string StartDirectory(string? project) =>
        project is { Length: > 0 } && Directory.Exists(project) ? project : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    internal const string PowerShellBootstrap = """
        [Console]::InputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        [Console]::TreatControlCAsInput = $false
        # A host started by a test runner or another console may inherit Ctrl+C-ignore.
        # Reset only this child process, never the desktop app's console handler.
        # The P/Invoke is emitted in memory: Add-Type would start the C# compiler, which takes seconds on a cold machine
        # and delayed the first prompt (and any command typed into it) past the sign-in terminal's wait.
        $trexType = [AppDomain]::CurrentDomain.DefineDynamicAssembly([Reflection.AssemblyName]::new('TrexConsole'), [Reflection.Emit.AssemblyBuilderAccess]::Run).DefineDynamicModule('TrexConsole').DefineType('TrexConsole', 'Public, Sealed, Abstract')
        $trexType.DefinePInvokeMethod('SetConsoleCtrlHandler', 'kernel32.dll', 'Public, Static, PinvokeImpl', 'Standard', [bool], [Type[]]@([IntPtr], [bool]), 'Winapi', 'Auto').SetImplementationFlags('PreserveSig')
        $global:TrexCtrlCRestored = $trexType.CreateType()::SetConsoleCtrlHandler([IntPtr]::Zero, $false)
        Remove-Variable trexType
        # Importing directly is much faster than listing every available module first.
        Import-Module PSReadLine -ErrorAction SilentlyContinue
        if (Get-Module PSReadLine) { Set-PSReadLineOption -HistorySaveStyle SaveNothing }
        $global:TrexLastHistory = 0
        function global:prompt {
            $succeeded = $?
            $code = $global:LASTEXITCODE
            $e = [char]27
            $location = Microsoft.PowerShell.Management\Get-Location
            if ($location.Provider.Name -eq 'FileSystem') {
                $uri = [Uri]::new($location.ProviderPath + [IO.Path]::DirectorySeparatorChar).AbsoluteUri
                [Console]::Write([string]$e + ']7;' + $uri + [char]7)
            }
            # Each finished command gets a one-line result: check or cross, exit code and duration.
            $result = ''
            $last = Get-History -Count 1
            # The first prompt follows T-Rex's own startup script; it is not a user command.
            if ($global:TrexFirstPrompt -ne $false) { $global:TrexFirstPrompt = $false; if ($last) { $global:TrexLastHistory = $last.Id } }
            elseif ($last -and $last.Id -ne $global:TrexLastHistory) {
                $global:TrexLastHistory = $last.Id
                $ms = ($last.EndExecutionTime - $last.StartExecutionTime).TotalMilliseconds
                $time = if ($ms -ge 1000) { '{0:0.0}s' -f ($ms / 1000) } else { '{0:0}ms' -f $ms }
                if ($succeeded) { $result = "$e[32m" + [char]0x2713 + " done$e[90m in $time$e[0m`n" }
                else { $result = "$e[31m" + [char]0x2717 + " failed" + $(if ($code) { " (exit $code)" } else { '' }) + "$e[90m in $time$e[0m`n" }
            }
            # A blank line separates each command's output from the next prompt.
            $result + "`n$e[36mPS " + $location.Path + "$e[0m> "
        }
        """;

    private void UpdateDirectory()
    {
        _directory.Text = Redactor.RedactPaths(CurrentDirectory);
        ToolTip.SetTip(_directory, Redactor.Redact(CurrentDirectory));
    }

    private void SetStatus(string message, bool error = false)
    {
        _status.Text = message;
        _status.Res(TextBlock.ForegroundProperty, error ? "DangerBrush" : "Text2Brush");
    }

    /// <summary>Types one command into the real pseudo-terminal once the shell is ready, so interactive programs (sign-in) work.</summary>
    public async Task RunCommandAsync(string command)
    {
        for (var attempt = 0; attempt < 200 && !IsRunning && !_disposed; attempt++) await Task.Delay(50);
        if (!IsRunning) { SetStatus("Shell not ready", true); return; }
        try { await _terminal.SendInputAsync(command + "\r"); }
        catch (Exception ex) { SetStatus("The input was not sent", true); _error.Text = "The program did not receive that input. " + Redactor.Redact(ex.Message); _recovery.IsVisible = true; }
    }

    public async Task InterruptAsync()
    {
        try { if (IsRunning) await _terminal.SendInputAsync("\u0003"); }
        catch (Exception ex) { SetStatus("The input was not sent", true); _error.Text = "The program did not receive that input. " + Redactor.Redact(ex.Message); _recovery.IsVisible = true; }
    }

    /// <summary>An explicit, local text snapshot for accessibility and selection.</summary>
    public void ShowOutput()
    {
        if (_disposed) return;
        if (!_rendererReady) { ShowOutputDialog(_window, "Terminal viewport is starting.", this); return; }
        var terminal = _terminal.Terminal;
        var count = terminal.Buffer.Lines.Length;
        var lines = new List<string>(Math.Min(count, 2000));
        for (var index = Math.Max(0, count - 2000); index < count; index++)
        {
            // The PTY reader can evict scrollback while this explicit snapshot is taken.
            try { lines.Add(terminal.GetLine(index) ?? ""); }
            catch (ArgumentOutOfRangeException) { break; }
            catch (IndexOutOfRangeException) { break; }
        }
        ShowOutputDialog(_window, string.Join("\n", lines).TrimEnd(), this);
    }

    internal static void ActivateDialogOwner(MainWindow window, Control origin)
    {
        if (TopLevel.GetTopLevel(origin) is Window owner && !ReferenceEquals(owner, window))
        {
            window.Show(); window.Activate();
        }
    }

    internal static void ShowOutputDialog(MainWindow window, string snapshot, Control origin)
    {
        ActivateDialogOwner(window, origin);
        var safe = Redactor.Redact(snapshot);
        if (safe.Length > 200_000) safe = safe[^200_000..];
        var text = new TextBox
        {
            Text = safe, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = FontFamily.Parse("Cascadia Mono,Consolas,monospace"), MinHeight = 160,
        };
        AutomationProperties.SetName(text, "Terminal output snapshot");
        _ = window.Dialogs.ShowAsync("Read terminal output", text, ["Close"], maxWidth: 900);
    }

    private async Task RestartAsync()
    {
        if (_changing || _disposed) return;
        _changing = true;
        try
        {
            if (IsRunning)
            {
                ActivateDialogOwner(_window, this);
                if (!await _window.ConfirmAsync("Restart shell?", "The shell and its child processes stop. Start a fresh session?", "Restart", "Cancel")) return;
            }
            Stop(); await StartAsync();
        }
        catch (Exception ex) { SetStatus("The terminal did not restart", true); _error.Text = "The terminal did not restart. " + Redactor.Redact(ex.Message); _recovery.IsVisible = true; }
        finally { _changing = false; FocusInput(); }
    }

    private void Stop()
    {
        ++_generation; _starting?.Cancel(); _starting = null;
        var connection = _connection; _connection = null;
        try { _terminal.DetachConnection(); } catch (Exception) { }
        if (connection is null) return;
        try { connection.Kill(); } catch (Exception) { }
        try { connection.Dispose(); } catch (Exception) { }
        SetStatus("Shell stopped");
    }

    private void ShowOptions(Button anchor)
    {
        var menu = new ContextMenu();
        MenuItem Item(string title, Action action) { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); return item; }
        menu.Items.Add(Item("Paste", () => _ = _terminal.PasteAsync()));
        menu.Items.Add(Item("Read terminal output", ShowOutput));
        menu.Items.Add(Item("Stop shell and child processes", Stop));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Use compatibility shell…", async () =>
        {
            if (IsRunning) ActivateDialogOwner(_window, this);
            if (!IsRunning || await _window.ConfirmAsync("Use compatibility shell?", "This closes the native shell. The new shell starts in the project folder.", "Switch", "Cancel")) _fallback();
        }));
        anchor.ContextMenu = menu; menu.Closed += (_, _) => FocusInput(); menu.Open(anchor);
    }

    private void OpenExternally()
    {
        var directory = CurrentDirectory;
        if (Directory.Exists(directory)) _window.Workspace.Core.Platform.OpenTerminal(directory);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true; Stop(); _terminal.EndReparent(); _terminal.Dispose();
        return ValueTask.CompletedTask;
    }
}
