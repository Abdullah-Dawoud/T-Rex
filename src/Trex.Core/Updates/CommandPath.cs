namespace Trex.Core.Updates;

/// <summary>
/// Makes the "trex" and "T-Rex" commands reach the app: where the desktop app lives relative to the trex command, and the user PATH entry for a
/// release folder that was unpacked by hand (a portable install) instead of through the installer.
/// </summary>
public static class CommandPath
{
    /// <summary>The desktop app's file name on this kind of system.</summary>
    public static string DesktopName(bool windows) => windows ? "T-Rex.exe" : "T-Rex";

    /// <summary>
    /// A folder unpacked from a T-Rex release: the trex command, the desktop app and VERSION side by side. A development build output has no
    /// VERSION file and is never treated as one.
    /// </summary>
    public static bool IsReleaseFolder(string folder, bool windows) =>
        File.Exists(Path.Combine(folder, windows ? "trex.exe" : "trex"))
        && File.Exists(Path.Combine(folder, DesktopName(windows)))
        && File.Exists(Path.Combine(folder, "VERSION"));

    /// <summary>The user PATH with <paramref name="folder"/> added at the end, or null when an entry already names that folder.</summary>
    public static string? WithFolder(string? userPath, string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var parts = (userPath ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => string.Equals(Path.TrimEndingDirectorySeparator(part.Trim()), trimmed, StringComparison.OrdinalIgnoreCase))) return null;
        return string.Join(';', parts.Append(trimmed));
    }

    /// <summary>
    /// Windows only: puts a release folder on the user PATH so that a new terminal finds "trex" and "T-Rex". Setting the user variable through
    /// .NET broadcasts WM_SETTINGCHANGE, so programs started from Explorer see it. Returns true when the PATH changed.
    /// </summary>
    public static bool EnsureOnUserPath(string folder, string variable = "Path")
    {
        if (!OperatingSystem.IsWindows() || !IsReleaseFolder(folder, windows: true)) return false;
        var updated = WithFolder(Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User), folder);
        if (updated is null) return false;
        Environment.SetEnvironmentVariable(variable, updated, EnvironmentVariableTarget.User);
        return true;
    }

    /// <summary>
    /// Where "trex" finds the desktop app: beside itself first, then the folders the installers use (each identified by its install.json).
    /// Returns null when none has the app.
    /// </summary>
    public static string? FindDesktop(string commandFolder, bool windows, IEnumerable<string> installFolders)
    {
        var name = DesktopName(windows);
        var beside = Path.Combine(commandFolder, name);
        if (File.Exists(beside)) return beside;
        foreach (var folder in installFolders)
        {
            // macOS keeps install.json next to the .app bundle and the program inside it.
            var program = folder.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? Path.Combine(folder, "Contents", "MacOS", name) : Path.Combine(folder, name);
            var marker = folder.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? folder + ".install.json" : Path.Combine(folder, InstallMarker.FileName);
            if (File.Exists(program) && File.Exists(marker)) return program;
        }
        return null;
    }

    /// <summary>The installers' default folders on this computer, in the order "trex" tries them.</summary>
    public static IReadOnlyList<string> DefaultInstallFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return [Path.Combine(local, "Programs", "T-Rex")];
        }
        if (OperatingSystem.IsMacOS()) return [Path.Combine(home, "Applications", "T-Rex.app")];
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
        return [Path.Combine(data, "trex", "app")];
    }

    /// <summary>What to tell the user when the app cannot be found.</summary>
    public static string FixHint(bool windows) => windows
        ? "The T-Rex desktop app was not found next to this trex command or in the default install folder. Reinstall it with:\n  irm https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.ps1 -OutFile \"$env:TEMP\\trex-install.ps1\"; powershell -ExecutionPolicy Bypass -File \"$env:TEMP\\trex-install.ps1\"\nUse 'trex --cli' for the terminal."
        : "The T-Rex desktop app was not found next to this trex command or in the default install folder. Reinstall it with:\n  curl -fsSL https://raw.githubusercontent.com/Abdullah-Dawoud/T-rex/main/install/trex-install.sh | sh\nUse 'trex --cli' for the terminal.";
}
