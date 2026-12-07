using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 122: every Antigravity model parsed from 'agy models' was recorded as able to see images, a capability the command
/// does not report. The capability is now unknown (null) unless reported, so the picker does not claim it and image routing prefers a
/// model known to see images.
/// </summary>
public sealed class AntigravityVisionTests
{
    [Fact]
    public void A_model_with_no_reported_capability_is_unknown_and_not_labelled_as_seeing_images()
    {
        var models = AntigravityAdapter.ParseModels("example-flash\tExample Flash\nexample-pro\tExample Pro\n");

        Assert.Equal(2, models.Count);
        Assert.All(models, model => Assert.Null(model.Vision));
        Assert.All(models, model => Assert.DoesNotContain("sees images", model.Facts, StringComparison.Ordinal));
    }

    [Fact]
    public void An_image_request_prefers_a_model_known_to_see_images_over_an_unknown_one()
    {
        using var box = new Sandbox("antigravity-vision");
        var runner = new Trex.Core.Runtime.ProcessRunner(box.Platform);
        var unknown = new TeamMember(new AntigravityAdapter(runner, box.Platform), "example-flash", null, false, PrivacyKind.Cloud) { VisionModel = null };
        var seeing = new TeamMember(new AntigravityAdapter(runner, box.Platform), "example-vision", null, false, PrivacyKind.Cloud) { VisionModel = true };
        var intent = new RequestIntent(RequestKind.Question, NeededCapability.ReadProject | NeededCapability.ImageInput, "Fixture");

        var chosen = new Router(new Trex.Core.Settings.TrexSettings()).ChooseLeader([unknown, seeing], Trex.Core.Settings.RoutingPreset.Balanced, "auto", intent);

        Assert.Same(seeing, chosen);
    }
}
