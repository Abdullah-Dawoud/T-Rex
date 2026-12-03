using Trex.Core;
using Trex.Core.Platform;

namespace Trex.Tests;

public sealed class TirexProductTests
{
    [Fact]
    public void Product_has_new_name_without_changing_repository_identity()
    {
        Assert.Equal("Trex", TrexInfo.ProductName);
        Assert.Equal("T-Rex", TrexInfo.DisplayName);
        Assert.Equal("Abdullah-Dawoud/T-rex", TrexInfo.Repository);
    }

    [Fact]
    public void Explicit_Tirex_profile_wins_and_legacy_profile_remains_compatible()
    {
        var old = Environment.GetEnvironmentVariable("AGEX_HOME");
        var current = Environment.GetEnvironmentVariable("TIREX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("AGEX_HOME", Path.Combine(Path.GetTempPath(), "agex-compat-test"));
            Environment.SetEnvironmentVariable("TIREX_HOME", Path.Combine(Path.GetTempPath(), "tirex-isolated-test"));
            Assert.EndsWith("tirex-isolated-test", PlatformFactory.Create().Paths.DataRoot);
            Environment.SetEnvironmentVariable("TIREX_HOME", null);
            Assert.EndsWith("agex-compat-test", PlatformFactory.Create().Paths.DataRoot);
        }
        finally { Environment.SetEnvironmentVariable("AGEX_HOME", old); Environment.SetEnvironmentVariable("TIREX_HOME", current); }
    }
}

