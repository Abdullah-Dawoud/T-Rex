using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using System.Xml.Linq;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexWorkspaceRefinementTests
{
    [AvaloniaTheory]
    [InlineData(300)]
    [InlineData(420)]
    [InlineData(720)]
    public void Workspace_has_direct_primary_utilities_and_specialist_overflow(double width)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-panel-refinement-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var panel = main.WorkspacePanel;
        if (panel.Parent is Border owner) owner.Child = null;
        var session = new Session { Title = "Synthetic panel review", Status = SessionStatus.Unverified, Request = "مراجعة صلاحيات الاتصال · Inspect connection and runtime evidence" };
        RuntimeEvents.Append(session, new() { Kind = RuntimeEventKind.Error, Source = RuntimeEventSource.Synthetic, Title = "صلاحية الاتصال مطلوبة · Connection permissions require review", Detail = @"Synthetic example: C:\Review\LongProjectDirectory\SourceOfTruth.cs" });
        workspace.ShowSession(session);
        var host = new Window { Width = width, Height = 850, Content = panel };
        var originalTheme = Application.Current!.RequestedThemeVariant;
        App.ApplyTextScale(1.5); host.Show();
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            {
                Application.Current.RequestedThemeVariant = theme;
                foreach (var surface in Enum.GetValues<WorkspaceSurface>())
                {
                    panel.Select(surface); host.UpdateLayout();
                    var picker = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "More workspace utilities");
                    var tab = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("paneltab") && button.Classes.Contains("active"));
                    Assert.Contains(tab.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == surface.ToString());
                    Assert.DoesNotContain(panel.GetVisualDescendants().OfType<Button>(), button => (AutomationProperties.GetName(button) ?? "").EndsWith(" utility"));
                    // The open view's name is whole and the row of tabs never runs under the panel's own buttons.
                    Assert.True(tab.TranslatePoint(new Point(tab.Bounds.Width, 0), panel)!.Value.X <= picker.TranslatePoint(default, panel)!.Value.X + 1, "The open tab runs under the header's buttons");
                }
                panel.Select(WorkspaceSurface.Activity); host.UpdateLayout();
                var selector = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "More workspace utilities");
                selector.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(selector.ContextMenu);
                var menuLabels = selector.ContextMenu.Items.OfType<MenuItem>().Select(item => item.Header?.ToString() ?? "").ToArray();
                foreach (var surface in Enum.GetValues<WorkspaceSurface>()) Assert.Contains(menuLabels, label => label.StartsWith(surface.ToString(), StringComparison.Ordinal));
                selector.ContextMenu.Close(); host.UpdateLayout();
                using var bitmap = host.CaptureRenderedFrame(); Assert.NotNull(bitmap);
                bitmap.Save(Path.Combine(Output(), $"panel-quick-switches-{theme.Key}-{width}-150.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); App.ApplyTextScale(1); Application.Current.RequestedThemeVariant = originalTheme; }
    }

    private static string Output()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        var output = Path.Combine(directory!.FullName, ".tmp", "trex-daily-visual-review");
        Directory.CreateDirectory(output); return output;
    }
}

