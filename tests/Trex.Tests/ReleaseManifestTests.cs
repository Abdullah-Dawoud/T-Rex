using System.Diagnostics;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 7: the publish job made SHA256SUMS.txt with <c>sha256sum *</c> inside dist, so the manifest could
/// list itself (a hash of the empty file being written) or a stale signature, and <c>sha256sum -c</c> then failed on
/// its own manifest. The step must leave both files out, as tools/build-release.ps1 does.
/// </summary>
public sealed class ReleaseManifestTests : IDisposable
{
    private readonly string _dist = Path.Combine(Path.GetTempPath(), "trex-manifest-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dist, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void The_publish_step_and_the_local_build_both_leave_the_manifest_and_its_signature_out()
    {
        var step = ManifestStep();
        Assert.Contains("SHA256SUMS.txt|SHA256SUMS.txt.sig) ;;", step);
        Assert.DoesNotContain("sha256sum * ", step);
        var local = File.ReadAllText(Path.Combine(Root(), "tools", "build-release.ps1"));
        Assert.Contains("$_.Name -ne \"SHA256SUMS.txt\" -and $_.Name -ne \"SHA256SUMS.txt.sig\"", local);
    }

    [CoreutilsBashFact]
    public void Running_the_publish_step_twice_never_lists_the_manifest_and_the_manifest_verifies()
    {
        Directory.CreateDirectory(_dist);
        File.WriteAllText(Path.Combine(_dist, "trex-2.0.0-win-x64.zip"), "package");
        File.WriteAllText(Path.Combine(_dist, "release-notes.md"), "notes");
        File.WriteAllText(Path.Combine(_dist, "SHA256SUMS.txt.sig"), "old signature");

        for (var run = 0; run < 2; run++)
        {
            Bash(ManifestStep());
            var manifest = File.ReadAllLines(Path.Combine(_dist, "SHA256SUMS.txt"));
            Assert.Equal(["release-notes.md", "trex-2.0.0-win-x64.zip"], manifest.Select(line => line[(line.IndexOf(' ') + 2)..]).ToArray());
        }

        Bash("cd dist\nsha256sum -c SHA256SUMS.txt\n");
    }

    /// <summary>The lines of the publish step from <c>cd dist</c> to <c>cd ..</c>, without the YAML indentation.</summary>
    private static string ManifestStep()
    {
        var lines = File.ReadAllLines(Path.Combine(Root(), ".github", "workflows", "release.yml"));
        var start = Array.FindIndex(lines, line => line.Trim() == "cd dist");
        var end = Array.FindIndex(lines, start + 1, line => line.Trim() == "cd ..");
        Assert.True(start > 0 && end > start);
        var indent = lines[start].Length - lines[start].TrimStart().Length;
        return string.Join('\n', lines[start..(end + 1)].Select(line => line.Length >= indent ? line[indent..] : line.TrimStart())) + "\n";
    }

    private void Bash(string script)
    {
        var start = new ProcessStartInfo(CoreutilsBashFactAttribute.Bash!) { WorkingDirectory = Path.GetDirectoryName(_dist)!, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-ec");
        start.ArgumentList.Add(script.Replace("cd dist", "cd " + Path.GetFileName(_dist), StringComparison.Ordinal));
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000));
        Assert.True(process.ExitCode == 0, output.Result + error.Result);
    }

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }
}

/// <summary>Runs only where a bash sits next to GNU sha256sum (Linux, macOS with coreutils, Git for Windows).</summary>
public sealed class CoreutilsBashFactAttribute : FactAttribute
{
    internal static readonly string? Bash = Find();

    public CoreutilsBashFactAttribute() { if (Bash is null) Skip = "bash with sha256sum is not installed on this computer."; }

    private static string? Find()
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var bash = Path.Combine(folder, "bash" + exe);
            if (File.Exists(Path.Combine(folder, "sha256sum" + exe)) && File.Exists(bash)) return bash;
        }
        return null;
    }
}
