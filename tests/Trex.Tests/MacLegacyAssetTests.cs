using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace Trex.Tests;

/// <summary>
/// Work order item 5: the macOS legacy asset (agex-&lt;version&gt;-osx-*.zip) was a byte copy of the T-Rex zip, which the AGEX installer
/// cannot install (it expects AGEX.app). tools/release-names.sh no longer makes it and fails a release that carries one, while the
/// Windows and Linux compatibility packages stay required.
/// </summary>
public sealed class MacLegacyAssetTests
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

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }

    private static string Extension(string runtime) => runtime.StartsWith("linux", StringComparison.Ordinal) ? "tar.gz" : "zip";

    private static void Zip(string path, IEnumerable<string> entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries) using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write("x");
    }

    private static void TarGz(string path, IEnumerable<string> entries)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var entry in entries) tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entry) { DataStream = new MemoryStream([120]) });
    }

    /// <summary>A dist folder with every T-Rex archive and a complete compatibility package for each Windows and Linux runtime.</summary>
    private static string Dist()
    {
        var dist = Directory.CreateTempSubdirectory("trex-legacy-").FullName;
        foreach (var runtime in Runtimes)
        {
            var ext = Extension(runtime);
            File.WriteAllText(Path.Combine(dist, $"trex-{Version}-{runtime}.{ext}"), runtime);
            var legacy = Path.Combine(dist, $"agex-{Version}-{runtime}.{ext}");
            if (runtime.StartsWith("win", StringComparison.Ordinal))
                Zip(legacy, ["agex.exe", "AgexDesktop.exe", "trex.exe", "T-Rex.exe", "VERSION", "install/trex-install.ps1"]);
            else if (runtime.StartsWith("linux", StringComparison.Ordinal))
                TarGz(legacy, ["agex/agex", "agex/AgexDesktop", "agex/trex", "agex/T-Rex", "agex/VERSION", "agex/install/trex-install.sh"]);
        }
        File.WriteAllText(Path.Combine(dist, "T-Rex-Setup.exe"), "setup");
        return dist;
    }

    private static (int Code, string Output) Names(string mode, string dist)
    {
        var start = new ProcessStartInfo(Shell()!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(Root(), "tools", "release-names.sh").Replace('\\', '/'));
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(Version);
        start.ArgumentList.Add(dist.Replace('\\', '/'));
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("release-names.sh"); }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    [ShellFact]
    public void The_bridge_publishes_no_macOS_legacy_name_and_the_release_passes_the_check()
    {
        var dist = Dist();
        try
        {
            var bridge = Names("bridge", dist);
            Assert.True(bridge.Code == 0, bridge.Output);
            Assert.False(File.Exists(Path.Combine(dist, $"agex-{Version}-osx-arm64.zip")));
            Assert.False(File.Exists(Path.Combine(dist, $"agex-{Version}-osx-x64.zip")));

            var check = Names("check", dist);
            Assert.True(check.Code == 0, check.Output);
            // Six T-Rex archives and four compatibility packages.
            Assert.Contains("All 10 expected release archives are present.", check.Output);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }

    [ShellFact]
    public void A_release_that_carries_a_macOS_legacy_copy_fails_the_check()
    {
        var dist = Dist();
        try
        {
            File.Copy(Path.Combine(dist, $"trex-{Version}-osx-arm64.zip"), Path.Combine(dist, $"agex-{Version}-osx-arm64.zip"));
            var check = Names("check", dist);
            Assert.NotEqual(0, check.Code);
            Assert.Contains($"Legacy asset agex-{Version}-osx-arm64.zip must not be published", check.Output);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }

    [ShellFact]
    public void A_missing_Windows_or_Linux_compatibility_package_still_stops_the_bridge()
    {
        var dist = Dist();
        try
        {
            File.Delete(Path.Combine(dist, $"agex-{Version}-linux-x64.tar.gz"));
            var bridge = Names("bridge", dist);
            Assert.NotEqual(0, bridge.Code);
            Assert.Contains("Missing compatibility package", bridge.Output);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }
}
