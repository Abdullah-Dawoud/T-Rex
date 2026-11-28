using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexPortableProfileTests
{
    [Fact]
    public void Relocated_package_uses_sibling_data_outside_payload()
    {
        var root = Path.Combine(Path.GetTempPath(), "relocated-trex");
        Assert.Equal(Path.Combine(root, "T-Rex Data"), Program.ResolvePortableHome(Path.Combine(root, "application"), null));
        Assert.Equal(Path.Combine(root, "T-Rex Data"), Program.ResolvePortableHome(Path.Combine(root, "application") + Path.DirectorySeparatorChar, ""));
    }

    [Fact]
    public void Explicit_portable_profile_is_preserved_across_payload_relocation()
    {
        var profile = Path.Combine(Path.GetTempPath(), "trex-preserved-profile");
        Assert.Equal(profile, Program.ResolvePortableHome(Path.Combine(Path.GetTempPath(), "old"), profile));
        Assert.Equal(profile, Program.ResolvePortableHome(Path.Combine(Path.GetTempPath(), "new"), profile));
    }
}
