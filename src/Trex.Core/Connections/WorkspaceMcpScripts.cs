using Trex.Core.Agents;
using Trex.Core.Platform;

namespace Trex.Core.Connections;

internal static class WorkspaceMcpScripts
{
    internal static string? Find(IPlatformService platform, string runtime)
    {
        var names = runtime switch
        {
            "powershell" when OperatingSystem.IsWindows() => new[] { "powershell.exe", "pwsh.exe" },
            "powershell" => ["pwsh"],
            "node" => OperatingSystem.IsWindows() ? ["node.exe"] : ["node"],
            "python" => OperatingSystem.IsWindows() ? ["python.exe", "python3.exe"] : ["python3", "python"],
            _ => [],
        };
        if (names.Length == 0) return null;
        var path = ToolLocator.Locate(platform, runtime, names);
        if (path is null || !Path.IsPathFullyQualified(path) || !File.Exists(path)
            || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
            || OperatingSystem.IsWindows() && !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        return path;
    }

    internal static IReadOnlyList<string> Arguments(string runtime, string script, IReadOnlyList<string> arguments)
    {
        var extension = Path.GetExtension(script).ToLowerInvariant();
        return runtime switch
        {
            "powershell" when extension == ".ps1" => ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", script, .. arguments],
            "node" when extension is ".js" or ".mjs" or ".cjs" => ["--", script, .. arguments],
            "python" when extension == ".py" => ["-I", "-B", script, .. arguments],
            _ => throw new ArgumentException("Script extension does not match the selected runtime."),
        };
    }

    internal static IDictionary<string, string?> EnvironmentFor(IPlatformService platform)
    {
        var original = platform.ChildEnvironment();
        var clean = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var key in new[] { "PATH", "SystemRoot", "SystemDrive", "WINDIR", "TEMP", "TMP", "TMPDIR", "PATHEXT", "LANG", "LC_ALL" })
            if (original.TryGetValue(key, out var value)) clean[key] = value;
        return clean;
    }
}
