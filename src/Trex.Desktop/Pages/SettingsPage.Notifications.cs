using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class SettingsPage
{
    /// <summary>Why the sound switches below "Completion sound" cannot be changed. A switch can be on and still greyed out; the page says why.</summary>
    internal static string SoundAvailability(bool audio, bool notificationsOn, bool completionSoundOn) =>
        !audio ? "This system has no supported audio player."
        : !notificationsOn ? "Turn on notifications to hear a chime after requests."
        : !completionSoundOn ? "The two sound switches below stay greyed out while Completion sound is off. They keep their setting and apply again when you turn it on."
        : "";

    private Control Notifications()
    {
        var settings = S.Notifications;
        Action updateAvailability = () => { };
        var completion = Toggle(settings.OnComplete, value => { settings.OnComplete = value; Save(); });
        var failure = Toggle(settings.OnFailure, value => { settings.OnFailure = value; Save(); });
        var question = Toggle(settings.OnInputNeeded, value => { settings.OnInputNeeded = value; Save(); });
        var approval = Toggle(settings.OnApproval, value => { settings.OnApproval = value; Save(); });
        var sounds = Toggle(settings.SoundEnabled, value => { settings.SoundEnabled = value; Save(); updateAvailability(); });
        var failureSound = Toggle(settings.SoundOnFailure, value => { settings.SoundOnFailure = value; Save(); });
        var approvalSound = Toggle(settings.SoundOnApproval, value => { settings.SoundOnApproval = value; Save(); });
        var tone = Kit.Combo([("chime", "Soft chime"), ("bell", "Clear bell")], settings.CompletionSound,
            value => { settings.CompletionSound = value; Save(); }, 142);
        var volume = new Slider { Minimum = 0, Maximum = 100, Value = settings.SoundVolume, SmallChange = 1, LargeChange = 10, Width = 150 };
        var valueLabel = Kit.Text($"{settings.SoundVolume}%", "small");
        volume.ValueChanged += (_, _) =>
        {
            var value = (int)Math.Round(volume.Value);
            if (settings.SoundVolume == value) return;
            settings.SoundVolume = value;
            valueLabel.Text = $"{value}%";
            Save();
            updateAvailability();
        };
        var previewing = false;
        var preview = Kit.Button("Preview sound", async () =>
        {
            previewing = true;
            updateAvailability();
            try
            {
                if (!await CompletionChime.PlayAsync(settings.CompletionSound, settings.SoundVolume))
                    Window.Toast("Sound could not play", "Check your system audio output and try again.", ToastKind.Error);
            }
            finally { previewing = false; updateAvailability(); }
        }, "subtle", Icons.Play);
        var availability = Kit.Text("", "small");
        var master = Toggle(settings.Enabled, value => { settings.Enabled = value; Save(); updateAvailability(); });
        var audio = CompletionChime.IsAvailable;
        updateAvailability = ApplyAvailability;
        ApplyAvailability();

        var soundRow = Kit.SettingRow("Completion sound", "Play once when a request finishes, including when T-Rex is in the foreground.", sounds);
        var volumeRow = Kit.SettingRow("Volume", "Set to 0% to mute the chime.", Kit.Row(8, volume, valueLabel));
        AutomationProperties.SetName(volume, "Completion sound volume");

        return Kit.Column(6,
            Kit.SectionHeader("Notifications & Sounds"),
            Kit.SettingRow("Allow notifications", "Controls visual notifications and completion sounds.", master),
            Kit.SectionHeader("Visual notifications", OperatingSystem.IsWindows()
                ? "In the background, T-Rex flashes the taskbar button and shows the message in the window."
                : "In the background, T-Rex uses your system notifications when available."),
            Kit.SettingRow("Request completed", $"Show for requests lasting at least {settings.MinimumSeconds} seconds.", completion),
            Kit.SettingRow("Request needs attention", "Includes runs that failed, runs that only partly finished, and runs that ended before their check ran.", failure),
            Kit.SettingRow("Agent needs your answer", null, question),
            Kit.SettingRow("Approval needed", null, approval),
            Kit.SectionHeader("Sounds"),
            soundRow,
            availability,
            Kit.SettingRow("Sound", "Choose from the built-in chimes.", tone),
            volumeRow,
            Kit.SettingRow("Sound when a request needs attention", "Use a falling tone for results that need attention.", failureSound),
            Kit.SettingRow("Sound when approval is needed", "Play once for each new approval. Uses the volume above.", approvalSound),
            preview);

        void ApplyAvailability()
        {
            completion.IsEnabled = failure.IsEnabled = question.IsEnabled = approval.IsEnabled = settings.Enabled;
            sounds.IsEnabled = settings.Enabled && audio;
            failureSound.IsEnabled = sounds.IsEnabled && settings.SoundEnabled;
            approvalSound.IsEnabled = sounds.IsEnabled && settings.SoundEnabled;
            tone.IsEnabled = volume.IsEnabled = audio;
            preview.IsEnabled = audio && !previewing && settings.SoundVolume > 0;
            availability.Text = SoundAvailability(audio, settings.Enabled, settings.SoundEnabled);
            availability.IsVisible = availability.Text.Length > 0;
        }
    }
}
