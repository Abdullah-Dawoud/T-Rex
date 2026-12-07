using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 80: TargetKind.PrivateNetwork was computed but no caller used it, and an IPv4-mapped private address
/// (::ffff:192.168.1.10) was classified Public. Mapped addresses now classify by the IPv4 address they carry, and agents get local-network
/// guidance for private targets instead of being pointed at web search alone.
/// </summary>
public sealed class PrivateNetworkTargetTests
{
    [Theory]
    [InlineData("http://[::ffff:192.168.1.10]/", TargetKind.PrivateNetwork)]
    [InlineData("http://[::ffff:10.0.0.5]:8080/status", TargetKind.PrivateNetwork)]
    [InlineData("http://[::ffff:127.0.0.1]:3000/", TargetKind.Loopback)]
    [InlineData("http://[::ffff:8.8.8.8]/", TargetKind.Public)]
    [InlineData("http://192.168.1.10/", TargetKind.PrivateNetwork)]
    [InlineData("https://example.com/", TargetKind.Public)]
    public void Addresses_classify_by_where_they_point_including_the_mapped_form(string url, TargetKind expected) =>
        Assert.Equal(expected, LocalTargets.Classify(new Uri(url)));

    [Fact]
    public void A_request_aimed_at_a_private_address_gets_the_local_network_guidance()
    {
        var intent = RequestClassifier.Classify("Check the status page at http://192.168.1.10:8080/status and tell me what it says");
        var target = Assert.Single(intent.Targets);
        Assert.Equal(TargetKind.PrivateNetwork, target.Kind);
        var note = LocalTargets.LocalNetworkNote(intent.Targets);
        Assert.Contains("http://192.168.1.10:8080 is on the user's local network", note, StringComparison.Ordinal);
        Assert.Contains("web search cannot reach it", note, StringComparison.Ordinal);
        Assert.Equal("", LocalTargets.LocalNetworkNote([(new Uri("https://example.com/"), TargetKind.Public)]));
    }
}
