using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A picture of every page, for judging the design by eye instead of by code. Skipped unless TREX_DESIGN_FRAMES_OUT is set. TREX_DESIGN_PROFILE
/// may name a copied profile, so the pages show real chats; without one the pages are empty.
/// </summary>
public sealed class DesignFrames
{
    [AvaloniaFact]
    public void Render_every_page()
    {
        var output = Environment.GetEnvironmentVariable("TREX_DESIGN_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var profile = Environment.GetEnvironmentVariable("TREX_DESIGN_PROFILE") is { Length: > 0 } given
            ? given : Path.Combine(Path.GetTempPath(), "trex-design-" + Guid.NewGuid().ToString("N"));
        var pages = (Environment.GetEnvironmentVariable("TREX_DESIGN_PAGES") ?? "home,chat,projects,agents,skills,memory,connections,sessions,settings,downloads,teams,spino").Split(',');
        var themes = (Environment.GetEnvironmentVariable("TREX_DESIGN_THEMES") ?? "Dark").Split(',');
        var width = int.TryParse(Environment.GetEnvironmentVariable("TREX_DESIGN_WIDTH"), out var asked) ? asked : 1440;
        var core = new TrexCore(PlatformFactory.Create(profile));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var theme in themes)
            {
                Application.Current.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
                var main = new MainWindow(workspace) { Width = width, Height = 900 };
                main.Show();
                foreach (var page in pages)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        if (page == "chat" || page.StartsWith("panel-", StringComparison.Ordinal))
                        {
                            var pick = Environment.GetEnvironmentVariable("TREX_DESIGN_CHAT");
                            var all = core.Sessions.List();
                            var session = all.FirstOrDefault(item => pick is { Length: > 0 } && item.Id.StartsWith(pick, StringComparison.Ordinal)) ?? all.OrderByDescending(item => item.Tasks).FirstOrDefault();
                            if (session is not null && core.Sessions.Load(session.Id) is { } full) { if (Directory.Exists(full.Project)) workspace.OpenProject(full.Project); workspace.ShowSession(full); }
                            main.Navigate("home");
                            if (page != "chat") { main.SetPanelOpen(true); main.WorkspacePanel.Select(Enum.Parse<WorkspaceSurface>(page[6..], ignoreCase: true)); }
                        }
                        else if (page.StartsWith("settings-", StringComparison.Ordinal)) { main.Navigate("settings"); main.Page<SettingsPage>("settings").ShowSection(page[9..]); }
                        else if (page.StartsWith("tools-", StringComparison.Ordinal))
                        {
                            // One tab of Tools by the start of its name, as in "tools-Discover".
                            main.Navigate("connections"); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                            Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(main).OfType<Avalonia.Controls.Button>()
                                .FirstOrDefault(button => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(button).OfType<Avalonia.Controls.TextBlock>()
                                    .Any(text => text.Text?.StartsWith(page[6..], StringComparison.Ordinal) == true))
                                ?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                        }
                        else main.Navigate(page);
                        for (var pass = 0; pass < 6; pass++)
                        {
                            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                            main.UpdateLayout();
                            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                            Thread.Sleep(60);
                        }
                        // A page that takes long to show is a design fault too, so the time is written beside the pictures.
                        File.AppendAllText(Path.Combine(output, "times.txt"), $"{theme}-{page}: {clock.ElapsedMilliseconds} ms{Environment.NewLine}");
                        using var bitmap = main.CaptureRenderedFrame();
                        bitmap!.Save(Path.Combine(output, $"{theme}-{page}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or ArgumentException)
                    {
                        File.WriteAllText(Path.Combine(output, $"{theme}-{page}.txt"), ex.ToString());
                    }
                }
                main.Close();
            }
        }
        finally
        {
            Application.Current.RequestedThemeVariant = original;
            workspace.Shutdown();
        }
    }
}
