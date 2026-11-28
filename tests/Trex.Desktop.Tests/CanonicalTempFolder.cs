using System.Runtime.CompilerServices;

namespace Trex.Desktop.Tests;

/// <summary>
/// On macOS the default temp folder (/var/folders/...) is reached through the /var symlink to /private/var.
/// T-Rex refuses linked paths for files a user picks, so tests use the real folder as their temp root.
/// </summary>
internal static class CanonicalTempFolder
{
    [ModuleInitializer]
    internal static void Use()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = Path.GetTempPath().TrimEnd('/');
        var real = ResolveAll(temp);
        if (real.Length > 0 && real != temp) Environment.SetEnvironmentVariable("TMPDIR", real + "/");
    }

    private static string ResolveAll(string path)
    {
        var current = "/";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current).ResolveLinkTarget(true) is { } target) current = target.FullName;
        }
        return current;
    }
}
