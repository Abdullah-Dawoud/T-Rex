using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The memory page photographed whole, at the size a person runs the app, in the dark theme the app ships. This exists
/// because a tab cropped to its interesting part hides the frame it is drawn in.
/// </summary>
public sealed class MemoryPageCaptureTests
{
    [AvaloniaFact]
    public async Task The_memory_page_renders_whole_at_window_size()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-capture-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        core.Memory.Record(grant, new()
        {
            Content = "deploy.day = Friday, after the release review",
            Kind = MemoryKind.Decision, Source = new("user", "release-review", "Release review"),
        });
        core.Memory.Record(grant, new()
        {
            Content = "deploy.day = Monday morning",
            Kind = MemoryKind.Decision, Source = new("user", "monday-review", "Monday review"),
        });
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        var previousTheme = Application.Current!.RequestedThemeVariant;
        var previousScale = Application.Current.RequestedThemeVariant;
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        main.Width = 1440;
        main.Height = 900;
        var output = Path.Combine(Path.GetTempPath(), "trex-memory-capture-frames");
        Directory.CreateDirectory(output);
        try
        {
            main.Show();
            main.Navigate("memory");
            // The list is filled by a background load; a frame taken before it lands photographs an empty page.
            for (var attempt = 0; attempt < 60; attempt++)
            {
                main.UpdateLayout();
                if (main.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Project overview")) break;
                await Task.Delay(50);
            }
            main.UpdateLayout();
            // The tab a person reads has to say that two saved records disagree, not only the tab that lists sources.
            var facts = main.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToArray();
            Assert.Contains(facts, text => text == "Contradicts another saved record");
            // The other record is readable without leaving the tab: the badge carries it as a tooltip.
            Assert.Contains(main.GetVisualDescendants().OfType<Border>()
                .Select(border => ToolTip.GetTip(border) as string ?? "")
                .Where(tip => tip.StartsWith("Also saved: ", StringComparison.Ordinal))
                .Select(tip => tip), tip => tip.Contains("Monday morning", StringComparison.Ordinal));
            Save(main, Path.Combine(output, "memory-remember.png"));
            var technical = main.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == "Sources and records");
            Assert.NotNull(technical);
            technical.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var attempt = 0; attempt < 60; attempt++)
            {
                main.UpdateLayout();
                if (main.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Attention and conflicts")) break;
                await Task.Delay(50);
            }
            main.UpdateLayout();
            Save(main, Path.Combine(output, "memory-sources.png"));
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            Application.Current.RequestedThemeVariant = previousTheme;
            _ = previousScale;
        }
    }

    private static void Save(Window window, string path)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 1200, "The frame is the whole window, not a cropped panel.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        Assert.True(File.Exists(path));
    }
}
