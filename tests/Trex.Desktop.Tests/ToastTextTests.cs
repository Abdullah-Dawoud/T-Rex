using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The toast control cuts a long message off at its own width, mid-word. A message that has to be shorter is shortened at a word
/// boundary here instead, so what a person reads is a finished phrase.
/// </summary>
public sealed class ToastTextTests
{
    [Fact]
    public void A_short_message_is_shown_as_it_is()
    {
        Assert.Equal("Nothing was changed.", MainWindow.ToastText("Nothing was changed."));
    }

    [Fact]
    public void A_long_message_is_cut_at_a_word_boundary()
    {
        var message = "Earlier changes were not verified. The agent will check current files first. Nothing is replayed, and the run continues from here.";

        var shown = MainWindow.ToastText(message);

        Assert.True(shown.Length < message.Length);
        Assert.EndsWith("…", shown);
        Assert.DoesNotContain("  ", shown);
        // No half word at the cut: the character before the ellipsis ends a word that appears whole in the message.
        var kept = shown.TrimEnd('…');
        Assert.Contains(kept.Split(' ')[^1] + " ", message);
    }
}
