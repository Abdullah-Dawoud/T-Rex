using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A conflict and a source state are two different facts about one record. Both tabs that show records have to say
/// both, in the same words. Built from real state: two decisions that disagree, one source file edited, one deleted.
/// </summary>
public sealed class MemoryBadgeTests
{
    [AvaloniaFact]
    public async Task Both_tabs_mark_a_conflict_and_its_source_state_in_the_same_words()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-memory-badges-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;

        var store = core.Memory;
        var memoryProject = store.Project(project);
        var grant = MemoryGrant.User(memoryProject.Id);
        var edited = Path.Combine(project, "notes-edited.txt");
        var deleted = Path.Combine(project, "notes-deleted.txt");
        File.WriteAllText(edited, "cache = redis\n");
        File.WriteAllText(deleted, "cache = memcached\n");
        store.Record(grant, new MemoryRecord
        {
            Scope = MemoryScope.Project, Kind = MemoryKind.Decision, Content = "cache = redis", Confidence = 0.9,
            Source = new MemorySource("file", "notes-edited.txt", "notes-edited.txt", MemoryHashes.FileHash(project, "notes-edited.txt")),
        });
        store.Record(grant, new MemoryRecord
        {
            Scope = MemoryScope.Project, Kind = MemoryKind.Decision, Content = "cache = memcached", Confidence = 0.9,
            Source = new MemorySource("file", "notes-deleted.txt", "notes-deleted.txt", MemoryHashes.FileHash(project, "notes-deleted.txt")),
        });
        File.WriteAllText(edited, "cache = redis, edited after it was saved\n");
        File.Delete(deleted);

        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            main.Show();
            main.Navigate("memory");
            main.Page<Trex.Desktop.Pages.MemoryPage>("memory").ShowAttention(memoryProject.Id);
            // The page loads its records off the dispatcher, so give that work a moment before reading the screen.
            for (var round = 0; round < 10 && !Texts(main).Contains("cache = memcached"); round++)
            {
                await Task.Delay(100);
                main.UpdateLayout();
            }

            var words = Texts(main);
            Assert.Contains("Source missing", words);
            Assert.Contains("Source changed since saved", words);
            var missing = RowFor(main, "cache = memcached");
            var changed = RowFor(main, "cache = redis");
            Assert.Contains("Source missing", Texts(missing));
            Assert.DoesNotContain("Source changed since saved", Texts(missing));
            Assert.Contains("Source changed since saved", Texts(changed));
            Assert.DoesNotContain("Source missing", Texts(changed));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private static List<string> Texts(Visual root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();

    // The row is the button plus the mark beside it, so read the row's parent, not the button alone.
    private static Visual RowFor(MainWindow main, string content)
    {
        var button = main.GetVisualDescendants().OfType<Button>()
            .First(candidate => Texts(candidate).Any(text => text.Contains(content, StringComparison.Ordinal)));
        return (Visual?)button.GetVisualParent() ?? button;
    }
}
