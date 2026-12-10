using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Trex.Desktop.Tests.TestApplication))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Trex.Desktop.Tests;

public sealed class TestApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class MemoryPageTests
{
    [Fact]
    public void Activation_pipe_is_scoped_to_test_profile_and_canonical_default()
    {
        var original = Environment.GetEnvironmentVariable("AGEX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("TREX_HOME", "review-profile-one"); var first = Trex.Desktop.Program.ActivationPipe;
            Environment.SetEnvironmentVariable("TREX_HOME", "review-profile-two"); var second = Trex.Desktop.Program.ActivationPipe;
            Assert.NotEqual(first, second);
            Environment.SetEnvironmentVariable("TREX_HOME", null);
            Assert.Equal("trex-desktop-" + DesktopInstance.Identity(null), Trex.Desktop.Program.ActivationPipe);
        }
        finally { Environment.SetEnvironmentVariable("TREX_HOME", original); }
    }
    [AvaloniaFact]
    public async Task Native_memory_page_renders_sections_at_real_sizes_and_themes()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        var first = core.Memory.Record(grant, new() { Kind = MemoryKind.Decision, Content = "Payment correction uses an idempotent transaction.", Source = new("user", "architecture", "Architecture decision") });
        core.Memory.Record(grant, new() { Content = "المستخلص يحتاج مراجعة مصدر الخزينة قبل تعديل payment certificate، والمعلومات التاريخية ليست حقيقة مؤكدة.", Source = new("user", "arabic-fixture", "Arabic mixed text") });
        core.Memory.Supersede(grant, first.Id, new() { Kind = MemoryKind.Decision, Content = "Payment correction verifies the current transaction first.", Source = new("user", "review", "Reviewed decision") });
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        var page = main.Page<MemoryPage>("memory"); _ = page.View; page.ShowTechnical();
        var host = new Window { Content = page.View, Width = 1200, Height = 800 };
        host.Show();
        try
        {
            await Task.Delay(500);
            host.GetVisualDescendants().OfType<Expander>().Single(e => e.Header as string == "Advanced · search, graph and maintenance").IsExpanded = true;
            host.UpdateLayout();
            var section = host.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Memory section");
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark, App.HighContrast })
            foreach (var width in new[] { 720, 1280 })
            {
                Application.Current!.RequestedThemeVariant = theme;
                host.Width = width;
                foreach (var selected in new[] { "Overview", "Projects", "Global", "Decisions", "Knowledge Graph", "Timeline", "Sources", "Search", "Code", "Candidates" })
                {
                    section.SelectedItem = selected;
                    await Task.Delay(250);
                    host.UpdateLayout();
                    Assert.True(host.Bounds.Width > 0);
                    Assert.DoesNotContain(host.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Memory unavailable:") == true);
                    var frame = host.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    if (selected is "Overview" or "Knowledge Graph" or "Search" or "Code" or "Candidates" or "Sources")
                    {
                        var output = Path.Combine(FindRoot(), "reports", "memory-ui"); Directory.CreateDirectory(output);
                        frame.Save(Path.Combine(output, $"{selected.Replace(' ', '-')}-{theme.Key}-{width}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                    frame.Dispose();
                }
            }
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Session_import_keeps_original_project_when_selection_changes_during_confirmation()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-ui-scope-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true;
        var a = Path.Combine(root, "Alpha"); var b = Path.Combine(root, "Beta"); Directory.CreateDirectory(a); Directory.CreateDirectory(b);
        var ga = MemoryGrant.User(core.Memory.Project(a).Id); var gb = MemoryGrant.User(core.Memory.Project(b).Id);
        core.Sessions.Save(new Session { Project = a, Title = "Alpha-only payment", Messages = [new() { From = "User", Text = "Alpha treasury details" }] });
        var workspace = new Workspace(core, a); var main = new MainWindow(workspace);
        var host = new Window { Content = TechnicalView(main), Width = 1200, Height = 800 }; host.Show();
        try
        {
            await WaitUntil(() => host.GetVisualDescendants().OfType<Expander>().Any(e => e.Header as string == "Advanced · search, graph and maintenance"), "the Advanced expander");
            host.GetVisualDescendants().OfType<Expander>().Single(e => e.Header as string == "Advanced · search, graph and maintenance").IsExpanded = true;
            host.UpdateLayout();
            host.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Memory section").SelectedItem = "Overview";
            await WaitUntil(() => host.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Import T-Rex chats"), "the Import T-Rex chats button");
            var import = host.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Import T-Rex chats");
            import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(main.Dialogs.IsOpen);
            var selector = await WaitFor(() => host.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(c => AutomationProperties.GetName(c) == "Memory project")!, "the Memory project selector");
            selector.SelectedIndex = core.Memory.Projects().ToList().FindIndex(p => p.Id == gb.ProjectId);
            main.Dialogs.Close(0);
            await WaitUntil(() => new MemoryIngestion(core.Memory).Search(ga, "treasury").Count > 0, "the imported entry to reach the original project");
            Assert.Single(new MemoryIngestion(core.Memory).Search(ga, "treasury"));
            Assert.Empty(new MemoryIngestion(core.Memory).Search(gb, "treasury"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    // The page is driven by timers and layout passes, so a fixed sleep is either
    // too short, which is a flaky failure, or longer than the wait needed. Poll
    // the condition the next line depends on, with a bound so a real fault still
    // fails the test instead of hanging it.
    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new InvalidOperationException($"Timed out after {timeoutMs} ms waiting for {what}.");
            await Task.Delay(50);
        }
    }

    private static async Task<T> WaitFor<T>(Func<T> probe, string what, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var found = probe();
            if (found is not null) return found;
            if (Environment.TickCount64 >= deadline) throw new InvalidOperationException($"Timed out after {timeoutMs} ms waiting for {what}.");
            await Task.Delay(50);
        }
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root unavailable.");
    }

    private static Avalonia.Controls.Control TechnicalView(Trex.Desktop.MainWindow main) { var page = main.Page<MemoryPage>("memory"); var view = page.View; page.ShowTechnical(); return view; }
}
