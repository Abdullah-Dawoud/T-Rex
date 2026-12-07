using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Trex.Desktop.Ui;

/// <summary>
/// Whether the app may animate. Motion is on unless the operating system asks for reduced motion: on Windows the client-area
/// animation setting, on macOS the Accessibility "Reduce motion" setting, on Linux the desktop's "enable animations" setting
/// (GNOME and desktops that share its settings). The platform question (which setting to read) is separate from the answer.
/// </summary>
internal static class MotionPreference
{
    private static readonly Lazy<bool> UnixEnabled = new(ReadUnix);

    /// <summary>True when animations may run. Windows is read live; macOS and Linux are read once, on first use.</summary>
    public static bool Enabled
    {
        get
        {
            if (OperatingSystem.IsWindows()) return WindowsAnimationsOn() == true;
            return UnixEnabled.Value;
        }
    }

    /// <summary>
    /// The decision from what each platform reported. On Windows motion needs the setting to say "on", as before. On macOS and
    /// Linux a setting that could not be read leaves motion on, because most desktops do not publish one.
    /// </summary>
    internal static bool Decide(bool windows, bool? windowsAnimationsOn, bool mac, string? macReduceMotion, string? gnomeEnableAnimations)
    {
        if (windows) return windowsAnimationsOn == true;
        if (mac) return ParseMacReduceMotion(macReduceMotion) != true;
        return ParseGnomeEnableAnimations(gnomeEnableAnimations) != false;
    }

    /// <summary>Output of <c>defaults read com.apple.universalaccess reduceMotion</c>: "1" when reduced motion is on.</summary>
    internal static bool? ParseMacReduceMotion(string? output) => output?.Trim() switch
    {
        "1" or "true" or "YES" => true,
        "0" or "false" or "NO" => false,
        _ => null,
    };

    /// <summary>Output of <c>gsettings get org.gnome.desktop.interface enable-animations</c>: "false" when animations are off.</summary>
    internal static bool? ParseGnomeEnableAnimations(string? output) => output?.Trim() switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };

    private static bool ReadUnix() => OperatingSystem.IsMacOS()
        ? Decide(false, null, true, Read("defaults", "read", "com.apple.universalaccess", "reduceMotion"), null)
        : Decide(false, null, false, null, Read("gsettings", "get", "org.gnome.desktop.interface", "enable-animations"));

    /// <summary>Runs a short settings query once. Any failure (the tool is missing, slow or denied) means "not known".</summary>
    private static string? Read(string program, params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(2000)) { try { process.Kill(true); } catch (InvalidOperationException) { } return null; }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException) { return null; }
    }

    private static bool? WindowsAnimationsOn() => SystemParametersInfoW(0x1042, 0, out var enabled, 0) ? enabled != 0 : null;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, out int value, uint flags);
}
