using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 228: two controls named Stop on the same screen, and only one of them asked first. There is now one Stop,
/// in the header, and it goes through the confirmation; the composer offers Pause.
/// </summary>
public sealed class OneStopButtonTests
{
    [Fact]
    public void Stopping_without_a_window_to_ask_does_not_block()
    {
        var root = Path.Combine(Path.GetTempPath(), "one-stop-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core);
        try { Assert.True(workspace.ConfirmStopAsync().GetAwaiter().GetResult()); }
        finally { workspace.Shutdown(); }
    }

    [Fact]
    public void Only_the_header_stops_and_it_asks_first()
    {
        var header = Read("Pages", "LiveActivityHeader.cs");
        Assert.Contains("StopAsync()", header);
        Assert.Contains("ConfirmStopAsync()", header);
        Assert.DoesNotContain("() => _workspace.Cancel()", header);

        var home = Read("Pages", "HomePage.cs");
        // Finding 74 later made this control toggle, so its name depends on the run's state.
        Assert.Contains("AutomationProperties.SetName(pause, paused ? \"Resume this run\" : \"Pause this run\")", home);
        Assert.DoesNotContain("AutomationProperties.SetName(stop, \"Stop\")", home);
        Assert.DoesNotContain("Workspace.Cancel();\n            }, \"round\", Icons.Stop", home);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
