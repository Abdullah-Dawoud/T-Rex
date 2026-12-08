using Trex.Core.Orchestration;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// The AgentStarted event's line: the dispatch purpose is an internal token, and the line has to read as a sentence while
/// keeping the purpose. "Started working" repeated the row above it and threw the fact away; a bare "planning" was a fragment.
/// </summary>
public sealed class AgentStartedLineTests
{
    [Theory]
    [InlineData("planning", "Started planning.")]
    [InlineData("the answer", "Started answering.")]
    [InlineData("the plan", "Started planning the work.")]
    [InlineData("video evidence review", "Started reviewing the video.")]
    [InlineData("", "Started working.")]
    public void A_known_purpose_becomes_a_sentence_that_keeps_the_purpose(string purpose, string expected) =>
        Assert.Equal(expected, RequestEngine.StartedLine(purpose));

    [Fact]
    public void An_unmapped_purpose_is_kept_rather_than_replaced()
    {
        Assert.Equal("Started build.", RequestEngine.StartedLine("build"));
    }

    [Fact]
    public void Every_line_is_a_finished_sentence()
    {
        foreach (var purpose in new[] { "planning", "plan repair", "the progress review", "the reply", "build", "" })
        {
            var line = RequestEngine.StartedLine(purpose);
            Assert.StartsWith("Started ", line);
            Assert.EndsWith(".", line);
        }
    }
}
