using System.Diagnostics;
using System.IO.Compression;

namespace Trex.Tests;

/// <summary>
/// Work order item 3: a signed release must prove that its executables carry a real publisher signature, and say who signed them.
/// tools/Test-PackageSignature.ps1 does the Windows check here; the macOS branch needs codesign, spctl and stapler and runs only on
/// the macOS build runner, so the workflow wiring is checked as text.
/// </summary>
public sealed class ReleasePublisherSignatureTests
{
    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }

    private static string? FindOnPath(params string[] names)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in names)
            {
                var candidate = Path.Combine(folder.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }

    private static string? PowerShell() => FindOnPath("pwsh.exe", "powershell.exe");

    /// <summary>An executable with an embedded Authenticode signature: the dotnet host that runs these tests.</summary>
    private static string? SignedExecutable()
    {
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        var candidate = string.IsNullOrEmpty(root) ? FindOnPath("dotnet.exe") : Path.Combine(root, "dotnet.exe");
        return candidate is not null && File.Exists(candidate) ? candidate : null;
    }

    public sealed class WindowsPowerShellFactAttribute : FactAttribute
    {
        public WindowsPowerShellFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "Authenticode checks run on Windows.";
            else if (PowerShell() is null) Skip = "No PowerShell on PATH.";
            else if (SignedExecutable() is null) Skip = "No signed dotnet.exe to use as a signed program.";
        }
    }

    private static (int Code, string Output) Check(string package, string report)
    {
        var start = new ProcessStartInfo(PowerShell()!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Root(), "tools", "Test-PackageSignature.ps1"), "-Package", package, "-Report", report })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("Test-PackageSignature.ps1"); }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string Package(string folder, string trexExe, string desktopExe)
    {
        var package = Path.Combine(folder, "trex-0.0.0-win-x64.zip");
        using var zip = ZipFile.Open(package, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(desktopExe, "T-Rex.exe");
        zip.CreateEntryFromFile(trexExe, "trex.exe");
        return package;
    }

    [WindowsPowerShellFact]
    public void An_unsigned_Windows_package_fails_and_writes_no_report()
    {
        var folder = Directory.CreateTempSubdirectory("trex-sig-").FullName;
        try
        {
            // A program file with no signature at all, as an unsigned development build has.
            var unsigned = Path.Combine(folder, "unsigned.exe");
            File.WriteAllBytes(unsigned, [0x4D, 0x5A, 0x90, 0x00, 0x03]);
            var report = Path.Combine(folder, "signatures", "Windows.md");
            var result = Check(Package(folder, SignedExecutable()!, unsigned), report);
            Assert.NotEqual(0, result.Code);
            Assert.Contains("T-Rex.exe in trex-0.0.0-win-x64.zip has no valid publisher signature", result.Output);
            Assert.False(File.Exists(report));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [WindowsPowerShellFact]
    public void A_signed_Windows_package_passes_and_the_report_names_the_signer_and_thumbprint()
    {
        var folder = Directory.CreateTempSubdirectory("trex-sig-").FullName;
        try
        {
            var signed = SignedExecutable()!;
            var report = Path.Combine(folder, "signatures", "Windows.md");
            var result = Check(Package(folder, signed, signed), report);
            Assert.True(result.Code == 0, result.Output);
            var line = File.ReadAllText(report);
            Assert.Contains("`trex-0.0.0-win-x64.zip`: T-Rex.exe and trex.exe are Authenticode-signed by CN=", line);
            Assert.Matches("certificate thumbprint [0-9A-F]{40}", line);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_release_workflow_verifies_publisher_signatures_and_puts_them_in_the_release_notes()
    {
        var workflow = File.ReadAllText(Path.Combine(Root(), ".github", "workflows", "release.yml")).Replace("\r\n", "\n");
        var build = workflow.IndexOf("./tools/build-release.ps1", StringComparison.Ordinal);
        var verify = workflow.IndexOf("./tools/Test-PackageSignature.ps1 -Package", StringComparison.Ordinal);
        var upload = workflow.IndexOf("name: signatures-${{ runner.os }}", StringComparison.Ordinal);
        Assert.True(build > 0 && build < verify && verify < upload);
        Assert.Contains("if: startsWith(github.ref, 'refs/tags/v') && !inputs.unsigned && runner.os != 'Linux'", workflow);

        // The smoke job no longer accepts an ad-hoc signature on a signed build.
        Assert.Contains("grep -q '^Authority=Developer ID Application' out.txt", workflow);

        // Reports are not published as files; they go into the notes before the checksums are made and signed.
        Assert.Contains("pattern: packages-*\n          path: dist", workflow);
        Assert.Contains("pattern: signatures-*\n          path: signatures", workflow);
        var notes = workflow.IndexOf("cat signatures/Windows.md signatures/macOS.md", StringComparison.Ordinal);
        var sums = workflow.IndexOf("> SHA256SUMS.txt", StringComparison.Ordinal);
        Assert.True(notes > 0 && notes < sums);
        Assert.Contains("No verified $os signature report; the release is not published.", workflow);
        Assert.Contains("gh release edit \"$RELEASE_TAG\" --notes-file dist/release-notes.md", workflow);
    }
}
