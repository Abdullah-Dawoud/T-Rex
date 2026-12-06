using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 39: only the secret store restricted its permissions, so on a shared Unix machine sessions, the memory database and logs
/// were created with the process umask and other local accounts could read them. The data, log and cache folders are now owner-only (0700)
/// and session files, the memory database and log files are 0600. Windows inherits the profile ACL and is unchanged, so this test checks
/// modes on Unix only.
/// </summary>
public sealed class OwnerOnlyStorageTests
{
    private const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Content = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Fact]
    public void Sessions_memory_and_logs_are_readable_only_by_their_owner_on_Unix()
    {
        using var sandbox = new Sandbox();
        var core = new TrexCore(sandbox.Platform);
        core.Start();
        var paths = sandbox.Platform.Paths;

        var session = new Session { Projectless = true, Title = "Owner only", Messages = [new() { From = "User", Text = "placeholder transcript" }] };
        Assert.True(core.Sessions.Save(session));
        var memory = new MemoryStore(Path.Combine(paths.DataRoot, "memory", "memory.db"));
        memory.Project(sandbox.Project);
        core.Log.Write("owner_only_test");

        var sessionFile = Directory.EnumerateFiles(paths.Sessions, "*.json", SearchOption.AllDirectories).First();
        var logFile = Directory.EnumerateFiles(paths.LogsRoot, "*.log").First();
        Assert.True(File.Exists(memory.DatabasePath));
        if (OperatingSystem.IsWindows()) return;

        foreach (var folder in new[] { paths.DataRoot, paths.LogsRoot, paths.CacheRoot, paths.Sessions, paths.Projects })
            Assert.Equal(Folder, File.GetUnixFileMode(folder) & (Folder | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute));
        foreach (var file in new[] { sessionFile, logFile, memory.DatabasePath })
            Assert.Equal(Content, File.GetUnixFileMode(file) & (Content | UnixFileMode.GroupRead | UnixFileMode.OtherRead));
    }
}
