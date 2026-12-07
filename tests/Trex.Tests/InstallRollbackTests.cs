using Trex.Core.Installs;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>When content changes after the dialog, the install is rolled back. A rollback that fails is reported, never described as done.</summary>
public sealed class InstallRollbackTests : IDisposable
{
    private const string Commit = "0123456789012345678901234567890123456789";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "trex-rollback-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_directory, true); } catch (IOException) { } }

    private sealed class Allow : IInstallPrompt
    {
        public Task<InstallChoice> AskAsync(InstallDialogModel model, CancellationToken cancellationToken) => Task.FromResult(InstallChoice.Allow);
    }

    private static InstallActions Actions(bool removalFails) => new()
    {
        PrepareAsync = (_, _) => Task.FromResult(new PreparedInstall(Commit, "aa11", ["nothing runs on install"])),
        InstallAsync = (_, _, _) => Task.FromResult(new InstalledContent("bb22", "local-demo")),
        UninstallAsync = (_, _) => removalFails ? throw new IOException("the folder is locked") : Task.CompletedTask,
    };

    private Task<InstallOutcome> RunAsync(bool removalFails) =>
        new InstallPipeline(_directory, new Allow(), _ => false).RunAsync(
            new InstallRequest(InstallKind.GitHubSkill, "github-demo", "demo", "https://github.com/example/skills/tree/main/demo", "agent"),
            Actions(removalFails), FullAccessPolicy.On, "p", default);

    [Fact]
    public async Task A_failed_rollback_says_the_content_may_remain()
    {
        var outcome = await RunAsync(removalFails: true);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.DoesNotContain("so it was removed", outcome.Message);
        Assert.Contains("removing it failed", outcome.Message);
        Assert.Contains("the folder is locked", outcome.Message);
        Assert.Contains("local-demo", outcome.Message);
        Assert.Contains("rollback_failed", File.ReadAllText(Path.Combine(_directory, "install-audit.jsonl")));
    }

    [Fact]
    public async Task A_successful_rollback_still_says_the_content_was_removed()
    {
        var outcome = await RunAsync(removalFails: false);
        Assert.Equal(InstallStatus.Refused, outcome.Status);
        Assert.Contains("so it was removed", outcome.Message);
    }
}
