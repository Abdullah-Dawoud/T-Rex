using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 133: a browser tab allowed HTTPS by URL policy alone, so turning the Browser or Network switch off did not stop
/// later navigation in a tab that was already open. Each navigation now checks the live switches.
/// </summary>
public sealed class WebTabSwitchTests
{
    private static readonly Uri Site = new("https://www.example.com/");
    private static readonly Uri Local = new("http://127.0.0.1:5173/");

    [Fact]
    public void With_network_off_a_web_tab_does_not_load_a_website_but_still_loads_this_computer()
    {
        Assert.Contains("Network switch is off", PreviewPolicy.WebTabRefusal(Site, browser: true, network: false));
        Assert.Null(PreviewPolicy.WebTabRefusal(Local, browser: true, network: false));
    }

    [Fact]
    public void With_browser_off_a_web_tab_loads_nothing()
    {
        Assert.Contains("Browser switch is off", PreviewPolicy.WebTabRefusal(Site, browser: false, network: true));
        Assert.Contains("Browser switch is off", PreviewPolicy.WebTabRefusal(Local, browser: false, network: true));
        Assert.Null(PreviewPolicy.WebTabRefusal(new Uri("about:blank"), browser: false, network: false));
    }

    [Fact]
    public void With_both_switches_on_the_url_policy_is_unchanged()
    {
        Assert.Null(PreviewPolicy.WebTabRefusal(Site, browser: true, network: true));
        Assert.Null(PreviewPolicy.WebTabRefusal(Local, browser: true, network: true));
        Assert.NotNull(PreviewPolicy.WebTabRefusal(new Uri("http://www.example.com/"), browser: true, network: true));
    }
}
