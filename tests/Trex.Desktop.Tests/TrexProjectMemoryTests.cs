using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexProjectMemoryTests
{
    [AvaloniaFact]
    public async Task Session_switch_replaces_supplied_context_and_preserves_selected_memory_project()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-session-" + Guid.NewGuid().ToString("N"));
        var active = Path.Combine(root, "active"); var selected = Path.Combine(root, "selected");
        Directory.CreateDirectory(active); Directory.CreateDirectory(selected);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true;
        core.Memory.Project(selected);
        var workspace = new Workspace(core, active); var main = new MainWindow(workspace);
        var first = SessionWith("first-agent"); workspace.ShowSession(first);
        var host = new Window { Content = TechnicalView(main), Width = 1100, Height = 850 }; host.Show();
        try
        {
            // Pick the project only after the page's first asynchronous project load, which selects the active project.
            await Until(() => host.GetVisualDescendants().OfType<ComboBox>().Any(box => AutomationProperties.GetName(box) == "Memory project" && box.ItemCount >= 2 && box.SelectedIndex >= 0), 600);
            var project = host.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "Memory project");
            Assert.True(project.ItemCount >= 2);
            project.SelectedItem = "selected";
            await Until(() => ExpandContext() && HasAgent("first-agent"), 450);
            Assert.True(HasAgent("first-agent"));
            workspace.ShowSession(SessionWith("second-agent"));
            await Until(() => ExpandContext() && !HasAgent("first-agent") && HasAgent("second-agent"), 450);
            Assert.Equal("selected", project.SelectedItem);
            Assert.DoesNotContain(host.GetVisualDescendants().OfType<Button>(), button => (AutomationProperties.GetName(button) ?? "").Contains("first-agent"));
            Assert.Contains(host.GetVisualDescendants().OfType<Button>(), button => (AutomationProperties.GetName(button) ?? "").Contains("second-agent"));
            workspace.ClearSession(); await Until(() => { host.UpdateLayout(); return !HasAgent("second-agent"); }, 450);
            Assert.DoesNotContain(host.GetVisualDescendants().OfType<Button>(), button => (AutomationProperties.GetName(button) ?? "").Contains("second-agent"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }

        Session SessionWith(string agent)
        {
            var session = new Session { Project = selected, Title = agent, Status = SessionStatus.Complete };
            session.MemoryUses.Add(new(agent, "local fixture", "", new([], agent + " context", 4, 0, 0) { Submitted = true }));
            return session;
        }
        // The context panel is rebuilt asynchronously after a session switch: expand it whenever it is there.
        bool ExpandContext()
        {
            var expander = host.GetVisualDescendants().OfType<Expander>().SingleOrDefault(item => item.Header as string == "Context supplied in the open chat");
            if (expander is null) return false;
            expander.IsExpanded = true; host.UpdateLayout();
            return true;
        }
        bool HasAgent(string agent) => host.GetVisualDescendants().OfType<Button>().Any(button => (AutomationProperties.GetName(button) ?? "").Contains(agent));
    }

    [AvaloniaFact]
    public async Task Project_memory_distinguishes_verified_decisions_open_work_and_unverified_claims()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-project-memory-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true;
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        var fact = core.Memory.Record(grant, new() { Content = "Verified convention: use invariant units", Kind = MemoryKind.Workflow, Source = new("user", "units-review", "User attestation") });
        core.Memory.Verify(grant, fact.Id, project);
        core.Memory.Record(grant, new() { Content = "Decision: preserve original units", Kind = MemoryKind.Decision, Source = new("user", "decision-review", "Decision discussion") });
        core.Memory.Record(grant, new() { Content = "Remaining: inspect imported drawing", Kind = MemoryKind.TaskState, ExpiresAt = DateTimeOffset.UtcNow.AddDays(7), Source = new("user", "task-review", "Reported work") });
        var workspace = new Workspace(core, project); var main = new MainWindow(workspace);
        var host = new Window { Content = TechnicalView(main), Width = 1100, Height = 800 }; host.Show();
        try
        {
            var titles = new[] { "Project overview", "Decisions", "Verified facts and conventions", "Current and open work", "Work handed on to another agent", "Source references", "Imported and unverified", "Attention and conflicts" };
            await Until(() => titles.All(title => host.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == title)), 700);
            var labels = host.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            foreach (var title in titles)
                Assert.Contains(title, labels);
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Trex.slnx"))) repo = repo.Parent;
            Assert.NotNull(repo);
            var images = Path.Combine(repo.FullName, ".tmp", "trex-project-memory-review"); Directory.CreateDirectory(images);
            foreach (var width in new[] { 720, 1100 })
            {
                host.Width = width; host.UpdateLayout();
                using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(images, "project-memory-" + width + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            var record = host.GetVisualDescendants().OfType<Button>().First(b => (AutomationProperties.GetName(b) ?? "").Contains("Verified convention: use invariant units"));
            record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var buttons = host.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToArray();
            Assert.Contains("Supersede", buttons); Assert.Contains("Verify", buttons); Assert.Contains("Archive", buttons);
            Assert.Contains("Pin in project overview", buttons); Assert.Contains("Exclude from context", buttons);
            Assert.Contains(host.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text?.Contains("units-review") == true);
            host.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Pin in project overview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => core.Memory.Get(grant, fact.Id)!.Tags.Contains("pinned"), 450);
            Assert.Contains("pinned", core.Memory.Get(grant, fact.Id)!.Tags);
            // The page redraws after the pin: open the record again once the redrawn list offers its actions.
            await Until(() => OpenRecord(host, "Exclude from context"), 450);
            host.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Exclude from context").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => core.Memory.Get(grant, fact.Id)!.Status == MemoryStatus.Archived, 450);
            Assert.Equal(MemoryStatus.Archived, core.Memory.Get(grant, fact.Id)!.Status);
            Assert.DoesNotContain(core.Memory.Search(grant, "invariant units"), hit => hit.Record.Id == fact.Id);
            // Sections are chosen from the section list, not from one button per section: the archived view is
            // reached by selecting it, and its label is still "Archived knowledge".
            var section = host.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Memory section");
            section.SelectedItem = "Archived";
            Assert.Equal("Archived knowledge", MemorySectionNames.Label(section.SelectedItem as string ?? ""));
            await Until(() => OpenRecord(host, "Restore for review"), 450);
            host.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Restore for review").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => core.Memory.Get(grant, fact.Id)!.Status == MemoryStatus.NeedsVerification, 450);
            Assert.Equal(MemoryStatus.NeedsVerification, core.Memory.Get(grant, fact.Id)!.Status);
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Changed_source_record_is_visible_for_correction_but_not_described_as_verified()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-freshness-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true;
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        File.WriteAllText(Path.Combine(project, "rules.txt"), "old");
        var item = core.Memory.Record(grant, new() { Content = "Original source claim requiring correction", Source = new("file", "rules.txt", "Rules", MemoryHashes.FileHash(project, "rules.txt")) });
        core.Memory.Verify(grant, item.Id, project); File.WriteAllText(Path.Combine(project, "rules.txt"), "new");
        var workspace = new Workspace(core, project); var main = new MainWindow(workspace);
        var host = new Window { Content = TechnicalView(main), Width = 1100, Height = 800 }; host.Show();
        try
        {
            await Until(() => host.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("source-changed"))
                && host.GetVisualDescendants().OfType<Button>().Any(button => (AutomationProperties.GetName(button) ?? "").Contains("Original source claim requiring correction")), 700);
            var labels = host.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
            // The wording lane reworded this line; the assertion named the sentence that was replaced.
            Assert.Contains(labels, label => label.StartsWith("No verified facts here."));
            Assert.Contains(labels, label => label.Contains("Source changed"));
            Assert.Contains(host.GetVisualDescendants().OfType<Button>(), button => (AutomationProperties.GetName(button) ?? "").Contains("Original source claim requiring correction"));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    // The memory page refreshes asynchronously. Each wait first sleeps the original fixed delay (so the first check is the
    // same as before), then keeps checking at that pace on slow disks, where one fixed delay was too short.
    private static async Task Until(Func<bool> done, int pollMs, int timeoutMs = 20000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        do
        {
            await Task.Delay(pollMs);
            if (done()) return;
        }
        while (DateTime.UtcNow < end);
    }

    private static bool OpenRecord(Window host, string action)
    {
        var record = host.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (AutomationProperties.GetName(b) ?? "").Contains("Verified convention: use invariant units"));
        if (record is null) return false;
        record.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        host.UpdateLayout();
        return host.GetVisualDescendants().OfType<Button>().Count(b => AutomationProperties.GetName(b) == action) == 1;
    }

    private static Avalonia.Controls.Control TechnicalView(Trex.Desktop.MainWindow main) { var page = main.Page<MemoryPage>("memory"); var view = page.View; page.ShowTechnical(); return view; }
}
