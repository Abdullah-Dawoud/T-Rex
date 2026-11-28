using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TirexJourneyTests
{
    [AvaloniaFact]
    public async Task Catalog_install_review_discloses_access_and_cancel_changes_nothing()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-tool-review-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        if (main.Dialogs.Parent is Panel owner) owner.Children.Remove(main.Dialogs);
        var host = new Window { Content = main.Dialogs, Width = 1000, Height = 800 }; host.Show();
        try
        {
            var installedBefore = core.Skills.Installed().Count;
            var task = new ConnectWizard(main).RunAsync("playwright-mcp");
            await Until(() => { host.UpdateLayout(); return Texts(host).Any(t => t.Contains("not a sandbox")); });
            Assert.Contains(Texts(host), t => t.Contains("license", StringComparison.OrdinalIgnoreCase) || t.Contains("licence", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(Texts(host), t => t.Contains("quota", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(installedBefore, core.Skills.Installed().Count);
            Assert.False(Directory.Exists(core.Packages.Location("playwright-mcp")));
            main.Dialogs.Close(1); Assert.False(await task);
            Assert.Equal(installedBefore, core.Skills.Installed().Count);
            Assert.False(Directory.Exists(core.Packages.Location("playwright-mcp")));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Selected_history_preview_requires_assignment_and_keeps_captured_project()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-import-journey-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var alpha = Path.Combine(root, "Alpha"); var beta = Path.Combine(root, "Beta"); Directory.CreateDirectory(alpha); Directory.CreateDirectory(beta);
        var project = core.Memory.Project(alpha); var other = core.Memory.Project(beta);
        var file = Path.Combine(root, "conversations.json");
        await File.WriteAllTextAsync(file, """[{"id":"one","title":"Local history fixture","current_node":"m","mapping":{"m":{"parent":null,"message":{"id":"m","author":{"role":"user"},"content":{"parts":["We decided to keep the payment source local."]}}}}}]""");
        var workspace = new Workspace(core, alpha); var main = new MainWindow(workspace);
        if (main.Dialogs.Parent is Panel owner) owner.Children.Remove(main.Dialogs);
        var host = new Window { Content = main.Dialogs, Width = 1000, Height = 750 }; host.Show();
        try
        {
            var task = new MemoryImportWizard(main, project).ReviewAsync(file);
            await Until(() => { host.UpdateLayout(); return host.GetVisualDescendants().OfType<ComboBox>().Any(c => AutomationProperties.GetName(c) == "Import assignment"); });
            Assert.Empty(new MemoryIngestion(core.Memory).Search(MemoryGrant.User(project.Id), "payment"));
            var assignment = host.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Import assignment");
            Assert.Equal(0, assignment.SelectedIndex); assignment.SelectedIndex = 1;
            workspace.OpenProject(beta); main.Dialogs.Close(0);
            await Until(() => { if (task.IsFaulted) throw task.Exception!.GetBaseException(); return Texts(host).Contains("History imported"); });
            Assert.Single(new MemoryIngestion(core.Memory).Search(MemoryGrant.User(project.Id), "payment"));
            Assert.Empty(new MemoryIngestion(core.Memory).Search(MemoryGrant.User(other.Id), "payment"));
            Assert.NotEmpty(new MemoryIntelligence(core.Memory).Candidates(MemoryGrant.User(project.Id)));
            main.Dialogs.Close(1); await task;
            var memory = TechnicalView(main);
            await Until(() => memory.GetLogicalDescendants().OfType<ComboBox>().Any(c => AutomationProperties.GetName(c) == "Memory project" && c.SelectedItem as string == "Alpha"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Product_pages_render_in_three_themes_and_compact_windows_without_exposing_advanced_controls()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-ui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var project = Path.Combine(root, "Payment project · مشروع المدفوعات"); Directory.CreateDirectory(project);
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        core.Memory.Record(grant, new() { Content = "المستخلص يحتاج مراجعة payment source قبل أي تعديل.", Source = new("user", "demo", "Synthetic test") });
        var workspace = new Workspace(core, project); var main = new MainWindow(workspace);
        var host = main; host.Width = 1280; host.Height = 820; host.Show();
        var output = Path.Combine(FindRoot(), "reports", "tirex-ui"); Directory.CreateDirectory(output);
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            foreach (var width in new[] { 720, 1280 })
            {
                Application.Current!.RequestedThemeVariant = theme; host.Width = width;
                foreach (var id in MainWindow.PrimaryNavigation)
                {
                    main.Navigate(id); await Task.Delay(500); host.UpdateLayout();
                    Assert.DoesNotContain(Texts(host), t => t.StartsWith("Memory unavailable:"));
                    if (id == "memory")
                    {
                        Assert.DoesNotContain(host.GetVisualDescendants().OfType<ComboBox>(), c => AutomationProperties.GetName(c) == "Memory search mode");
                        Assert.Contains("What T-Rex Remembers", host.GetVisualDescendants().OfType<Button>().Select(b => AutomationProperties.GetName(b)));
                    }
                    if (id == "agents") Assert.DoesNotContain(Texts(host), t => t.StartsWith("Can: ", StringComparison.Ordinal));
                    using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
                    frame.Save(Path.Combine(output, $"{id}-{theme.Key}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    private static string[] Texts(Control host) => host.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(30);
        Assert.True(condition(), "Expected journey step did not appear.");
    }
    private static string FindRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Trex.slnx"))) current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException("Repository not found.");
    }

    private static Avalonia.Controls.Control TechnicalView(Trex.Desktop.MainWindow main) { var page = main.Page<MemoryPage>("memory"); var view = page.View; page.ShowTechnical(); return view; }
}
