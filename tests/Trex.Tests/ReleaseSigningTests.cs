using System.Diagnostics;

namespace Trex.Tests;

/// <summary>
/// Work order items 1 and 2: a build that was meant to be signed can never pass without the signing credentials,
/// and the release workflow hands those credentials to a version-tag build. The scripts are run for real with the
/// credential variables removed; nothing is signed and no certificate is needed.
/// </summary>
public sealed class ReleaseSigningTests
{
    private static readonly string[] CredentialVariables =
    [
        "WINDOWS_CERT_PFX_BASE64", "WINDOWS_CERT_PASSWORD", "MACOS_SIGN_IDENTITY", "APPLE_ID", "APPLE_TEAM_ID", "APPLE_APP_PASSWORD",
    ];

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    internal static string? FindOnPath(params string[] names)
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in names)
            {
                var candidate = Path.Combine(folder, name);
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }

    internal static string? PowerShell() => FindOnPath("pwsh.exe", "pwsh", "powershell.exe");

    private static string? Shell() => OperatingSystem.IsWindows() ? FindOnPath("sh.exe") : FindOnPath("sh");

    public sealed class PowerShellFactAttribute : FactAttribute
    {
        public PowerShellFactAttribute() { if (PowerShell() is null) Skip = "No PowerShell on PATH."; }
    }

    public sealed class ShellFactAttribute : FactAttribute
    {
        public ShellFactAttribute() { if (Shell() is null) Skip = "No POSIX sh on PATH."; }
    }

    private static (int Code, string Output) Run(string program, IEnumerable<string> arguments, IDictionary<string, string>? credentials = null)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var name in CredentialVariables) start.Environment.Remove(name);
        start.Environment.Remove("RUNNER_TEMP");
        foreach (var (name, value) in credentials ?? new Dictionary<string, string>()) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); throw new TimeoutException(program); }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static (int Code, string Output) SignWindows(IDictionary<string, string>? credentials = null, bool unsigned = false)
    {
        var folder = Directory.CreateTempSubdirectory("trex-sign-").FullName;
        try
        {
            var arguments = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(RepositoryRoot(), "tools", "sign-windows.ps1"), "-Folder", folder };
            if (unsigned) arguments.Add("-Unsigned");
            return Run(PowerShell()!, arguments, credentials);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static (int Code, string Output) SignMac(string mode, IDictionary<string, string>? credentials = null, bool unsigned = false)
    {
        var target = Directory.CreateTempSubdirectory("trex-sign-").FullName;
        try
        {
            var arguments = new List<string> { Path.Combine(RepositoryRoot(), "tools", "sign-macos.sh"), mode, target };
            if (unsigned) arguments.Add("--unsigned");
            return Run(Shell()!, arguments, credentials);
        }
        finally { Directory.Delete(target, recursive: true); }
    }

    [PowerShellFact]
    public void Windows_signing_without_a_certificate_fails_and_names_both_missing_variables()
    {
        var (code, output) = SignWindows();
        Assert.NotEqual(0, code);
        Assert.Contains("WINDOWS_CERT_PFX_BASE64", output);
        Assert.Contains("WINDOWS_CERT_PASSWORD", output);
    }

    [PowerShellFact]
    public void Windows_signing_with_a_certificate_but_no_password_fails_and_names_the_password()
    {
        var (code, output) = SignWindows(new Dictionary<string, string> { ["WINDOWS_CERT_PFX_BASE64"] = "AAAA" });
        Assert.NotEqual(0, code);
        Assert.Contains("WINDOWS_CERT_PASSWORD", output);
        Assert.DoesNotContain("WINDOWS_CERT_PFX_BASE64", output);
    }

    [PowerShellFact]
    public void Windows_signing_with_both_credentials_gets_past_the_credential_check()
    {
        // No real certificate: the run may still fail at signtool, but never because a credential is missing.
        var (_, output) = SignWindows(new Dictionary<string, string> { ["WINDOWS_CERT_PFX_BASE64"] = "AAAA", ["WINDOWS_CERT_PASSWORD"] = "placeholder" });
        Assert.DoesNotContain("not set", output);
    }

    [PowerShellFact]
    public void An_unsigned_windows_development_build_says_unsigned_and_succeeds()
    {
        var (code, output) = SignWindows(unsigned: true);
        Assert.Equal(0, code);
        Assert.Contains("UNSIGNED", output);
    }

    [ShellFact]
    public void Mac_app_signing_without_an_identity_fails_instead_of_signing_ad_hoc()
    {
        var (code, output) = SignMac("app");
        Assert.Equal(1, code);
        Assert.Contains("MACOS_SIGN_IDENTITY", output);
    }

    [ShellFact]
    public void Mac_app_signing_refuses_the_ad_hoc_identity_for_a_signed_build()
    {
        var (code, output) = SignMac("app", new Dictionary<string, string> { ["MACOS_SIGN_IDENTITY"] = "-" });
        Assert.Equal(1, code);
        Assert.Contains("ad-hoc", output);
    }

    [ShellFact]
    public void Mac_disk_image_without_notarization_credentials_fails_and_names_them()
    {
        var (code, output) = SignMac("dmg", new Dictionary<string, string> { ["MACOS_SIGN_IDENTITY"] = "Developer ID Application: Placeholder (TEAMID0000)" });
        Assert.Equal(1, code);
        Assert.Contains("APPLE_ID", output);
        Assert.Contains("APPLE_TEAM_ID", output);
        Assert.Contains("APPLE_APP_PASSWORD", output);
    }

    [ShellFact]
    public void An_unsigned_mac_disk_image_says_unsigned_and_succeeds()
    {
        var (code, output) = SignMac("dmg", unsigned: true);
        Assert.Equal(0, code);
        Assert.Contains("UNSIGNED", output);
    }

    private static string[] WorkflowLines() => File.ReadAllLines(Path.Combine(RepositoryRoot(), ".github", "workflows", "release.yml"));

    [Theory]
    [InlineData("WINDOWS_CERT_PFX_BASE64")]
    [InlineData("WINDOWS_CERT_PASSWORD")]
    [InlineData("MACOS_CERT_P12_BASE64")]
    [InlineData("MACOS_SIGN_IDENTITY")]
    [InlineData("APPLE_ID")]
    [InlineData("APPLE_TEAM_ID")]
    [InlineData("APPLE_APP_PASSWORD")]
    public void No_signing_secret_is_gated_on_a_dispatch_only_input(string secret)
    {
        var uses = WorkflowLines().Where(line => line.Contains("secrets." + secret, StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(uses);
        foreach (var line in uses)
        {
            Assert.DoesNotContain("inputs.publish", line);
            Assert.True(line.Contains("startsWith(github.ref, 'refs/tags/v')", StringComparison.Ordinal) || line.TrimStart().StartsWith(secret + ":", StringComparison.Ordinal),
                $"A tag push must resolve {secret}: {line.Trim()}");
        }
    }

    [Fact]
    public void A_version_tag_always_requires_signing_and_only_an_unsigned_dispatch_skips_it()
    {
        var lines = WorkflowLines();
        var require = Assert.Single(lines, line => line.TrimStart().StartsWith("REQUIRE_SIGNING:", StringComparison.Ordinal));
        Assert.Contains("startsWith(github.ref, 'refs/tags/v') && !inputs.unsigned", require);
        Assert.DoesNotContain("inputs.publish", require);
        Assert.DoesNotContain("AGEX_STABLE_RELEASE", require);
        Assert.Contains(lines, line => line.Contains("-Unsigned:$unsigned", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("throw 'A version-tag release requires Authenticode", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("throw 'A version-tag release requires Developer ID", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unsigned_dispatch_can_never_reach_the_publish_job()
    {
        var lines = WorkflowLines();
        var publish = Array.FindIndex(lines, line => line == "  publish:");
        Assert.True(publish > 0);
        var condition = lines.Skip(publish).First(line => line.TrimStart().StartsWith("if:", StringComparison.Ordinal));
        Assert.Contains("!inputs.unsigned", condition);
        Assert.Contains(lines.Skip(publish), line => line.Contains("needs: [build, smoke]", StringComparison.Ordinal));
    }

    [Fact]
    public void The_release_build_turns_a_failed_signing_script_into_a_failed_build()
    {
        var script = File.ReadAllText(Path.Combine(RepositoryRoot(), "tools", "build-release.ps1"));
        Assert.Contains("sign-windows.ps1\") -Folder $app -Unsigned:$Unsigned", script);
        Assert.Contains("throw \"Authenticode signing failed", script);
        Assert.Contains("sign-macos.sh\") app $bundle @macSignArguments", script);
        Assert.Contains("throw \"Signing failed", script);
    }
}
