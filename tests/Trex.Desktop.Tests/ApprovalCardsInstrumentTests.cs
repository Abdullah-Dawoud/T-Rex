using Avalonia.Headless.XUnit;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's card could not be answered and the log could not say why: `approval_shown` is written where a card is built, so a card that was later
/// dropped and a card that was never built look the same. The instrument that closes that gap is a line written after each rebuild, only when the cards
/// on screen disagree with the approvals the chat is waiting on. This pins the comparison it rests on.
/// </summary>
public sealed class ApprovalCardsInstrumentTests
{
    [AvaloniaFact]
    public void Cards_agree_only_when_every_pending_approval_has_a_card_and_no_card_is_left_over()
    {
        // Same set in a different order is not a disagreement: the container is rebuilt in queue order.
        Assert.False(HomePage.ApprovalCardsDisagree(["a", "b"], ["b", "a"]));
        Assert.False(HomePage.ApprovalCardsDisagree([], []));
        // A pending approval with no card is the fault the tester hit: the chat waits and nothing can be clicked.
        Assert.True(HomePage.ApprovalCardsDisagree(["a"], []));
        // A card left behind for an approval that is no longer pending is the other half: a click would answer nothing.
        Assert.True(HomePage.ApprovalCardsDisagree([], ["a"]));
        Assert.True(HomePage.ApprovalCardsDisagree(["a", "b"], ["a"]));
        Assert.True(HomePage.ApprovalCardsDisagree(["a"], ["a", "b"]));
    }
}
