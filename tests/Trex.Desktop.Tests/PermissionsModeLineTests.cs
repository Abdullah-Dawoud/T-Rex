using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The mode a person is in was the faintest thing on the Permissions line: "Project Write" drew at 1.44:1 inside a grey capsule while the inactive
/// "Read Only" drew at 6.91:1, and only the inactive one answered the pointer. Measured here from the rendered pixels, not from the stylesheet.
/// </summary>
public sealed class PermissionsModeLineTests
{
    [AvaloniaFact]
    public void The_mode_the_person_is_in_is_the_most_legible_thing_on_the_line()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-mode-line-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, project);
        var previous = Application.Current!.RequestedThemeVariant;
        Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
        core.Settings.Permissions.WriteProject = true;
        workspace.SetProjectWriteAccess(true);
        var window = new Window { Width = 900, Height = 800, Content = new ScrollViewer { Content = PermissionsView.Build(workspace) } };
        window.Bind(Window.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceBrush"));
        try
        {
            window.Show();
            for (var pass = 0; pass < 4; pass++) { window.UpdateLayout(); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
            var readOnly = window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Read Only");
            // The mode in force is a chip. If a build draws it as a button instead, the test measures that button, so the old shape is measurable too.
            Control? chip = window.GetVisualDescendants().OfType<Border>().SingleOrDefault(border => AutomationProperties.GetName(border) == "Project Write");
            Control projectWrite = chip ?? window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Project Write");
            Assert.True(readOnly.IsEnabled);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var inactive = VisualAssert.Contrast(frame, window, readOnly);
            var inactiveColours = VisualAssert.LastDark + "/" + VisualAssert.LastLight;
            var active = VisualAssert.Contrast(frame, window, projectWrite);
            var activeColours = VisualAssert.LastDark + "/" + VisualAssert.LastLight;
            Assert.True(active >= 4.5, $"the mode in force draws at {active:0.00}:1 ({activeColours}), below the 4.5:1 floor for normal text");
            // Nothing to press: the mode in force is not a button at all, so it cannot answer the pointer or look pressable.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Project Write");
            Assert.True(active > inactive, $"the mode in force ({active:0.00}:1, {activeColours}) is not the most legible thing on the line; the mode you are not in draws at {inactive:0.00}:1 ({inactiveColours})");
        }
        finally
        {
            Application.Current.RequestedThemeVariant = previous;
            window.Close(); workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Button Mode(Window window, string name) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == name);

}
