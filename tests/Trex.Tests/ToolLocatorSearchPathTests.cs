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
        // The install folder is the platform's own: "~/.local/bin" on Unix, "%APPDATA%\\npm" on Windows. Both are written as patterns in
        // ToolLocator's table, so the test asks the product where it looks instead of guessing a path the other platform does not have.
        var windows = OperatingSystem.IsWindows();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = windows
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm")
            : Path.Combine(home, ".local", "bin");
        Directory.CreateDirectory(folder);
        var name = windows ? "opencode" : "trex-path-probe-" + Guid.NewGuid().ToString("N")[..8];
        var file = Path.Combine(folder, windows ? name + ".cmd" : name);
        // A tool already installed under that name is the person's, not the test's: put it back exactly as it was.
        var existed = File.Exists(file);
        var before = existed ? File.ReadAllBytes(file) : null;
        File.WriteAllText(file, windows ? "@echo off\r\nexit /b 0\r\n" : "#!/bin/sh\nexit 0\n");
        if (!windows) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", windows ? Environment.SystemDirectory : "/usr/bin:/bin");
            var platform = PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-path-probe-" + Guid.NewGuid().ToString("N")));
            var found = ToolLocator.Locate(platform, name, [name]);
            // A machine that has the real tool installed elsewhere (OpenCode under nvm, for example) finds that one first, and should:
            // the command the user runs wins. Then the install folder must still be among the places T-Rex looks.
            Assert.NotNull(found);
            if (!string.Equals(found, file, StringComparison.OrdinalIgnoreCase))
                Assert.Contains(file, platform.KnownToolLocations(name).SelectMany(ToolLocator.Expand), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            if (before is null) File.Delete(file);
            else File.WriteAllBytes(file, before);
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
