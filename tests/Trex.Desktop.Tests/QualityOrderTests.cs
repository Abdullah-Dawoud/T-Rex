using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 183: a mistyped agent id in the quality order was saved silently and ignored.</summary>
public sealed class QualityOrderTests
{
    [Fact]
    public void Unknown_ids_are_marked_and_not_saved()
    {
        var (known, unknown) = AgentsPage.SplitQualityOrder("codex, claud, Claude, codex, ", ["codex", "claude"]);
        Assert.Equal(["codex", "claude"], known);
        Assert.Equal(["claud"], unknown);
    }
}
