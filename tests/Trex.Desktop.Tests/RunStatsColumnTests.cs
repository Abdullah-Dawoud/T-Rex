using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The stats column under a finished result read "01:38", "19,245 tokens", "195.8/s average" and a bare "+1" in link colour. Main's decision:
/// the column is the result (state and time), tokens and throughput are cost telemetry and belong behind "Verification and changes", and no bare
/// number is printed with no noun next to it. The "+1" was a duplicate of "1 file · +1 -0" in Changes, carried no label, was styled as a link and
/// did nothing on click: a control that looks pressable and is not is the same class of lie as a status that is not true.
/// </summary>
public sealed class RunStatsColumnTests
{
    [Fact]
    public void The_column_prints_no_bare_change_count_and_no_throughput()
    {
        var column = Read("Pages", "RunStatsColumn.cs");
        // A number with no noun: the old line was "\"+\" + usage.Added".
        Assert.DoesNotContain("\"+\" + usage.Added", column);
        Assert.DoesNotContain("/s average", column);
        Assert.DoesNotContain("tokens", column);
        // What stays: the state, the time and the partial warning.
        Assert.Contains("_state,", column);
        Assert.Contains("_time,", column);
        Assert.Contains("_partial", column);
    }

    [Fact]
    public void Tokens_and_throughput_are_behind_the_verification_disclosure()
    {
        var home = Read("Pages", "HomePage.cs");
        Assert.Contains("usage.TokensText + \" tokens\"", home);
        Assert.Contains("tokens per second", home);
        // The line is added to the disclosure's own column, with the verification, not to the result body.
        Assert.Contains("var details = Kit.Column(10,", home);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
