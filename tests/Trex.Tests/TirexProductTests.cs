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
    public void An_explicit_profile_folder_is_used_and_the_current_variable_wins()
    {
        var trex = Environment.GetEnvironmentVariable("TREX_HOME");
        var current = Environment.GetEnvironmentVariable("TIREX_HOME");
        try
        {
            Environment.SetEnvironmentVariable("TREX_HOME", null);
            Environment.SetEnvironmentVariable("TIREX_HOME", Path.Combine(Path.GetTempPath(), "tirex-isolated-test"));
            Assert.EndsWith("tirex-isolated-test", PlatformFactory.ProfileHome);
            Environment.SetEnvironmentVariable("TREX_HOME", Path.Combine(Path.GetTempPath(), "trex-isolated-test"));
            Assert.EndsWith("trex-isolated-test", PlatformFactory.ProfileHome);
        }
        finally { Environment.SetEnvironmentVariable("TREX_HOME", trex); Environment.SetEnvironmentVariable("TIREX_HOME", current); }
    }
}

