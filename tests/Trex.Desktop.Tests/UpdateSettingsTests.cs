using Trex.Core.Updates;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The update section states what the signature check found, not a fixed sentence.</summary>
public sealed class UpdateSettingsTests
{
    private static UpdateInfo Info(ReleaseSignatureState state) =>
        new(state == ReleaseSignatureState.Verified, "1.0.0", "9.9.9", "", null, null, null, "") { SignatureState = state };

    [Fact]
    public void A_verified_release_is_never_described_as_unsigned()
    {
        // Before: the caption always read "Unsigned releases ...", whatever the check found.
        var caption = SettingsPage.SignatureCaption(Info(ReleaseSignatureState.Verified));
        Assert.Contains("Signature verified", caption);
        Assert.DoesNotContain("nsigned", caption);
    }

    [Theory]
    [InlineData(ReleaseSignatureState.Invalid, "does not match the T-Rex release key")]
    [InlineData(ReleaseSignatureState.Missing, "has no signature")]
    [InlineData(ReleaseSignatureState.NotChecked, "checked when you check for updates")]
    public void Each_signature_state_has_its_own_caption(ReleaseSignatureState state, string expected)
    {
        Assert.Contains(expected, SettingsPage.SignatureCaption(Info(state)));
        Assert.Contains("checked when you check for updates", SettingsPage.SignatureCaption(null));
    }

    [Fact]
    public void A_newer_release_this_computer_cannot_install_offers_the_release_page()
    {
        var info = new UpdateInfo(false, "1.0.0", "9.9.9", "", null, null, null, "") { ManualDownloadUrl = "https://github.com/Abdullah-Dawoud/T-rex/releases/tag/v9.9.9" };
        Assert.True(SettingsPage.UpdateOffersManualDownload(info));
        Assert.False(SettingsPage.UpdateOffersManualDownload(Info(ReleaseSignatureState.Verified)));
    }
}
