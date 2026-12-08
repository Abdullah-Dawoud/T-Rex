using Trex.Core.Agents;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The install folders T-Rex searches are shell-style patterns ("~/.local/bin"). A tilde is a shell convention that .NET
/// does not expand in a path, so the entry only helps if it is expanded before the search. This puts a program in the
/// user's own ~/.local/bin, keeps it out of PATH, and asks detection to find it.
/// </summary>
public sealed class ToolLocatorSearchPathTests
{
    [Fact]
    public void A_program_in_the_user_bin_folder_is_found_without_being_on_PATH()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = Path.Combine(home, ".local", "bin");
        Directory.CreateDirectory(folder);
        var name = "trex-path-probe-" + Guid.NewGuid().ToString("N")[..8];
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", "/usr/bin:/bin");
            var platform = PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-path-probe-" + Guid.NewGuid().ToString("N")));
            var found = ToolLocator.Locate(platform, name, [name]);
            Assert.Equal(file, found);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            File.Delete(file);
        }
    }

    [Fact]
    public void The_user_bin_patterns_are_expanded_rather_than_passed_through()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, ".local/bin/opencode"), ToolLocator.Expand("~/.local/bin/opencode").Single());
        Assert.Equal(Path.Combine(home, "bin/tool"), ToolLocator.Expand("~/bin/tool").Single());
        Assert.Equal(Path.Combine(home, ".npm-global/bin/tool"), ToolLocator.Expand("~/.npm-global/bin/tool").Single());
    }
}
