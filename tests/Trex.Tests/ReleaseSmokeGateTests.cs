using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// Work order item 6: the Windows ARM64 and Linux ARM64 smoke jobs ran with continue-on-error, so the only startup test those
/// packages get could fail and the release was still published. Every published runtime now has a smoke job that blocks publishing.
/// </summary>
public sealed class ReleaseSmokeGateTests
{
    private static string Workflow()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, ".github", "workflows", "release.yml")).Replace("\r\n", "\n");
    }

    [Fact]
    public void Every_published_runtime_has_a_smoke_job_that_blocks_the_release()
    {
        var workflow = Workflow();
        var smoke = workflow.IndexOf("\n  smoke:\n", StringComparison.Ordinal);
        var publish = workflow.IndexOf("\n  publish:\n", StringComparison.Ordinal);
        Assert.True(smoke > 0 && publish > smoke);
        var job = workflow[smoke..publish];

        // No smoke job may fail without failing the workflow.
        Assert.DoesNotContain("continue-on-error", job);
        Assert.DoesNotContain("experimental", job);

        foreach (var runtime in ReleaseRuntimes.Table)
            Assert.Contains($"package: {runtime.Id}.{ReleaseRuntimes.Extension(runtime.Id)} }}", job);

        Assert.Contains("needs: [build, smoke]", workflow[publish..]);
    }
}
