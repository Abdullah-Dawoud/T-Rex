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
            using var sandbox = new Sandbox("git-probe");
            if (sandbox.Platform.FindExecutable("git") is null) Skip = "Git is not installed.";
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
}
