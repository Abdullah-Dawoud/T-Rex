using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Editing an earlier message used to run with the project files put back, whether or not the person wanted that, so work they had done themselves since
/// was deleted and nothing asked them. The dialog now offers "Keep my project changes", ticked by default, and the rewind has to honour it: with the
/// choice kept, the files stay exactly as they are.
/// </summary>
public sealed class EditMessageKeepsFilesTests
{
    private static GitService Git(Sandbox box) => new(box.Platform, new ProcessRunner(box.Platform));

    private static SessionStore Store(Sandbox box) => new(Path.Combine(box.Root, "sessions"));

    private static async Task InitAsync(Sandbox box, params (string Path, string Content)[] files)
    {
        var git = box.Platform.FindExecutable("git")!;
        var runner = new ProcessRunner(box.Platform);
        async Task Run(params string[] arguments) =>
            Assert.True((await runner.RunAsync(new ProcessRequest
            {
                FileName = git, WorkingDirectory = box.Project,
                Arguments = ["-C", box.Project, "-c", "user.name=t", "-c", "user.email=t@t", .. arguments],
            })).Succeeded, "git " + string.Join(' ', arguments));
        await Run("init", "-q");
        foreach (var (path, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(box.Project, path))!);
            File.WriteAllText(Path.Combine(box.Project, path), content);
        }
        await Run("add", "-A");
        await Run("commit", "-q", "-m", "init");
    }

    /// <summary>Three turns, the second one having written a file, and a file the person made themselves after it.</summary>
    private static async Task<(Session[] Turns, string Snapshot)> ConversationAsync(Sandbox box, GitService git, SessionStore store)
    {
        await InitAsync(box, ("a.cs", "first\n"));
        var snapshot = (await git.SnapshotAsync(box.Project, "edit-keep"))!;
        Assert.NotNull(snapshot);
        var start = DateTimeOffset.UtcNow.AddMinutes(-3);
        var first = new Session { Id = "first", Request = "first", Project = box.Project, CreatedAt = start, SnapshotRef = snapshot };
        var second = new Session { Id = "second", Request = "second", Project = box.Project, CreatedAt = start.AddMinutes(1) };
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "changed by the agent\n");
        second.Changes = [new FileChange { Path = "a.cs", Kind = "modified", Added = 1, Removed = 1 }];
        var third = new Session { Id = "third", Request = "third", Project = box.Project, CreatedAt = start.AddMinutes(2) };
        foreach (var turn in new[] { first, second, third }) store.Save(turn);
        File.WriteAllText(Path.Combine(box.Project, "mine.txt"), "work I did myself\n");
        return ([first, second, third], snapshot!);
    }

    [ToolFact("git")]
    public async Task Keeping_the_changes_leaves_the_files_exactly_as_they_are()
    {
        using var box = new Sandbox("edit-keep");
        var git = Git(box);
        var store = Store(box);
        var (turns, _) = await ConversationAsync(box, git, store);
        var result = await new ConversationRewind(store, git).RewindAsync(turns, "first", keepTarget: false, box.Project, restoreFiles: false);
        Assert.True(result.Ok, result.Problem);
        Assert.Equal("changed by the agent\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        Assert.True(File.Exists(Path.Combine(box.Project, "mine.txt")));
        // The edited message is removed too and replaced by the edited text, which is why the dialog counts it in the number it shows.
        Assert.Equal(["first", "second", "third"], result.Removed.Select(turn => turn.Id).Order());
    }

    [ToolFact("git")]
    public async Task Giving_up_the_changes_puts_back_only_what_those_turns_changed()
    {
        using var box = new Sandbox("edit-restore");
        var git = Git(box);
        var store = Store(box);
        var (turns, _) = await ConversationAsync(box, git, store);
        var result = await new ConversationRewind(store, git).RewindAsync(turns, "first", keepTarget: false, box.Project, restoreFiles: true);
        Assert.True(result.Ok, result.Problem);
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        // The file the person made was never touched by a removed turn, so it stays either way.
        Assert.True(File.Exists(Path.Combine(box.Project, "mine.txt")));
    }
}
