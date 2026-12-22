using System.Diagnostics;
using System.Security.Cryptography;

namespace Trex.Tests;

/// <summary>tools/release-names.sh, the last check before a release is signed: every file people and the updater look for is there and listed.</summary>
public sealed class ReleaseNamesScriptTests
{
    private const string Version = "2.6.13";
    private static readonly string[] Runtimes = ["win-x64", "win-arm64", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64"];

    private static string? Shell()
    {
        var name = OperatingSystem.IsWindows() ? "sh.exe" : "sh";
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder.Trim(), name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public sealed class ShellFactAttribute : FactAttribute
    {
        public ShellFactAttribute() { if (Shell() is null) Skip = "No POSIX sh on PATH."; }
    }

    public sealed class ShellTheoryAttribute : TheoryAttribute
    {
        public ShellTheoryAttribute() { if (Shell() is null) Skip = "No POSIX sh on PATH."; }
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }

    /// <summary>A dist folder with every file a release needs and the checksum list over them.</summary>
    private static string Dist()
    {
        var dist = Directory.CreateTempSubdirectory("trex-names-").FullName;
        foreach (var runtime in Runtimes)
            File.WriteAllText(Path.Combine(dist, $"trex-{Version}-{runtime}.{(runtime.StartsWith("linux", StringComparison.Ordinal) ? "tar.gz" : "zip")}"), runtime);
        File.WriteAllText(Path.Combine(dist, "T-Rex-Setup.exe"), "setup");
        File.WriteAllLines(Path.Combine(dist, "SHA256SUMS.txt"), Directory.EnumerateFiles(dist).Order(StringComparer.Ordinal).ToList()
            .Select(file => $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()}  {Path.GetFileName(file)}"));
        return dist;
    }

    private static (int Code, string Output) Check(string dist)
    {
        var start = new ProcessStartInfo(Shell()!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(Root(), "tools", "release-names.sh").Replace('\\', '/'));
        start.ArgumentList.Add("check");
        start.ArgumentList.Add(Version);
        start.ArgumentList.Add(dist.Replace('\\', '/'));
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("release-names.sh"); }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    [ShellFact]
    public void A_complete_release_passes()
    {
        var dist = Dist();
        try
        {
            var check = Check(dist);
            Assert.True(check.Code == 0, check.Output);
            // Six archives and the Windows setup program.
            Assert.Contains("All 7 expected release files are present.", check.Output);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }

    [ShellTheory]
    [InlineData("trex-2.6.13-osx-arm64.zip")]
    [InlineData("trex-2.6.13-linux-arm64.tar.gz")]
    [InlineData("T-Rex-Setup.exe")]
    public void A_file_that_is_missing_or_not_in_the_checksum_list_stops_the_release(string name)
    {
        var dist = Dist();
        try
        {
            var sums = Path.Combine(dist, "SHA256SUMS.txt");
            var complete = File.ReadAllLines(sums);
            File.WriteAllLines(sums, complete.Where(line => !line.EndsWith("  " + name, StringComparison.Ordinal)));
            var unlisted = Check(dist);
            Assert.NotEqual(0, unlisted.Code);
            Assert.Contains("Release asset not listed in SHA256SUMS.txt: " + name, unlisted.Output);

            File.WriteAllLines(sums, complete);
            File.Delete(Path.Combine(dist, name));
            var missing = Check(dist);
            Assert.NotEqual(0, missing.Code);
            Assert.Contains("Missing release asset: " + name, missing.Output);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }
}
