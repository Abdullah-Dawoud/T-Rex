using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The three surfaces that tell a person where their keys are kept: a page intro, the note beside a key field, and a field label. They all
/// read one store state, and on a computer without a keyring none of them may claim the operating system protects the keys.
/// </summary>
public sealed class SecureStoreWordingTests
{
    [Fact]
    public void With_a_keyring_every_form_says_the_system_store()
    {
        Assert.Contains("system's secure key store", SecureStoreWording.Sentence(true));
        Assert.Contains("system key store", SecureStoreWording.FieldNote(true));
        Assert.Contains("system key store", SecureStoreWording.Label(true));
    }

    [Fact]
    public void With_no_keyring_no_form_claims_the_system_store()
    {
        Assert.DoesNotContain("system's secure key store", SecureStoreWording.Sentence(false));
        Assert.DoesNotContain("system key store", SecureStoreWording.FieldNote(false));
        Assert.DoesNotContain("system key store", SecureStoreWording.Label(false));
    }

    [Fact]
    public void With_no_keyring_every_form_says_the_store_is_not_encrypted()
    {
        Assert.Contains("not encrypted", SecureStoreWording.Sentence(false));
        Assert.Contains("not encrypted", SecureStoreWording.FieldNote(false));
        Assert.Contains("not encrypted", SecureStoreWording.Label(false));
    }

    [Fact]
    public void The_page_intro_reads_the_same_wording_as_the_other_two()
    {
        Assert.Equal(SecureStoreWording.Sentence(true), Trex.Desktop.Pages.SkillsPage.KeyStoreSentence(true));
        Assert.Equal(SecureStoreWording.Sentence(false), Trex.Desktop.Pages.SkillsPage.KeyStoreSentence(false));
    }
}
