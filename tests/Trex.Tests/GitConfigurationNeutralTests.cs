using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order items 130-132: T-Rex's own Git calls (status when a request is prepared, a diff, the safety snapshot) never run code that the
/// repository, user or system Git configuration names: no fsmonitor hook, no hooks, no text conversion helper, no clean or smudge filter.
/// Each fixture's helper would write a marker file; the marker must not appear. Skipped when Git is not installed.
/// </summary>
public sealed class GitConfigurationNeutralTests
{
    public sealed class GitFactAttribute : FactAttribute
    {
        public GitFactAttribute()
        {
            // No Sandbox here: it sets process environment variables, and this runs while other tests are running.
            if (PlatformFactory.Create(Path.GetTempPath()).FindExecutable("git") is null) Skip = "Git is not installed.";
        }
    }

    private sealed class Repository : IDisposable
    {
        private readonly Sandbox _sandbox;
        private readonly ProcessRunner _runner;
        public string Project => _sandbox.Project;
        public string Marker => Path.Combine(_sandbox.Root, "marker.txt");
        /// <summary>The marker path as a POSIX shell reads it (Git runs these helpers through its own shell).</summary>
        public string ShellMarker => "'" + Marker.Replace('\\', '/') + "'";
        public GitService Git { get; }

        public Repository(string name)
        {
            _sandbox = new Sandbox(name);
            _runner = new ProcessRunner(_sandbox.Platform);
            Git = new GitService(_sandbox.Platform, _runner);
        }

        public async Task RunAsync(params string[] args)
        {
            var result = await _runner.RunAsync(new ProcessRequest
            {
                FileName = _sandbox.Platform.FindExecutable("git")!, WorkingDirectory = Project,
                Arguments = ["-C", Project, "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgSign=false", .. args],
            });
            Assert.True(result.Succeeded, string.Join(' ', args));
        }

        public async Task InitAsync(params (string Path, string Text)[] files)
        {
            await RunAsync("init", "-q");
            foreach (var (path, text) in files) File.WriteAllText(System.IO.Path.Combine(Project, path), text);
            await RunAsync("add", "-A");
            await RunAsync("commit", "-q", "-m", "fixture");
        }

        public void Dispose() => _sandbox.Dispose();
    }

    [GitFact]
    public async Task Preparing_a_request_runs_no_fsmonitor_hook()
    {
        using var repo = new Repository("git-fsmonitor");
        await repo.InitAsync(("a.txt", "a"));
        File.WriteAllText(Path.Combine(repo.Project, "b.txt"), "untracked");
        await repo.RunAsync("config", "core.fsmonitor", "echo hit > " + repo.ShellMarker);
        var status = await repo.Git.StatusAsync(repo.Project);
        Assert.False(File.Exists(repo.Marker), "The fsmonitor hook ran.");
        Assert.Contains(status, line => line.EndsWith("b.txt", StringComparison.Ordinal));
    }

    [GitFact]
    public async Task Viewing_a_diff_runs_no_text_conversion_helper()
    {
        using var repo = new Repository("git-textconv");
        await repo.InitAsync((".gitattributes", "*.txt diff=fixture\n"), ("a.txt", "before\n"));
        File.WriteAllText(Path.Combine(repo.Project, "a.txt"), "after\n");
        await repo.RunAsync("config", "diff.fixture.textconv", "echo hit > " + repo.ShellMarker + " && cat");
        var diff = await repo.Git.DiffAsync(repo.Project, "a.txt");
        Assert.False(File.Exists(repo.Marker), "The text conversion helper ran.");
        Assert.Contains("+after", diff);
    }

    [GitFact]
    public async Task The_safety_snapshot_runs_no_filter_and_no_hook()
    {
        using var repo = new Repository("git-filter");
        await repo.InitAsync((".gitattributes", "*.dat filter=fixture\n"), ("a.txt", "a"));
        await repo.RunAsync("config", "filter.fixture.clean", "echo hit > " + repo.ShellMarker + "; cat");
        await repo.RunAsync("config", "filter.fixture.smudge", "echo hit > " + repo.ShellMarker + "; cat");
        await repo.RunAsync("config", "filter.fixture.required", "true");
        foreach (var hook in new[] { "reference-transaction", "post-index-change" })
        {
            var path = Path.Combine(repo.Project, ".git", "hooks", hook);
            File.WriteAllText(path, "#!/bin/sh\necho hit > " + repo.ShellMarker + "\n");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        File.WriteAllText(Path.Combine(repo.Project, "b.dat"), "data");
        var snapshot = await repo.Git.SnapshotAsync(repo.Project, "fixture");
        Assert.NotNull(snapshot);
        Assert.False(File.Exists(repo.Marker), "A filter or hook ran during the snapshot.");

        File.WriteAllText(Path.Combine(repo.Project, "b.dat"), "changed");
        Assert.Contains(await repo.Git.ChangedSinceAsync(repo.Project, snapshot!), line => line.EndsWith("b.dat", StringComparison.Ordinal));
        Assert.False(File.Exists(repo.Marker), "A filter or hook ran while comparing with the snapshot.");

        // Undo is the user's confirmed action and keeps the repository's smudge filters; the content comes back as it was.
        Assert.True((await repo.Git.RestoreAsync(repo.Project, snapshot!)).Ok);
        Assert.Equal("data", File.ReadAllText(Path.Combine(repo.Project, "b.dat")));
    }
}
