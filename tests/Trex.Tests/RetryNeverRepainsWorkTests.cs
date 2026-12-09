using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A run that already wrote its files was offered a plain "Retry", which started the request from the top and re-planned
/// work that had already succeeded: on the tester's run the new plan would have written each file's own name into it.
/// The rule: an action that runs the request again may only be offered under a word that says it writes the files again.
/// </summary>
public sealed class RetryNeverRepainsWorkTests
{
    [Fact]
    public void A_run_that_wrote_files_is_a_full_rerun_and_nothing_less()
    {
        var written = new Session { Request = "goal", Status = SessionStatus.OutputReadyReviewIncomplete };
        written.Changes.Add(new FileChange { Path = "q1.txt", Kind = "added" });
        Assert.True(RequestEngine.ProducedOutput(written));

        var produced = new Session { Request = "goal", Status = SessionStatus.OutputReadyReviewIncomplete, Outcome = new Outcome { ProductionReady = true } };
        Assert.True(RequestEngine.ProducedOutput(produced));

        var nothing = new Session { Request = "goal", Status = SessionStatus.Failed, Outcome = new Outcome() };
        Assert.False(RequestEngine.ProducedOutput(nothing));
    }

    [Fact]
    public void The_recovery_list_never_offers_a_plain_retry_once_files_exist()
    {
        var source = Read("Orchestration", "RequestEngine.cs");
        // The plain retry is guarded by the same fact that decides the full re-run, and the full re-run has its own words.
        Assert.Contains("if (agentFailure && !producedOutput) Add(RecoveryKind.Retry", source);
        Assert.Contains("if (producedOutput) AddFullRerun();", source);
        Assert.Contains("else Add(RecoveryKind.Retry, \"Retry\", \"Run the same request again.\");", source);
        Assert.Contains("Starts a new run from the request. Files this run wrote are written again and may be replaced.", source);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Core" }.Concat(parts).ToArray()));
    }
}
