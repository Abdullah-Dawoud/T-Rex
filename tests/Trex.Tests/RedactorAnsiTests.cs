using Trex.Core.Runtime;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// A real run showed "[0m" glued to the next word and a box where the escape byte was, because provider output carried its
/// terminal colour sequences into the activity log. They are instructions to a terminal, not text.
/// </summary>
public sealed class RedactorAnsiTests
{
    [Fact]
    public void Colour_and_cursor_sequences_are_removed_and_the_words_join_correctly()
    {
        Assert.Equal("permission denied", Redactor.StripAnsi("\u001b[0mpermission \u001b[31mdenied\u001b[0m"));
        Assert.Equal("done", Redactor.StripAnsi("\u001b[1;32mdone\u001b[0m"));
        Assert.Equal("plain", Redactor.StripAnsi("plain"));
    }

    [Fact]
    public void A_title_sequence_and_a_bare_escape_byte_go_too()
    {
        Assert.Equal("x", Redactor.StripAnsi("\u001b]0;a title\u0007x"));
        Assert.Equal("x", Redactor.StripAnsi("\u001b(Bx"));
    }

    [Fact]
    public void Redact_strips_sequences_as_well_as_secrets()
    {
        Assert.Equal("key [REDACTED]", Redactor.Redact("\u001b[33mkey\u001b[0m sk-abcdefghijklmnopqrstuvwx"));
    }
}
