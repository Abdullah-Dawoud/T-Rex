using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The side panel's browser takes an address or a search in the same box, as every browser does.</summary>
public sealed class BrowserAddressTests
{
    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("example.com/jobs?q=1", "https://example.com/jobs?q=1")]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("localhost:5173", "http://localhost:5173/")]
    [InlineData("127.0.0.1:8080/app", "http://127.0.0.1:8080/app")]
    [InlineData("weather", "https://www.google.com/search?q=weather")]
    [InlineData("what is example.com", "https://www.google.com/search?q=what%20is%20example.com")]
    [InlineData("c# & .net", "https://www.google.com/search?q=c%23%20%26%20.net")]
    public void An_address_opens_and_words_are_searched(string typed, string expected) =>
        Assert.Equal(expected, WebPreview.AddressOrSearch(typed)!.AbsoluteUri);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Nothing_typed_opens_nothing(string? typed) => Assert.Null(WebPreview.AddressOrSearch(typed));
}
