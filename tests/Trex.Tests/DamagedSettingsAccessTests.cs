using Trex.Core.Settings;

namespace Trex.Tests;

// Work order item 112: an access failure while handling damaged settings escaped Load and stopped T-Rex from starting.
public sealed class DamagedSettingsAccessTests
{
    [WindowsFact]
    public void Damaged_settings_that_cannot_be_kept_aside_load_defaults_and_leave_the_file_in_place()
    {
        using var sandbox = new Sandbox("damaged-no-copy");
        var path = sandbox.Platform.Paths.Settings;
        File.WriteAllText(path, "{ this is not json");
        // A folder at every name the copy could use for the next minute makes the copy fail with access denied.
        var now = DateTime.UtcNow;
        for (var second = -2; second < 60; second++)
            Directory.CreateDirectory(path + $".damaged-{now.AddSeconds(second):yyyyMMddHHmmss}");

        var store = new SettingsStore(sandbox.Platform.Paths);
        var settings = store.Load();

        Assert.NotNull(settings);
        Assert.Contains(store.LoadIssues, issue => issue.Contains("defaults for this session", StringComparison.Ordinal));
        Assert.Equal("{ this is not json", File.ReadAllText(path));
        Assert.Throws<InvalidOperationException>(() => store.Save(settings));
    }

    [WindowsFact]
    public void Damaged_settings_whose_reset_cannot_be_saved_still_load_with_a_warning()
    {
        using var sandbox = new Sandbox("damaged-no-save");
        var path = sandbox.Platform.Paths.Settings;
        File.WriteAllText(path, "{ this is not json");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var store = new SettingsStore(sandbox.Platform.Paths);
            var settings = store.Load();

            Assert.NotNull(settings);
            Assert.Contains(store.LoadIssues, issue => issue.Contains("could not be saved", StringComparison.Ordinal));
            Assert.Single(Directory.GetFiles(sandbox.Home, "settings.json.damaged-*"));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            foreach (var aside in Directory.GetFiles(sandbox.Home, "settings.json.damaged-*")) File.SetAttributes(aside, FileAttributes.Normal);
        }
    }
}
