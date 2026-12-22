using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Trex.Core;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// "أصوات أحلى": paid voices for Spino. The free voice stays the default; the person can add keys for ElevenLabs, OpenAI, Azure,
/// Google, Deepgram, Cartesia or any OpenAI-compatible service, several of each, turn each on or off, pick a voice for each, choose
/// which one speaks, put them in order and let Spino move to the next when one runs out. Keys go straight to Windows' protected
/// store; the settings file keeps only the service, label and voice.
/// </summary>
public sealed partial class SpinoPage
{
    private string _newSpeakerKind = "elevenlabs";

    internal Control SpeakersSection(TrexCore core)
    {
        var settings = core.Settings;
        void Save() { core.SaveSettings(settings); SpinoHost.ApplySettings(); }
        var section = Kit.Column(8);
        section.Children.Add(Kit.SectionHeader("Better voices (optional)",
            "The free voice always works. With a key from ElevenLabs, OpenAI or another service, add it here and Spino speaks with it. You can add several keys, even from the same company."));

        // Which voice speaks: the free one or one of the added ones.
        var group = "spino-active-voice";
        var free = new RadioButton { GroupName = group, IsChecked = settings.SpinoSpeakerActive.Length == 0, Content = Kit.Column(2,
            Kit.Text("Free voice", "body"), Kit.Text("From Windows and Edge, no key.", "small")) };
        AutomationProperties.SetName(free, "Use the free voice");
        free.IsCheckedChanged += (_, _) => { if (free.IsChecked == true && settings.SpinoSpeakerActive.Length > 0) { settings.SpinoSpeakerActive = ""; Save(); } };
        var list = Kit.Column(6, free);

        for (var index = 0; index < settings.SpinoSpeakers.Count; index++)
        {
            var speaker = settings.SpinoSpeakers[index];
            var kind = SpinoSpeakers.Kind(speaker.Kind);
            var hasKey = Speakers(core).Key(speaker) is not null;
            var title = speaker.Label.Length > 0 ? speaker.Label : kind?.Name ?? speaker.Kind;
            var detail = (kind?.Name ?? speaker.Kind) + " · " + (speaker.Voice.Length > 0 ? speaker.Voice : "Default voice") + (hasKey ? "" : " · no key");
            var pick = new RadioButton
            {
                GroupName = group, IsChecked = settings.SpinoSpeakerActive == speaker.Id, IsEnabled = speaker.Enabled && hasKey,
                Content = Kit.Column(2, Kit.Text(title, "body"), Kit.Text(detail, "small")),
            };
            AutomationProperties.SetName(pick, "Speak with " + title);
            pick.IsCheckedChanged += (_, _) => { if (pick.IsChecked == true && settings.SpinoSpeakerActive != speaker.Id) { settings.SpinoSpeakerActive = speaker.Id; Save(); } };
            var on = Kit.Toggle("Use " + title, speaker.Enabled, enabled =>
            {
                speaker.Enabled = enabled;
                if (!enabled && settings.SpinoSpeakerActive == speaker.Id)
                    settings.SpinoSpeakerActive = settings.SpinoSpeakers.FirstOrDefault(s => s.Enabled && s.Id != speaker.Id && Speakers(core).Key(s) is not null)?.Id ?? "";
                Save();
                RefreshSettings();
            });
            ToolTip.SetTip(on, speaker.Enabled ? "On" : "Off");
            var test = Kit.IconButton(Icons.Play, "Try " + title, () => _ = TrySpeakerAsync(core, speaker));
            ToolTip.SetTip(test, "Listen");
            var position = index;
            var up = Kit.IconButton(Icons.ChevronUp, "Move " + title + " up", () => { Move(settings, position, -1); Save(); RefreshSettings(); });
            ToolTip.SetTip(up, "Move up (tried first)");
            up.IsEnabled = index > 0;
            var remove = ConfirmButton("Delete", "Remove " + title, () =>
            {
                Speakers(core).Forget(speaker);
                settings.SpinoSpeakers.Remove(speaker);
                if (settings.SpinoSpeakerActive == speaker.Id) settings.SpinoSpeakerActive = "";
                Save();
                RefreshSettings();
            });
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(pick);
            var actions = Kit.Row(4, on, test, up, remove);
            actions.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            list.Children.Add(Kit.Divider());
            list.Children.Add(row);
        }
        section.Children.Add(Kit.Card(list));
        if (settings.SpinoSpeakers.Count > 1)
            section.Children.Add(Kit.SettingRow("If a voice fails, try the next", "If a key runs out or a service is down, Spino goes on with the next voice in the list, and finally the free voice.",
                Kit.Toggle("Voice failover", settings.SpinoSpeakerFailover, value => { settings.SpinoSpeakerFailover = value; Save(); })));
        section.Children.Add(AddSpeakerForm(core));
        return section;
    }

    private SpinoSpeakers? _speakers;
    private SpinoSpeakers Speakers(TrexCore core) => _speakers ??= new SpinoSpeakers(core.Platform);

    private static void Move(Trex.Core.Settings.TrexSettings settings, int index, int by)
    {
        var target = index + by;
        if (index < 0 || index >= settings.SpinoSpeakers.Count || target < 0 || target >= settings.SpinoSpeakers.Count) return;
        (settings.SpinoSpeakers[index], settings.SpinoSpeakers[target]) = (settings.SpinoSpeakers[target], settings.SpinoSpeakers[index]);
    }

    private Control AddSpeakerForm(TrexCore core)
    {
        var settings = core.Settings;
        var kind = SpinoSpeakers.Kind(_newSpeakerKind) ?? SpinoSpeakers.Kinds[0];
        var label = Field("A name to tell it apart (optional): ElevenLabs work", "Voice label");
        var key = new TextBox { PasswordChar = '•', PlaceholderText = "API key" };
        AutomationProperties.SetName(key, "Voice service key");
        var voice = Field(kind.DefaultVoice.Length > 0 ? "Voice: " + kind.DefaultVoice : "Voice ID", "Voice");
        var model = Field(kind.DefaultModel.Length > 0 ? "Model: " + kind.DefaultModel : "Model (optional)", "Voice model");
        var where = Field(kind.NeedsRegion ? "Region: westeurope" : "Address: https://…/v1", kind.NeedsRegion ? "Azure region" : "Service address");
        var service = Choice("Voice service", SpinoSpeakers.Kinds.Select(k => (k.Id, k.Name)).ToList(), kind.Id, value => { _newSpeakerKind = value; RefreshSettings(); });
        var add = Kit.Button("Add voice", () =>
        {
            var typed = (key.Text ?? "").Trim();
            if (typed.Length == 0) { Window.Toast("Key needed", "Enter the " + kind.Name + " key first.", ToastKind.Error); return; }
            if (kind.NeedsBaseUrl && !(where.Text ?? "").Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            { Window.Toast("Address needed", "Enter the service address, starting with https://", ToastKind.Error); return; }
            var speaker = new SpinoSpeaker
            {
                Kind = kind.Id, Label = (label.Text ?? "").Trim(), Voice = (voice.Text ?? "").Trim(), Model = (model.Text ?? "").Trim(),
                Where = (where.Text ?? "").Trim(), Enabled = true,
            };
            if (!Speakers(core).SaveKey(speaker, typed)) { Window.Toast("Couldn't save the key", "Windows' secure store refused it.", ToastKind.Error); return; }
            key.Text = "";
            settings.SpinoSpeakers.Add(speaker);
            if (settings.SpinoSpeakerActive.Length == 0) settings.SpinoSpeakerActive = speaker.Id;
            core.SaveSettings(settings);
            Window.Toast("Added", kind.Name + " was added, and its key is kept safely in Windows.", ToastKind.Success);
            RefreshSettings();
        }, "primary", Icons.Plus);
        AutomationProperties.SetName(add, "Add voice");
        var get = Kit.Button("Get a key", () => { if (kind.KeyPage.Length > 0) core.Platform.OpenUrl(new Uri(kind.KeyPage)); }, "subtle", Icons.External);
        get.IsVisible = kind.KeyPage.Length > 0;
        var fields = Kit.Column(8, Kit.Text("Add a voice", "subtitle"), service, label, key, voice, Kit.Text(kind.VoiceHelp, "small"), model);
        if (kind.NeedsRegion || kind.NeedsBaseUrl) fields.Children.Add(where);
        fields.Children.Add(Kit.Row(8, add, get));
        return Kit.Card(fields);
    }

    private async Task TrySpeakerAsync(TrexCore core, SpinoSpeaker speaker)
    {
        try
        {
            var speech = await Speakers(core).SpeakWithAsync(speaker, "أهلاً، أنا Spinosaur، ممكن تناديني Spino.", true, CancellationToken.None);
            if (SpinoHost.Voice is { } voice) voice.Play(speech.Audio, speech.MimeType);
            else Dispatcher.UIThread.Post(() => Window.Toast("The voice works", $"Made in {speech.Ms}ms. Turn Spino on to hear it.", ToastKind.Success));
        }
        catch (SpinoSpeakerException ex)
        {
            Dispatcher.UIThread.Post(() => Window.Toast("The voice didn't work", ex.Message, ToastKind.Error));
        }
    }
}
