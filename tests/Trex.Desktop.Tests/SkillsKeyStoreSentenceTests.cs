using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The Skills page intro and where keys are actually kept. Two surfaces describe one store: this intro and Settings, Privacy &amp; Security.
/// The intro used to promise the system key store on every machine, so on a computer with no keyring the page promised something its own
/// settings page contradicted. Both now read the same store state, and the sentence says which case is true here.
/// </summary>
public sealed class SkillsKeyStoreSentenceTests
{
    [Fact]
    public void With_a_system_keyring_the_sentence_says_so()
    {
        Assert.Equal("Account keys are kept in the system's secure key store.", SkillsPage.KeyStoreSentence(true));
    }

    [Fact]
    public void With_no_keyring_the_sentence_says_the_store_is_not_encrypted()
    {
        var sentence = SkillsPage.KeyStoreSentence(false);

        Assert.Contains("not encrypted", sentence);
        Assert.Contains("no system keyring", sentence);
        Assert.DoesNotContain("system's secure key store", sentence);
    }

    [Fact]
    public void The_intro_carries_whichever_form_is_true_on_this_machine()
    {
        Assert.Contains(SkillsPage.KeyStoreSentence(true), SkillsPage.Intro(true));
        Assert.Contains(SkillsPage.KeyStoreSentence(false), SkillsPage.Intro(false));
        Assert.DoesNotContain("secure key store", SkillsPage.Intro(false));
    }

    [Fact]
    public void The_two_forms_are_not_the_same_sentence()
    {
        Assert.NotEqual(SkillsPage.KeyStoreSentence(true), SkillsPage.KeyStoreSentence(false));
    }

    /// <summary>
    /// The tester's finding: the page said the store is not encrypted, in a grey line, with no consequence and nothing to
    /// do about it. A warning a person cannot act on teaches them to ignore warnings.
    /// </summary>
    [Fact]
    public void An_unencrypted_store_states_the_consequence_and_offers_one_action()
    {
        Assert.Equal("", SkillsPage.KeyStoreConsequence(osProtected: true));
        var consequence = SkillsPage.KeyStoreConsequence(osProtected: false);
        Assert.Contains("can read those keys", consequence);
        Assert.True(SkillsPage.KeyStoreAction.Length > 0);
        Assert.Contains("folder", SkillsPage.KeyStoreAction);
    }
}
