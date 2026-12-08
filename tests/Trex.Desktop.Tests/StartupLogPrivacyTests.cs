using Xunit;

using Trex.Core.Platform;

namespace Trex.Desktop.Tests;

/// <summary>
/// desktop-lifecycle.jsonl is the file users are asked to attach to a report, so the home folder and the account name inside it never land there.
/// </summary>
public sealed class StartupLogPrivacyTests
{
    [Fact]
    public void The_lifecycle_log_holds_no_home_folder_or_account_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-startup-log-" + Guid.NewGuid().ToString("N")[..8]);
        var paths = new AppPaths(Path.Combine(root, "data"), Path.Combine(root, "logs"), Path.Combine(root, "cache"));
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Trex.Desktop.Program.StartupLog("test", $"failed while opening {Path.Combine(home, "work", "project")}", paths);
            var line = File.ReadAllText(Path.Combine(paths.LogsRoot, "desktop-lifecycle.jsonl"));
            Assert.Contains("failed while opening", line);
            if (home.Length > 1) Assert.DoesNotContain(home, line);
            var account = Environment.UserName;
            if (account.Length > 2) Assert.DoesNotContain(account, line);
        }
        finally { try { Directory.Delete(root, recursive: true); } catch (IOException) { } }
    }
}
