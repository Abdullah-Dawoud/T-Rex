using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Undo has to put back the bytes that were there. This service inherits the user's git configuration on purpose, and on Windows that
/// configuration very often says core.autocrlf=true: git then rewrites a file committed with LF as CRLF when it restores it. A turn that
/// only touched a line came back as a whole-file change, and the snapshot's own content was reported as different from what it wrote.
/// </summary>
public sealed class RestoredBytesAreTheBytesThatWereThereTests
{
    private static async Task<GitService> RepositoryAsync(Sandbox box, string path, string content)
    {
        var runner = new ProcessRunner(box.Platform);
        var git = new GitService(box.Platform, runner);
        async Task Run(params string[] arguments) =>
            Assert.True((await runner.RunAsync(new ProcessRequest
            {
                FileName = box.Platform.FindExecutable("git")!, WorkingDirectory = box.Project,
                Arguments = ["-C", box.Project, "-c", "user.name=t", "-c", "user.email=t@t", .. arguments],
            })).Succeeded, "git " + string.Join(' ', arguments));
        await Run("init", "-q");
        // The file is committed as it is on disk, so the blob holds LF.
        File.WriteAllText(Path.Combine(box.Project, path), content);
        await Run("add", "-A");
        await Run("commit", "-q", "-m", "init");
        // Then the machine's git is configured the way a Windows machine usually is. The repository's own configuration is enough: it is
        // the same setting git reads for a restore, and it needs no environment of the person's to be replaced.
        await Run("config", "core.autocrlf", "true");
        return git;
    }

    [ToolFact("git")]
    public async Task Undoing_a_turn_gives_back_the_line_endings_it_found()
    {
        using var box = new Sandbox("restore-line-endings");
        const string original = "first line\nsecond line\n";
        var git = await RepositoryAsync(box, "notes.md", original);
        var snapshot = (await git.SnapshotAsync(box.Project, "turn-1"))!;

        File.WriteAllText(Path.Combine(box.Project, "notes.md"), "changed\n");
        var report = await git.RestoreAsync(box.Project, snapshot, ["notes.md"]);

        Assert.True(report.Ok, string.Join("; ", report.Failed));
        Assert.Equal(original, File.ReadAllText(Path.Combine(box.Project, "notes.md")));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(original), File.ReadAllBytes(Path.Combine(box.Project, "notes.md")));
    }
}
