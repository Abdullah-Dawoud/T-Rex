using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexCompletionNotificationTests
{
    [Theory]
    [InlineData(SessionStatus.Running, null)]
    [InlineData(SessionStatus.WaitingForInput, null)]
    [InlineData(SessionStatus.Cancelled, null)]
    [InlineData(SessionStatus.Complete, false)]
    [InlineData(SessionStatus.CompleteWithFallback, false)]
    [InlineData(SessionStatus.Unverified, true)]
    [InlineData(SessionStatus.StartFailed, true)]
    [InlineData(SessionStatus.Partial, true)]
    [InlineData(SessionStatus.OutputReadyReviewIncomplete, true)]
    public void Only_a_fresh_terminal_outcome_classifies_for_notifications(SessionStatus status, bool? needsAttention)
    {
        var outcome = new Outcome();
        var session = new Session { Outcome = outcome, Status = status, CompletedAt = DateTimeOffset.UtcNow };
        Assert.Equal(needsAttention, CompletionChime.NeedsAttention(session, new Outcome()));
        Assert.Null(CompletionChime.NeedsAttention(session, outcome));
        session.CompletedAt = null;
        Assert.Null(CompletionChime.NeedsAttention(session, null));
    }

    [Fact]
    public void Sound_preferences_round_trip_and_invalid_volume_is_clamped()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-chime-" + Guid.NewGuid().ToString("N"));
        var paths = PlatformFactory.ResolvePaths(root);
        try
        {
            var store = new SettingsStore(paths);
            var settings = store.Load();
            settings.Notifications.SoundEnabled = false;
            settings.Notifications.CompletionSound = "bell";
            settings.Notifications.SoundVolume = 160;
            settings.Notifications.SoundOnFailure = true;
            store.Save(settings);

            var restored = new SettingsStore(paths).Load().Notifications;
            Assert.False(restored.SoundEnabled);
            Assert.Equal("bell", restored.CompletionSound);
            Assert.Equal(100, restored.SoundVolume);
            Assert.True(restored.SoundOnFailure);
        }
        finally
        {
            if (File.Exists(paths.Settings)) File.Delete(paths.Settings);
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
    }

    [Fact]
    public void Bundled_tones_are_distinct_and_zero_volume_is_silent()
    {
        var muted = CompletionChime.Wave("chime", 0, false);
        Assert.All(muted.Skip(44), sample => Assert.Equal((byte)0, sample));
        var positive = CompletionChime.Wave("chime", 35, false);
        Assert.Contains(positive.Skip(44), sample => sample != 0);
        Assert.False(positive.SequenceEqual(CompletionChime.Wave("bell", 35, false)));
        Assert.False(positive.SequenceEqual(CompletionChime.Wave("chime", 35, true)));
    }

    [AvaloniaFact]
    public void Settings_controls_save_notification_choices_and_show_build_capability()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-notifications-ui-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root), releaseUpdatesEnabled: false);
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core);
        var window = new MainWindow(workspace) { Width = 1280, Height = 850 };
        try
        {
            window.Navigate("settings");
            var settings = window.Page<SettingsPage>("settings");
            settings.ShowSection("notifications");
            window.Show();
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToArray();
            var master = Assert.Single(controls.OfType<ToggleSwitch>(), control => AutomationProperties.GetName(control) == "Allow notifications");
            var completion = Assert.Single(controls.OfType<ToggleSwitch>(), control => AutomationProperties.GetName(control) == "Request completed");
            var sound = Assert.Single(controls.OfType<ToggleSwitch>(), control => AutomationProperties.GetName(control) == "Completion sound");
            master.IsChecked = false;
            Assert.False(completion.IsEnabled);
            Assert.False(sound.IsEnabled);
            Assert.False(core.SettingsStore.Load().Notifications.Enabled);

            master.IsChecked = true;
            Assert.True(completion.IsEnabled);
            if (CompletionChime.IsAvailable)
            {
                var tone = Assert.Single(controls.OfType<ComboBox>(), control => AutomationProperties.GetName(control) == "Sound");
                var volume = Assert.Single(controls.OfType<Slider>(), control => AutomationProperties.GetName(control) == "Completion sound volume");
                tone.SelectedIndex = 1;
                volume.Value = 68;
                var restored = new SettingsStore(core.Platform.Paths).Load().Notifications;
                Assert.Equal("bell", restored.CompletionSound);
                Assert.Equal(68, restored.SoundVolume);
            }

            settings.ShowSection("updates");
            window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                control => control.Text?.Contains("Release updates are disabled", StringComparison.Ordinal) == true);
        }
        finally
        {
            window.Close();
            workspace.Shutdown();
        }
    }
}
