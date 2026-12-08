using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 24: the connect review card was ten grey rows. The sentence saying what the tool does was there all along,
/// but it sat in the same grey weight as the facts under it, so nothing on the card read as its point. Position is
/// this patch's job; weight belongs to the design lane.
/// </summary>
public sealed class ReviewCardLeadsWithWhatItDoesTests
{
    [Fact]
    public void The_description_is_its_own_paragraph_above_the_facts()
    {
        var wizard = Read("Pages", "ConnectWizard.cs");
        var description = wizard.IndexOf("var description = new Border", StringComparison.Ordinal);
        var card = wizard.IndexOf("var review = Kit.Column(8,", StringComparison.Ordinal);
        var firstFact = wizard.IndexOf("Fact(\"Source\"", StringComparison.Ordinal);
        Assert.True(description > 0 && card > description && firstFact > card);
        Assert.Contains("description,", wizard[card..firstFact]);
        Assert.Contains("Wrapped(manifest.Description, \"body\")", wizard);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
