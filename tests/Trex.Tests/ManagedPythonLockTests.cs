using System.Text.RegularExpressions;
using Trex.Core.Connections;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// Work order item 40: Graphify and the skill scanner were installed from a top-level version pin only, without a dependency lock, hashes or a
/// no-build restriction, and uv got the user's full environment. They now install from reviewed hash-pinned locks with source builds refused
/// (one hash-pinned exception for the scanner on Windows), and uv gets the allowlisted environment plus network settings.
/// </summary>
public sealed class ManagedPythonLockTests
{
    [Fact]
    public void Graphify_installs_from_its_lock_with_hashes_required_and_no_source_builds()
    {
        var locked = Assert.IsType<ManagedPythonLock>(ManagedPythonLock.For("graphifyy", GraphifyExtension.Version));
        Assert.Contains("graphifyy", locked.Packages);
        Assert.Contains("mcp", locked.Packages);
        Assert.Contains($"graphifyy=={GraphifyExtension.Version}", locked.Text, StringComparison.Ordinal);
        Assert.Empty(locked.SourceBuildAllowed);
        var arguments = locked.InstallArguments("lock.txt");
        Assert.Equal(["--require-hashes", "--no-deps", "-r", "lock.txt", "--no-build"], arguments);
        EveryPackageHasAHash(locked.Text);
    }

    [Fact]
    public void The_skill_scanner_installs_from_its_lock_and_only_the_listed_package_may_be_built_from_source()
    {
        var locked = Assert.IsType<ManagedPythonLock>(ManagedPythonLock.For("cisco-ai-skill-scanner", CiscoSkillScanner.Version));
        Assert.Equal(["win-unicode-console"], locked.SourceBuildAllowed);
        var arguments = locked.InstallArguments("lock.txt");
        Assert.Equal(["--require-hashes", "--no-deps", "-r", "lock.txt"], arguments.Take(4));
        Assert.DoesNotContain("--no-build", arguments);
        var wheelsOnly = arguments.Select((value, index) => (value, index)).Where(item => item.value == "--only-binary").Select(item => arguments[item.index + 1]).ToList();
        Assert.Equal(locked.Packages.Count - 1, wheelsOnly.Count);
        Assert.DoesNotContain("win-unicode-console", wheelsOnly);
        Assert.Contains("cisco-ai-skill-scanner", wheelsOnly);
        EveryPackageHasAHash(locked.Text);
    }

    [Fact]
    public void A_package_without_a_reviewed_lock_has_none()
    {
        Assert.Null(ManagedPythonLock.For("graphifyy", "0.0.1"));
        Assert.Null(ManagedPythonLock.For("some-catalog-server", "1.0.0"));
    }

    [Fact]
    public void Uv_gets_no_unrelated_variables()
    {
        using var sandbox = new Sandbox();
        var unrelated = "TREX_ITEM40_UNRELATED_" + Guid.NewGuid().ToString("N")[..8];
        Environment.SetEnvironmentVariable(unrelated, "placeholder-value");
        try
        {
            var environment = ManagedPythonLock.InstallEnvironment(sandbox.Platform);
            Assert.False(environment.ContainsKey(unrelated));
            Assert.True(environment.ContainsKey(OperatingSystem.IsWindows() ? "Path" : "PATH") || environment.ContainsKey("PATH"));
            Assert.DoesNotContain(environment.Keys, key => key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) || key.Contains("API_KEY", StringComparison.OrdinalIgnoreCase));
        }
        finally { Environment.SetEnvironmentVariable(unrelated, null); }
    }

    private static void EveryPackageHasAHash(string text)
    {
        var blocks = Regex.Split(text, @"(?m)^(?=[A-Za-z0-9])").Where(block => Regex.IsMatch(block, @"^[A-Za-z0-9][A-Za-z0-9._-]*==")).ToList();
        Assert.NotEmpty(blocks);
        Assert.All(blocks, block => Assert.Matches(@"--hash=sha256:[0-9a-f]{64}", block));
    }
}
