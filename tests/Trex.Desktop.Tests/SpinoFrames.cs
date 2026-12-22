using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames of T-Rex's two sides (T-Rex and Spino: chat, settings, right panel), for a person to look at. Skipped unless
/// TREX_SPINO_FRAMES_OUT is set.
/// </summary>
public sealed class SpinoFrames
{
    [AvaloniaFact]
    public void Render_spino_frames()
    {
        var output = Environment.GetEnvironmentVariable("TREX_SPINO_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var root = Path.Combine(Path.GetTempPath(), "trex-spino-frames-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.SpinoEnabled = false;
        var data = new SpinoData(Path.Combine(root, "spino"));
        data.SaveContact(new SpinoContact("", "ماما", ["أم أحمد"], [], ["+201001234567"], [], ""));
        data.SaveRoutine(new SpinoRoutine("الصبح", "", ["افتح كروم", "افتح github.com", "ابعت لماما صباح الخير"]));
        data.AddTask("اشتري عيش", DateOnly.FromDateTime(DateTime.Now));
        var chats = new SpinoChats(data.Folder);
        var older = chats.Open("20261219-100000-aaaa");
        older.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "شغل روتين الصبح"));
        var chat = chats.Open("20261219-120000-bbbb");
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "افتح البينت وارسم دايرة"));
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "فتحت Paint ورسمت دايرة.", new SpinoTimings(310, -1, 420, 1900, "instant"), ["open_app", "draw_shape"]));
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "open YouTube and search for lofi"));
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "Opened YouTube and searched for lofi.", new SpinoTimings(290, 380, 520, 900, "groq"), ["open_url"]));
        File.SetLastWriteTimeUtc(chat.FilePath, DateTime.UtcNow);
        core.Settings.SpinoChat = "20261219-120000-bbbb";
        SpinoProviders.SaveKey(core.Platform, "groq", "gsk_frames");
        var workspace = new Workspace(core, null);
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            foreach (var shot in new[] { "trex", "spino-chat", "spino-settings", "spino-picker" })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = 1400, Height = 860 };
                main.Page<SpinoPage>("spino").UseData(data);
                main.Show();
                if (shot != "trex")
                {
                    main.ShowFace(true);
                    var page = main.Page<SpinoPage>("spino");
                    if (shot == "spino-settings") page.ShowSection("Settings");
                    if (shot == "spino-picker") _ = page.ShowModelPickerAsync();
                }
                else main.Navigate("home");
                for (var i = 0; i < 3; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                main.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{shot}-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = original; workspace.Shutdown(); }
    }
}
