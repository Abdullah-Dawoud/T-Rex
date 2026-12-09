using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A restore point lives beside the data and cannot survive losing the computer; a backup is written where the person
/// chooses. The screen has to keep the two apart, and the copy that stays on this disk must never be called a backup.
/// </summary>
public sealed class BackupFolderTests
{
    [Fact]
    public void A_backup_written_to_a_chosen_folder_carries_the_settings_and_restore_points_are_separate()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-backup-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.CheckForUpdates = false;
        core.SaveSettings(core.Settings);
        var chosen = Path.Combine(root, "chosen");
        Directory.CreateDirectory(chosen);
        Assert.Null(core.SettingsStore.NewestRestorePoint());
        var written = core.SettingsStore.BackupTo(chosen);
        Assert.NotNull(written);
        Assert.True(Directory.Exists(written));
        Assert.Contains(Directory.GetFiles(written!, "*.json", SearchOption.AllDirectories), file => Path.GetFileName(file) == "settings.json");
        // The backup went where the person chose, not into T-Rex's own folder.
        Assert.StartsWith(chosen, written!, StringComparison.Ordinal);
        Assert.Null(core.SettingsStore.NewestRestorePoint());
        core.SettingsStore.Backup("manual");
        Assert.NotNull(core.SettingsStore.NewestRestorePoint());
    }
}
