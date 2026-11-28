namespace Trex.Desktop.Tests;

/// <summary>
/// Finds the Trex.FakeAgent test executable wherever the build put it. The tests once assumed one review-artifacts layout
/// (Trex.FakeAgent/Debug/net10.0 beside the test output), which does not exist in a normal Debug or Release build.
/// </summary>
internal static class FakeAgentLocator
{
    public static string Find()
    {
        var name = OperatingSystem.IsWindows() ? "Trex.FakeAgent.exe" : "Trex.FakeAgent";
        var legacy = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Trex.FakeAgent", "Debug", "net10.0", name));
        if (File.Exists(legacy)) return legacy;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "Trex.FakeAgent");
            if (!Directory.Exists(project)) project = Path.Combine(directory.FullName, "tests", "Trex.FakeAgent");
            if (!Directory.Exists(project)) continue;
            // Prefer the configuration this test run was built with.
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
            foreach (var candidate in new[] { configuration, configuration == "Release" ? "Debug" : "Release" })
            {
                var path = Path.Combine(project, "bin", candidate, "net10.0", name);
                if (File.Exists(path)) return path;
            }
        }
        return legacy;
    }
}
