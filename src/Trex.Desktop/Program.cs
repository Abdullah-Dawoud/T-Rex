using Trex.Core.Platform;
using Trex.Core.Runtime;
using Avalonia;

namespace Trex.Desktop;

public static class Program
{
    public static bool SafeMode { get; private set; }
    public static bool StartMinimized { get; private set; }
    public static bool SoftwareRendering { get; private set; }
    internal static bool StartupSmokeTest { get; private set; }
    private static Mutex? _instance;
    private static bool? _restartInSafeMode;

    internal static void SetRestartMode(bool safeMode) => _restartInSafeMode = safeMode;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.FirstOrDefault() == Trex.Core.Connections.TrexControlBridge.RelayFlag)
            return Trex.Core.Connections.TrexControlBridge.RelayAsync(args).GetAwaiter().GetResult();
        if (args.FirstOrDefault() == Trex.Core.Connections.WorkspaceMcpTransport.RelayFlag)
            return Trex.Core.Connections.WorkspaceMcpTransport.RelayAsync(args).GetAwaiter().GetResult();
        StartupSmokeTest = args.Contains("--startup-smoke-test", StringComparer.Ordinal);
        if (StartupSmokeTest && string.IsNullOrWhiteSpace(PlatformFactory.ProfileHome))
        {
            Console.Error.WriteLine("A startup smoke test requires an explicit temporary T-Rex profile.");
            return 2;
        }
        // A local review executable opens its isolated profile even when launched from Explorer.
        // Explicit existing profile variables retain precedence; no machine/global setting is changed.
        var metadata = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().ToDictionary(item => item.Key, item => item.Value);
        if (metadata.GetValueOrDefault("TrexPortablePackage") == "true")
            Environment.SetEnvironmentVariable("TREX_HOME", ResolvePortableHome(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("TREX_PORTABLE_HOME")));
        else if (string.IsNullOrWhiteSpace(PlatformFactory.ProfileHome))
        {
            var review = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(item => item.Key == "TrexReviewProfile")?.Value;
            if (!string.IsNullOrWhiteSpace(review)) Environment.SetEnvironmentVariable("TREX_HOME", review);
        }
        SafeMode = args.Contains("--safe-mode", StringComparer.OrdinalIgnoreCase);
        StartMinimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        SoftwareRendering = SafeMode || args.Contains("--software-rendering", StringComparer.OrdinalIgnoreCase);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => App.ReportFatal(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { App.ReportBackground(e.Exception); e.SetObserved(); };
        var owned = false;
        try
        {
            var identity = DesktopInstance.Identity(PlatformFactory.ProfileHome);
            _instance = new Mutex(false, "Trex.Desktop." + identity);
            try { owned = _instance.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
            if (!owned)
            {
                var activated = DesktopInstance.ActivateAsync(ActivationPipe, TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                StartupLog(activated ? "activation_acknowledged" : "activation_failed", activated ? "Existing window restored" : "Existing profile did not acknowledge a usable window; retry after closing that instance.");
                return activated ? 0 : 2;
            }
            if (!StartupSmokeTest) LegacyMigrationFolder = PendingLegacyMigration();
            if (!StartupSmokeTest) EnsureCommandsOnPath();
            StartupLog("startup_begin", "Starting desktop lifetime");
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            StartupLog("startup_failed", ex.ToString());
            App.ReportFatal(ex); return 1;
        }
        finally
        {
            if (owned) _instance?.ReleaseMutex();
            _instance?.Dispose(); _instance = null;
            if (owned && _restartInSafeMode is { } safeMode)
            {
                _restartInSafeMode = null;
                RestartWithMode(safeMode);
            }
        }
    }

    private static void RestartWithMode(bool safeMode)
    {
        if (Environment.ProcessPath is not { } path) return;
        var start = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        if (safeMode) start.ArgumentList.Add("--safe-mode");
        try { System.Diagnostics.Process.Start(start)?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StartupLog("restart_failed", ex.Message);
        }
    }

    /// <summary>
    /// First start after the AGEX updater installed the compatibility package into its own folder: hand over to the installer that came in
    /// that package, which moves T-Rex to its own folder and starts it from there. Once per version; a failed move is reported on the next start.
    /// </summary>
    /// <summary>
    /// A release folder unpacked by hand (not through the installer) still gets the trex and T-Rex commands: its folder goes on the user PATH.
    /// Runs in the background and never blocks the start; a development build has no VERSION file and is left alone.
    /// </summary>
    private static void EnsureCommandsOnPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (Trex.Core.Updates.CommandPath.EnsureOnUserPath(AppContext.BaseDirectory))
                    StartupLog("command_path_added", "Added " + AppContext.BaseDirectory + " to the user PATH for the trex and T-Rex commands.");
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                StartupLog("command_path_failed", ex.Message);
            }
        });
    }

    /// <summary>
    /// The AGEX installation to move, when this copy was installed by the AGEX installer. Detected at start-up and moved only after the user
    /// confirms it in the window: the installer script inside that folder is not covered by a signature T-Rex can check, so start-up never runs it
    /// on its own.
    /// </summary>
    internal static string? LegacyMigrationFolder { get; set; }

    private static string? PendingLegacyMigration()
    {
        try
        {
            var platform = PlatformFactory.Create();
            var folder = Trex.Core.Updates.UpdateService.InstallFolder(platform.Os, AppContext.BaseDirectory);
            return Trex.Core.Updates.UpdateService.NeedsLegacyMigration(platform.Os, folder, platform.Paths) ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            StartupLog("legacy_migration_failed", ex.Message);
            return null;
        }
    }

    /// <summary>Starts the move the user confirmed. The installer waits for this process to exit and then starts T-Rex from its own folder.</summary>
    internal static bool StartLegacyMigration(string legacyFolder)
    {
        try
        {
            var platform = PlatformFactory.Create();
            var launch = new Trex.Core.Updates.UpdateService(platform, releaseUpdatesEnabled: false).StartLegacyMigration(legacyFolder, confirmed: true);
            StartupLog("legacy_migration_started", "Moving the AGEX installation to the T-Rex folder; log: " + launch.LogPath, platform.Paths);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            StartupLog("legacy_migration_failed", ex.Message);
            return false;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
            .With(new MacOSPlatformOptions { ShowInDock = true }).LogToTrace();
        if (SoftwareRendering && OperatingSystem.IsWindows()) builder.With(new Win32PlatformOptions
        {
            RenderingMode = [Win32RenderingMode.Software],
            CompositionMode = [Win32CompositionMode.RedirectionSurface],
        });
        return builder;
    }

    public static string ActivationPipe => "trex-desktop-" + DesktopInstance.Identity(PlatformFactory.ProfileHome);

    public static string ResolvePortableHome(string executableDirectory, string? explicitHome)
    {
        if (!string.IsNullOrWhiteSpace(explicitHome)) return Path.GetFullPath(explicitHome);
        var directory = Path.GetFullPath(executableDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.Combine(Directory.GetParent(directory)?.FullName ?? directory, "T-Rex Data");
    }

    public static void StartupLog(string state, string detail, AppPaths? profilePaths = null)
    {
        try
        {
            var paths = profilePaths ?? PlatformFactory.ResolvePaths(PlatformFactory.ProfileHome);
            Directory.CreateDirectory(paths.LogsRoot);
            // This file is the one users are asked to attach to a report: tokens and the home and project paths (with the account name in them) both go.
            var line = System.Text.Json.JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, pid = Environment.ProcessId, state, detail = Redactor.ForSharing(detail) });
            File.AppendAllText(Path.Combine(paths.LogsRoot, "desktop-lifecycle.jsonl"), line + Environment.NewLine);
        }
        catch (Exception) { /* Startup logging must not create another fatal error. */ }
    }
}
