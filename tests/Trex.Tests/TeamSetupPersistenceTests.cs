using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>Choices and tool locations live in the profile folder, outside any release, so a new release finds them.</summary>
public class TeamSetupPersistenceTests
{
    [Fact]
    public void Dismissed_items_survive_a_new_start_on_the_same_profile()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-persist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new TrexCore(PlatformFactory.Create(root));
            first.Settings.HiddenRequirements.Add("video-cinematography/moviepy");
            first.Settings.DeferredRequirements.Add("graphic-design-photo/comfyui");
            first.Integrations.Decline("editly");
            first.SaveSettings(first.Settings);

            var second = new TrexCore(PlatformFactory.Create(root));
            Assert.Contains("video-cinematography/moviepy", second.Settings.HiddenRequirements);
            Assert.Contains("graphic-design-photo/comfyui", second.Settings.DeferredRequirements);
            Assert.True(second.Settings.Integrations["editly"].Declined);
            Assert.Empty(second.Integrations.RecommendedFor("video-cinematography").Where(view => view.Entry.Id == "editly"));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task A_located_program_is_saved_in_the_profile_and_found_again_after_a_restart()
    {
        var ffmpeg = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-find-" + Guid.NewGuid().ToString("N")))).Platform.FindExecutable("ffmpeg");
        if (ffmpeg is null) return; // nothing to point at on this computer
        var root = Path.Combine(Path.GetTempPath(), "trex-locate-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = new TrexCore(PlatformFactory.Create(root));
            var tool = ProductionTools.FindDefinition("ffmpeg")!;
            var check = await first.ProductionTools.UseExistingAsync("ffmpeg", ffmpeg, CancellationToken.None);
            Assert.True(check.Succeeded, check.Detail);
            Assert.True(File.Exists(Path.Combine(root, "runtimes", "production", "ffmpeg.location.json")), "the location is kept under the profile folder");

            var second = new TrexCore(PlatformFactory.Create(root));
            var status = second.ProductionTools.Inspect(tool);
            Assert.Equal("Saved executable", status.Source);
            var real = File.ResolveLinkTarget(ffmpeg, true)?.FullName ?? ffmpeg;
            Assert.Equal(Path.GetFullPath(real), status.Executable, ignoreCase: true);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_profile_inside_the_app_or_releases_folder_is_reported_because_a_new_release_would_not_find_it()
    {
        Assert.True(TrexCore.ProfileInsideAppFolder(Path.Combine(AppContext.BaseDirectory, "data")));
        Assert.True(TrexCore.ProfileInsideAppFolder(@"C:\Users\someone\repo\releases\Trex Data"));
        Assert.False(TrexCore.ProfileInsideAppFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Trex")));
        Assert.False(TrexCore.ProfileInsideAppFolder(Path.Combine(Path.GetTempPath(), "trex-tests", "home")));
    }
}
