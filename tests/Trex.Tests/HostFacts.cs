using System.Runtime.InteropServices;
using Trex.Core.Platform;

namespace Trex.Tests;

// Tests that need something about the host (an operating system, an architecture, an installed program or an explicit opt-in)
// are skipped through these attributes, so a run reports them as skipped instead of counting them as passed without running.

/// <summary>Runs only on Windows.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only."; }
}

/// <summary>
/// Runs only where Windows PowerShell 5.1 is present, the shell the installer scripts target.
/// An image without it skips with that reason instead of failing as if the installer were broken.
/// </summary>
public sealed class WindowsPowerShell51FactAttribute : FactAttribute
{
    public static string Path => System.IO.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public WindowsPowerShell51FactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only.";
        else if (!File.Exists(Path)) Skip = "Windows PowerShell 5.1 is not installed at " + Path + ".";
    }
}

/// <summary>Runs only on 64-bit x86 Windows.</summary>
public sealed class WindowsX64FactAttribute : FactAttribute
{
    public WindowsX64FactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only.";
        else if (RuntimeInformation.OSArchitecture != Architecture.X64) Skip = "Runs on x64 Windows only.";
    }
}

/// <summary>Runs only on Windows with PowerShell on PATH.</summary>
public sealed class WindowsPowerShellFactAttribute : FactAttribute
{
    public WindowsPowerShellFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Runs on Windows only.";
        else if (ReleaseSigningTests.PowerShell() is null) Skip = "No PowerShell on PATH.";
    }
}

/// <summary>Runs only on Linux; optionally only when curl is installed.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute(bool needsCurl = false)
    {
        if (!OperatingSystem.IsLinux()) Skip = "Runs on Linux only.";
        else if (needsCurl && !File.Exists("/usr/bin/curl") && !File.Exists("/bin/curl")) Skip = "curl is not installed.";
    }
}

/// <summary>A theory that runs only outside Windows.</summary>
public sealed class NonWindowsTheoryAttribute : TheoryAttribute
{
    public NonWindowsTheoryAttribute() { if (OperatingSystem.IsWindows()) Skip = "Runs outside Windows only."; }
}

/// <summary>Runs only when the named environment variable is "1": live, online or real-provider tests.</summary>
public sealed class OptInFactAttribute : FactAttribute
{
    public OptInFactAttribute(string variable) { if (Environment.GetEnvironmentVariable(variable) != "1") Skip = $"Set {variable}=1 to run this test."; }
}

/// <summary>Runs only when T-Rex's program lookup finds the named program on this computer.</summary>
public sealed class ToolFactAttribute : FactAttribute
{
    private static readonly Lazy<IPlatformService> Platform = new(() => PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-tool-fact-" + Environment.ProcessId)));

    public ToolFactAttribute(string program) { if (Platform.Value.FindExecutable(program) is null) Skip = $"{program} is not installed on this computer."; }
}
