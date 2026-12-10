using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// The macOS keychain is one store for the whole login while a profile is one folder, so the service name is the only thing that keeps two
/// profiles apart: the default profile keeps the name every release has used, and any other profile gets its own. The store itself needs macOS,
/// but the name it is keyed by does not.
/// </summary>
public sealed class KeychainScopeTests
{
    [Fact]
    public void The_default_profile_keeps_the_service_name_releases_have_always_used()
    {
        Assert.Equal(MacPlatformService.KeychainService, MacPlatformService.KeychainServiceFor(PlatformFactory.DefaultMacDataRoot));
        // Written with a trailing separator or a doubled one, it is still the same folder.
        Assert.Equal(MacPlatformService.KeychainService, MacPlatformService.KeychainServiceFor(Path.TrimEndingDirectorySeparator(PlatformFactory.DefaultMacDataRoot) + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Two_profiles_in_one_login_do_not_share_a_keychain_service()
    {
        var first = MacPlatformService.KeychainServiceFor(Path.Combine(Path.GetTempPath(), "trex-profile-one"));
        var second = MacPlatformService.KeychainServiceFor(Path.Combine(Path.GetTempPath(), "trex-profile-two"));
        Assert.NotEqual(MacPlatformService.KeychainService, first);
        Assert.NotEqual(MacPlatformService.KeychainService, second);
        Assert.NotEqual(first, second);
        Assert.StartsWith(MacPlatformService.KeychainService + ":", first);
    }

    [Fact]
    public void The_same_profile_keeps_the_same_service_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-profile-stable");
        // A relaunch has to find the secrets the last one stored, and two spellings of one folder are one profile.
        Assert.Equal(MacPlatformService.KeychainServiceFor(root), MacPlatformService.KeychainServiceFor(root));
        Assert.Equal(MacPlatformService.KeychainServiceFor(root), MacPlatformService.KeychainServiceFor(Path.Combine(root, "nested", "..")));
    }
}
