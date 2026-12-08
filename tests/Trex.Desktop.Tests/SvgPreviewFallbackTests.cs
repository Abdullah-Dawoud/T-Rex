using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Spec item 7: an SVG the renderer refused replaced the source that had already been read with a one-line error.
/// </summary>
public sealed class SvgPreviewFallbackTests
{
    [Fact]
    public void A_renderer_refusal_keeps_the_source_it_already_read()
    {
        const string source = "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\"/></svg>";

        var fallback = WorkspacePanel.SvgSourceFallback(source, "the renderer refused this file");

        Assert.Equal(source, fallback.Source);
        Assert.Contains("could not be rendered", fallback.Note);
        Assert.Contains("Showing the source", fallback.Note);
    }
}
