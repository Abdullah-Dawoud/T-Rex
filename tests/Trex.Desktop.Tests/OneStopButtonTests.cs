using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 228: two controls named Stop on the same screen, and only one of them asked first. There is one Stop now, in the composer,
/// and it goes through the confirmation; the header carries nothing pressable.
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
    public void Only_the_composer_stops_and_it_asks_first()
    {
        // The one control moved to the composer (main's decision): the composer is always on screen and it is where the hand already is, and a
        // status line that carries an action is how a screen ends up with two of them. The header keeps the state word and the step count and
        // nothing pressable, so this asserts the rule in both directions.
        var header = Read("Pages", "LiveActivityHeader.cs");
        Assert.DoesNotContain("StopAsync", header);
        Assert.DoesNotContain("ConfirmStopAsync", header);
        Assert.DoesNotContain("Icons.Stop", header);
        Assert.DoesNotContain("StopVisible", header);

        var home = Read("Pages", "HomePage.cs");
        Assert.Contains("private async Task StopRunAsync()", home);
        Assert.Contains("if (!await Workspace.ConfirmStopAsync()) return;", home);
        Assert.Contains("AutomationProperties.SetName(stop, \"Stop this run\")", home);
        // One control, one word: no Pause beside the Stop.
        Assert.DoesNotContain("Pause this run", home);
        Assert.DoesNotContain("Resume this run", home);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
