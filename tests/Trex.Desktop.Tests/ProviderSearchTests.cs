using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 177: any fragment of "routing router provider gateway" showed the provider card.</summary>
public sealed class ProviderSearchTests
{
    [Theory]
    [InlineData("out", false)]
    [InlineData("way", false)]
    [InlineData("routing", true)]
    [InlineData("Gateway", true)]
    [InlineData("acme", true)]
    [InlineData("local", true)]
    public void Fragments_of_the_keywords_do_not_match(string query, bool shown) =>
        Assert.Equal(shown, SkillsPage.ProviderMatches(query, "Acme", "A local endpoint"));
}
