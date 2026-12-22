using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Frames of the agents' circles and cards on both sides and of Spino's folders, for a person to look at. Skipped unless
/// TREX_ORB_FRAMES_OUT is set.
/// </summary>
public sealed class AgentOrbFrames
{
    [AvaloniaFact]
    public void Render_the_circles_the_cards_and_the_folders()
    {
        var output = Environment.GetEnvironmentVariable("TREX_ORB_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var root = Path.Combine(Path.GetTempPath(), "trex-orb-frames-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.SpinoEnabled = false;
        core.Settings.EnabledAgents = ["opencode", "codex", "claude-code"];
        core.Settings.SpinoBrain = "agent:claude-code|";
        SpinoProviders.SaveKey(core.Platform, "groq", "gsk_frames");
        core.Settings.SpinoBackupBrain = "api:groq|openai/gpt-oss-120b";
        SpinoUsage.Add("openai/gpt-oss-120b", 18_400, 950);
        var data = new SpinoData(Path.Combine(root, "spino"));
        var chat = new SpinoChats(data.Folder).Open("20261219-120000-bbbb");
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, "قدّم على وظيفة"));
        chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, "فتحت الموقع.", new SpinoTimings(310, 700, 520, 2900, "groq"), ["open_url"]));
        core.Settings.SpinoChat = "20261219-120000-bbbb";
        var folders = new SpinoProjects(data.Folder);
        folders.Create("Applications");
        folders.Move("20260101-000000-abcd", "Applications");
        folders.Create("شغل الكلية");
        folders.Move("20261219-120000-bbbb", "شغل الكلية");
        File.WriteAllText(Path.Combine(root, "cv 2026.docx"), "x");
        folders.AddReference("شغل الكلية", Path.Combine(root, "cv 2026.docx"));
        folders.AddReference("شغل الكلية", root);
        var workspace = new Workspace(core, null);
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            foreach (var shot in new[] { "trex-card", "spino-card", "spino-backup", "spino-usage", "spino-settings", "spino-chip", "spino-folder-menu", "spino-picker" })
            {
                Application.Current.RequestedThemeVariant = theme;
                var main = new MainWindow(workspace) { Width = 1200, Height = 760 };
                var page = main.Page<SpinoPage>("spino");
                page.UseData(data);
                main.Show();
                if (shot == "trex-card") main.Navigate("home"); else main.ShowFace(true);
                Settle(main);
                var orbs = main.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("agent-orb") && button.IsEffectivelyVisible).ToList();
                Button Named(string name) => main.GetVisualDescendants().OfType<Button>().First(button => AutomationProperties.GetName(button) == name && button.IsEffectivelyVisible);
                void OpenBox(string box)
                {
                    orbs[0].Flyout!.ShowAt(orbs[0]);
                    Settle(main);
                    var button = ((Control)((Flyout)orbs[0].Flyout!).Content!).GetLogicalDescendants().OfType<Button>().First(item => item.Name == box);
                    button.Flyout!.ShowAt(button);
                }
                switch (shot)
                {
                    case "trex-card": case "spino-card": if (orbs.Count > 0) orbs[0].Flyout!.ShowAt(orbs[0]); break;
                    case "spino-backup": if (orbs.Count > 0) OpenBox("RoleButton"); break;
                    case "spino-usage": if (orbs.Count > 0) OpenBox("UsageRing"); break;
                    case "spino-settings": if (orbs.Count > 0) OpenBox("TuneButton"); break;
                    case "spino-chip": Named("Spino model").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
                    case "spino-folder-menu": Named("Options for folder شغل الكلية").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
                    case "spino-picker": _ = page.ShowModelPickerAsync("api:groq"); break;
                }
                Settle(main);
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                Settle(main);
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(Path.Combine(output, $"{shot}-{theme.Key}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally { Application.Current.RequestedThemeVariant = original; workspace.Shutdown(); }
    }

    private static void Settle(MainWindow main)
    {
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
    }
}
