using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Undo put the whole project back to the snapshot, not the files the removed turn changed, so it deleted the user's own work on files
/// the agent never touched. A rename came back under its new name only, so the old path never returned and the new one stayed. One path
/// failing mid-list abandoned the rest and left a half-restored tree with no record of what came back. The turns were removed whether or
/// not the files came back, so a project without Git lost the conversation and kept the agent's edits. A failed diff read as success. And a
/// conversation that moved between projects was put back from one project's snapshot into the other.
/// </summary>
public sealed class RewindUndoScopeTests
{
    private static GitService Git(Sandbox box) => new(box.Platform, new ProcessRunner(box.Platform));

    private static SessionStore Store(Sandbox box) => new(Path.Combine(box.Root, "sessions"));

    /// <summary>An initialized repository with one commit holding the given files.</summary>
    private static Task InitAsync(Sandbox box, params (string Path, string Content)[] files) => InitAtAsync(box, box.Project, files);

    /// <summary>The same, in a project other than the sandbox's own: a conversation can move between projects.</summary>
    private static async Task InitAtAsync(Sandbox box, string project, params (string Path, string Content)[] files)
    {
        var git = box.Platform.FindExecutable("git")!;
        var runner = new ProcessRunner(box.Platform);
        async Task Run(params string[] arguments) =>
            Assert.True((await runner.RunAsync(new ProcessRequest
            {
                FileName = git, WorkingDirectory = project,
                Arguments = ["-C", project, "-c", "user.name=t", "-c", "user.email=t@t", .. arguments],
            })).Succeeded, "git " + string.Join(' ', arguments));
        await Run("init", "-q");
        foreach (var (path, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(project, path))!);
            File.WriteAllText(Path.Combine(project, path), content);
        }
        await Run("add", "-A");
        await Run("commit", "-q", "-m", "init");
    }

    private static Session Turn(string id, Sandbox box, DateTimeOffset at, string snapshot, params FileChange[] changes)
    {
        var session = new Session { Id = id, Request = id, Project = box.Project, CreatedAt = at, SnapshotRef = snapshot };
        session.Changes = [.. changes];
        return session;
    }

    [ToolFact("git")]
    public async Task Undo_puts_back_only_the_files_the_removed_turn_changed()
    {
        using var box = new Sandbox("rewind-scope");
        await InitAsync(box, ("a.cs", "first\n"), ("b.cs", "before\n"));
        var git = Git(box);
        var snapshot = (await git.SnapshotAsync(box.Project, "undo-scope"))!;
        Assert.NotNull(snapshot);

        // The agent changes a.cs; the user then edits b.cs by hand, a file the turn never touched.
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "second\n");
        File.WriteAllText(Path.Combine(box.Project, "b.cs"), "mine\n");

        var store = Store(box);
        var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-3), "", new FileChange { Path = "a.cs", Kind = "modified" });
        var undone = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-2), snapshot, new FileChange { Path = "a.cs", Kind = "modified" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var result = await new ConversationRewind(store, git).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.True(result.Ok, result.Problem);
        Assert.True(result.FilesRestored);
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(box.Project, "b.cs")));
    }

    [ToolFact("git")]
    public async Task Undo_brings_a_renamed_file_back_under_its_old_name()
    {
        using var box = new Sandbox("rewind-rename");
        var lines = string.Join('\n', Enumerable.Range(1, 20).Select(number => "line " + number)) + "\n";
        await InitAsync(box, ("a.cs", lines));
        var git = Git(box);
        var snapshot = (await git.SnapshotAsync(box.Project, "undo-rename"))!;

        // The turn renames a.cs to b.cs and edits one line: git reports it as a rename, not as a delete plus an add.
        File.Move(Path.Combine(box.Project, "a.cs"), Path.Combine(box.Project, "b.cs"));
        File.WriteAllText(Path.Combine(box.Project, "b.cs"), lines.Replace("line 2\n", "line two\n"));

        var store = Store(box);
        var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-2), "");
        var undone = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-1), snapshot,
            new FileChange { Path = "b.cs", Kind = "renamed", OldPath = "a.cs" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var result = await new ConversationRewind(store, git).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.True(result.Ok, result.Problem);
        Assert.False(File.Exists(Path.Combine(box.Project, "b.cs")), "The new name should be gone.");
        Assert.Equal(lines, File.ReadAllText(Path.Combine(box.Project, "a.cs")));
    }

    [ToolFact("git")]
    public async Task Undo_reports_the_files_it_put_back_and_the_ones_it_could_not()
    {
        using var box = new Sandbox("rewind-partial");
        await InitAsync(box, ("a.cs", "first\n"), ("blocked/c.cs", "first\n"));
        var git = Git(box);
        var snapshot = (await git.SnapshotAsync(box.Project, "undo-partial"))!;
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "second\n");
        File.WriteAllText(Path.Combine(box.Project, "blocked/c.cs"), "second\n");

        var blocked = Path.Combine(box.Project, "blocked");
        if (OperatingSystem.IsWindows()) return; // a read-only folder is the portable failure here; skip where it does not apply
        File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var store = Store(box);
            var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-2), "");
            var undone = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-1), snapshot,
                new FileChange { Path = "a.cs", Kind = "modified" }, new FileChange { Path = "blocked/c.cs", Kind = "modified" });
            Assert.True(store.Save(kept));
            Assert.True(store.Save(undone));

            var result = await new ConversationRewind(store, git).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

            Assert.False(result.Ok);
            Assert.Contains("1 of 2", result.Problem);
            Assert.Contains("blocked/c.cs", result.Problem);
            Assert.Equal(["a.cs"], result.FilesPutBack);
            Assert.Contains(result.FilesNotPutBack!, path => path.StartsWith("blocked/c.cs", StringComparison.Ordinal));
            Assert.Equal("first\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
            Assert.Equal(2, store.List().Count);
        }
        finally
        {
            File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Undo_that_has_no_snapshot_to_go_back_to_removes_nothing_and_says_why()
    {
        using var box = new Sandbox("rewind-no-git");
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "agent wrote this\n");
        var store = Store(box);
        var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-2), "");
        var undone = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-1), "", new FileChange { Path = "a.cs", Kind = "modified" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var result = await new ConversationRewind(store, Git(box)).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.False(result.Ok);
        Assert.False(result.FilesRestored);
        Assert.Contains("no saved snapshot", result.Problem);
        Assert.Equal(2, store.List().Count);
    }

    [ToolFact("git")]
    public async Task Undo_does_not_report_success_when_the_change_check_fails()
    {
        using var box = new Sandbox("rewind-check-failed");
        await InitAsync(box, ("a.cs", "first\n"));
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "second\n");
        var store = Store(box);
        var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-2), "");
        var undone = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-1), "refs/agex/snapshots/missing", new FileChange { Path = "a.cs", Kind = "modified" });
        Assert.True(store.Save(kept));
        Assert.True(store.Save(undone));

        var result = await new ConversationRewind(store, Git(box)).RewindAsync([kept, undone], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.False(result.Ok);
        Assert.False(result.FilesRestored);
        Assert.Contains("Nothing was removed", result.Problem);
        Assert.Equal("second\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        Assert.Equal(2, store.List().Count);
    }

    [ToolFact("git")]
    public async Task Undo_puts_back_each_project_from_its_own_snapshot()
    {
        using var box = new Sandbox("rewind-two-projects");
        var second = Directory.CreateDirectory(Path.Combine(box.Root, "second project")).FullName;
        await InitAsync(box, ("a.cs", "first\n"));
        await InitAtAsync(box, second, ("b.cs", "first\n"));
        var git = Git(box);
        var firstSnapshot = (await git.SnapshotAsync(box.Project, "undo-first"))!;
        var secondSnapshot = (await git.SnapshotAsync(second, "undo-second"))!;
        Assert.NotNull(firstSnapshot);
        Assert.NotNull(secondSnapshot);
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "second\n");
        File.WriteAllText(Path.Combine(second, "b.cs"), "second\n");

        var store = Store(box);
        var kept = Turn("t1", box, DateTimeOffset.UtcNow.AddMinutes(-3), "");
        var inFirst = Turn("t2", box, DateTimeOffset.UtcNow.AddMinutes(-2), firstSnapshot, new FileChange { Path = "a.cs", Kind = "modified" });
        var inSecond = new Session { Id = "t3", Request = "t3", Project = second, CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1), SnapshotRef = secondSnapshot };
        inSecond.Changes = [new FileChange { Path = "b.cs", Kind = "modified" }];
        Assert.True(store.Save(kept));
        Assert.True(store.Save(inFirst));
        Assert.True(store.Save(inSecond));

        // The project on screen is the first one; the conversation moved to the second project after that.
        var result = await new ConversationRewind(store, git).RewindAsync([kept, inFirst, inSecond], "t2", keepTarget: false, box.Project, restoreFiles: true);

        Assert.True(result.Ok, result.Problem);
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
        Assert.Equal("first\n", File.ReadAllText(Path.Combine(second, "b.cs")));
        Assert.Equal(1, store.List().Count);
    }
}
