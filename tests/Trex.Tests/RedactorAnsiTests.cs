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

    [Fact]
    public void An_unfinished_sequence_at_the_end_of_a_chunk_is_dropped_whole()
    {
        // Provider output is not always a line at a time: a streamed chunk can end inside a sequence, and its parameter
        // bytes would otherwise reach the reader as words.
        Assert.Equal("Working", Trex.Core.Runtime.Redactor.StripAnsi("Working\x1B[3"));
        Assert.Equal("", Trex.Core.Runtime.Redactor.StripAnsi("\x1B["));
        Assert.Equal("permission denied", Trex.Core.Runtime.Redactor.StripAnsi("permission \x1B[1;3mdenied"));
    }

    [Fact]
    public void A_hyperlinked_word_keeps_the_word_and_loses_the_link()
    {
        // OSC 8 opens a link, the visible text follows, and a second OSC closes it. The text between them is the point.
        Assert.Equal("docs", Trex.Core.Runtime.Redactor.StripAnsi("\x1B]8;;https://example.test/x\x1B\\docs\x1B]8;;\x1B\\"));
        // A window title ends with BEL instead of ST.
        Assert.Equal("build", Trex.Core.Runtime.Redactor.StripAnsi("\x1B]0;trex - build\u0007build"));
    }
}
