using Trex.Core;
using Trex.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Trex.Desktop;

public partial class App : Application
{
    public static readonly ThemeVariant HighContrast = new("HighContrast", ThemeVariant.Dark);
    private static TrexCore? _core;
    private static readonly Dictionary<string, MainWindow> ProjectWindows = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<Workspace> OpenWorkspaces = [];
    internal static bool HasRunningRequests => OpenWorkspaces.Any(workspace => workspace.IsRunning);
    /// <summary>A side thread's workspace counts as running work too, so the app never updates or closes under it unasked.</summary>
    internal static void Track(Workspace workspace) => OpenWorkspaces.Add(workspace);
    internal static void Untrack(Workspace workspace) => OpenWorkspaces.Remove(workspace);

    public static void OpenProjectWindow(string path)
    {
        if (_core is null || !Directory.Exists(path)) return;
        path = Path.GetFullPath(path);
        if (ProjectWindows.TryGetValue(path, out var existing)) { existing.Activate(); return; }
        var workspace = new Workspace(_core, path);
        var window = new MainWindow(workspace);
        RegisterWindow(window, workspace);
        window.Show();
        window.Activate();
    }

    private static void RegisterWindow(MainWindow window, Workspace workspace)
    {
        OpenWorkspaces.Add(workspace);
        if (workspace.Project is { } project) ProjectWindows[Path.GetFullPath(project.Path)] = window;
        window.Closed += (_, _) =>
        {
            workspace.Shutdown();
            OpenWorkspaces.Remove(workspace);
            foreach (var key in ProjectWindows.Where(pair => pair.Value == window).Select(pair => pair.Key).ToList()) ProjectWindows.Remove(key);
            // Spino lives as long as T-Rex does: when the last T-Rex window closes, Spino closes too, so the app can exit.
            if (OpenWorkspaces.Count == 0) SpinoHost.Stop();
        };
        workspace.ProjectChanged += () =>
        {
            foreach (var key in ProjectWindows.Where(pair => pair.Value == window).Select(pair => pair.Key).ToList()) ProjectWindows.Remove(key);
            if (workspace.Project is { } current) ProjectWindows[Path.GetFullPath(current.Path)] = window;
        };
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Ui.WheelScroll.Register();
        Ui.RtlText.FollowTyping();
        AddHighContrastTheme();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Started on the UI thread so its stall probe never creates the dispatcher from another thread.
        PerfDiagnostics.StartFromEnvironment();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Updates install only releases signed with the T-Rex release key (see UpdateService); Settings > Updates offers them.
            _core = new TrexCore(safeMode: Program.SafeMode);
            // Dictation finds FFmpeg and whisper.cpp where a terminal would, even when the app is started from the Dock or a desktop entry.
            Trex.Desktop.Ui.FfmpegWhisperDictation.Locator = _core.Platform.FindExecutable;
            _core.Start();
            ApplyBackground(_core.Settings.BackgroundStyle);
            ApplyTheme(_core.Settings.Theme);
            ApplyTextScale(_core.Settings.TextScale);
            if (PlatformSettings is { } settings) settings.ColorValuesChanged += (_, _) => ApplyTheme(_core.Settings.Theme);
            var workspace = new Workspace(_core);
            var window = new MainWindow(workspace);
            RegisterWindow(window, workspace);
            // Snapshot references a deleted session left behind are storage nobody needs. The sweep runs after the window is up, never before it,
            // and a failure is logged rather than shown: it is cleanup, not something the user asked for.
            _ = Task.Run(async () =>
            {
                try { await _core.SweepSnapshots(); }
                catch (Exception ex) { _core.Log.Error("snapshot_sweep_failed", ex); }
            });
            // A failing button handler (full disk, read-only folder, agent error) must not close the app.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                _core.Log.Error("ui_error", e.Exception);
                window.Toast("That did not work", "Nothing was changed. Open the log for details.", ToastKind.Error);
                e.Handled = true;
            };
            desktop.MainWindow = window;
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            desktop.ShutdownRequested += (_, _) =>
            {
                foreach (var open in OpenWorkspaces.ToList()) open.Shutdown();
            };
            var activation = new CancellationTokenSource();
            _ = DesktopInstance.ListenAsync(Program.ActivationPipe, async () => await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var target = desktop.Windows.LastOrDefault(candidate => candidate is MainWindow);
                if (target is null) return false;
                target.Show(); target.WindowState = WindowState.Normal; target.Activate();
                Program.StartupLog("window_activated", "Existing desktop window restored");
                return target.IsVisible;
            }), activation.Token, error => Program.StartupLog("activation_error", error.Message));
            desktop.Exit += (_, _) =>
            {
                activation.Cancel();
                SpinoHost.Stop();
                foreach (var open in OpenWorkspaces.ToList()) open.Shutdown();
                _core.Stop(clean: true);
                Program.StartupLog("desktop_exit", "Desktop lifetime exited cleanly");
            };
            if (Program.StartupSmokeTest)
            {
                // Use the native desktop lifetime and normal shutdown. No inference or sign-in is needed.
                window.Opened += (_, _) => Dispatcher.UIThread.Post(() => _ = DesktopSmoke.RunAsync(window), DispatcherPriority.Background);
            }
            if (!Program.StartupSmokeTest && (Program.StartMinimized || _core.Settings.LaunchMinimized)) window.WindowState = WindowState.Minimized;
            else
            {
                // An interactive launch must explicitly show a usable window, including after a hidden parent launch.
                window.Show(); window.Activate();
            }
            // Spino, the floating voice and command assistant, starts once T-Rex's window is up (never in the startup smoke test).
            if (!Program.StartupSmokeTest && Trex.Core.Spino.SpinoData.MoveEarlierFolder()) _core.Log.Write("spino_data_moved");
            if (!Program.StartupSmokeTest)
                Dispatcher.UIThread.Post(() =>
                {
                    try { SpinoHost.Start(_core); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { _core.Log.Error("spino_start_failed", ex); }
                }, DispatcherPriority.Background);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Applies System, Light or Dark immediately (no restart). System follows the OS, including high contrast.</summary>
    public static void ApplyTheme(ThemeChoice choice)
    {
        if (Current is not { } app) return;
        // TREX_HIGH_CONTRAST=1 previews the high-contrast theme without changing the system setting (testing and screenshots).
        var contrast = app.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High || Environment.GetEnvironmentVariable("TREX_HIGH_CONTRAST") == "1";
        app.RequestedThemeVariant = choice switch
        {
            ThemeChoice.Light => ThemeVariant.Light,
            ThemeChoice.Dark => ThemeVariant.Dark,
            _ => contrast ? HighContrast : ThemeVariant.Default,
        };
    }

    /// <summary>Scales the whole type ramp (accessibility: larger text without relayout bugs).</summary>
    public static void ApplyTextScale(double scale)
    {
        if (Current is not { } app) return;
        foreach (var (key, size) in new[] { ("FontCaption", 12.0), ("FontSmall", 13.0), ("FontBody", 14.0), ("FontSubtitle", 16.0), ("FontTitle", 20.0), ("FontDisplay", 28.0), ("ControlContentThemeFontSize", 14.0) })
            app.Resources[key] = Math.Round(size * scale, 1);
    }

    public static void ApplyBackground(BackgroundStyle style)
    {
        if (Current is not { } app || !app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out var dark)
            || dark is not ResourceDictionary palette) return;
        var blue = style == BackgroundStyle.BlueTinted;
        foreach (var (key, black, tinted) in new[]
        {
            ("AppBg", "#000000", "#111720"), ("Panel", "#050506", "#131A24"), ("Surface", "#0A0B0D", "#18212D"),
            ("Surface2", "#131519", "#202C3B"), ("SurfaceHover", "#1C1F24", "#29384A"),
            ("Border", "#1E2126", "#2D3C4E"), ("BorderStrong", "#3A3F48", "#485C73"),
        })
            palette[key] = Color.Parse(blue ? tinted : black);
    }

    private void AddHighContrastTheme()
    {
        var colors = new Dictionary<string, string>
        {
            ["AppBg"] = "#000000", ["Panel"] = "#000000", ["Surface"] = "#000000", ["Surface2"] = "#0A0A0A", ["SurfaceHover"] = "#1A1A1A",
            ["Border"] = "#FFFFFF", ["BorderStrong"] = "#FFFFFF", ["Text"] = "#FFFFFF", ["Text2"] = "#FFFFFF", ["Text3"] = "#E0E0E0",
            ["Accent"] = "#FFFF00", ["AccentHover"] = "#FFFF66", ["AccentText"] = "#000000", ["AccentSoft"] = "#1A1A00",
            ["Success"] = "#3FF23F", ["SuccessSoft"] = "#002200", ["Warning"] = "#FFB000", ["WarningSoft"] = "#221800",
            ["Danger"] = "#FF6B6B", ["DangerSoft"] = "#220000", ["Info"] = "#6BD5FF", ["InfoSoft"] = "#001A22",
            ["DiffAdd"] = "#003300", ["DiffRemove"] = "#330000", ["Focus"] = "#FFFF00", ["Overlay"] = "#CC000000", ["Shadow"] = "#00000000",
        };
        var dictionary = new ResourceDictionary();
        foreach (var (key, value) in colors) dictionary[key] = Color.Parse(value);
        Resources.ThemeDictionaries[HighContrast] = dictionary;
    }

    /// <summary>Last-chance handler: log, save state as not clean, never lose the user's draft.</summary>
    public static void ReportFatal(Exception? ex)
    {
        try
        {
            _core?.Log.Error("fatal", ex ?? new Exception("unknown"));
            _core?.Stop(clean: false);
        }
        catch (Exception) { }
    }

    public static void ReportBackground(Exception ex)
    {
        try { _core?.Log.Error("background_error", ex); } catch (Exception) { }
    }

    public static void Post(Action action) => Dispatcher.UIThread.Post(() =>
    {
        try { action(); }
        catch (Exception ex) { ReportBackground(ex); }
    });
}
