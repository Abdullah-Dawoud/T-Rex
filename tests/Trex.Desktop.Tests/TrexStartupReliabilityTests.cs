using Trex.Desktop;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexStartupReliabilityTests
{
    [Fact]
    public void Profile_identity_normalizes_equivalent_paths_and_separates_profiles()
    {
        var profile = Path.Combine(Path.GetTempPath(), "trex-startup-profile");
        Assert.Equal(DesktopInstance.Identity(profile), DesktopInstance.Identity(Path.Combine(profile, ".") + Path.DirectorySeparatorChar));
        Assert.NotEqual(DesktopInstance.Identity(profile), DesktopInstance.Identity(profile + "-other"));
        if (OperatingSystem.IsWindows()) Assert.Equal(DesktopInstance.Identity(profile), DesktopInstance.Identity(profile.ToUpperInvariant()));
        Assert.Equal(DesktopInstance.Identity(null), DesktopInstance.Identity(""));
        Assert.Equal(DesktopInstance.Identity(null), DesktopInstance.Identity("  "));
    }

    [Fact]
    public async Task Activation_requires_host_acknowledgment_not_only_a_pipe_connection()
    {
        var pipe = "trex-ack-test-" + Guid.NewGuid().ToString("N");
        using var cancel = new CancellationTokenSource();
        var server = DesktopInstance.ListenAsync(pipe, () => Task.FromResult(false), cancel.Token);
        Assert.False(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromSeconds(3)));
        cancel.Cancel(); await server;
        Assert.False(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task Acknowledged_activation_can_repeat_and_server_cancels_cleanly()
    {
        var pipe = "trex-ack-test-" + Guid.NewGuid().ToString("N"); var count = 0;
        using var cancel = new CancellationTokenSource();
        var server = DesktopInstance.ListenAsync(pipe, () => { Interlocked.Increment(ref count); return Task.FromResult(true); }, cancel.Token);
        Assert.True(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromSeconds(3)));
        Assert.True(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromSeconds(3)));
        Assert.Equal(2, count); cancel.Cancel(); await server;
    }

    [Fact]
    public async Task One_activation_callback_failure_does_not_disable_future_launches()
    {
        var pipe = "trex-ack-test-" + Guid.NewGuid().ToString("N"); var count = 0;
        using var cancel = new CancellationTokenSource();
        var server = DesktopInstance.ListenAsync(pipe, () => ++count == 1 ? throw new InvalidOperationException("fixture failure") : Task.FromResult(true), cancel.Token);
        Assert.False(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromSeconds(3)));
        Assert.True(await DesktopInstance.ActivateAsync(pipe, TimeSpan.FromSeconds(3)));
        cancel.Cancel(); await server;
    }
}
