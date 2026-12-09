using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Item 165: the scanner's install error was written into a caption inside the details panel, so folding the panel took the only evidence of the
/// failure with it and the Tools card went back to saying "Not installed". The failure is now kept on the tool, read by the row, and cleared by a
/// retry that works.
/// </summary>
public class ScannerInstallFailureTests
{
    private const string Sentence = "Install cisco-ai-skill-scanner==2.3.2 (locked) failed: This package needs a Python T-Rex could not provide; T-Rex used Python 3.10.12.";

    private static IReadOnlyList<ToolRow> Rows(Trex.Core.TrexCore core) =>
        ToolsCatalog.Build(core, CapabilityHub.Build(core, [], [], null, false, useProfileTeam: false), null);

    private static ToolRow Scanner(Trex.Core.TrexCore core) =>
        Rows(core).Single(row => row.Id == "extension:" + ToolsCatalog.ScannerId);

    [Fact]
    public void A_failed_scanner_install_is_still_on_the_tools_card_after_the_panel_closes()
    {
        using var sandbox = new Sandbox("scanner-install-failure");
        var before = Scanner(sandbox.Core());
        Assert.Equal(ToolStatus.Available, before.Status);
        Assert.Equal("Not installed", before.StatusText);
        Assert.False(before.Failed);

        // What the panel's catch does, then the panel object is gone: a new core reads the settings the panel saved.
        var panel = sandbox.Core();
        panel.Settings.ToolInstallFailures[ToolsCatalog.ScannerId] = Sentence;
        panel.SaveSettings(panel.Settings);

        var reopened = Scanner(sandbox.Core());
        Assert.Equal(ToolStatus.Attention, reopened.Status);
        Assert.True(reopened.Failed);
        Assert.Equal("Install failed · " + Sentence, reopened.StatusText);

        // A retry that works clears it.
        var retried = sandbox.Core();
        retried.Settings.ToolInstallFailures.Remove(ToolsCatalog.ScannerId);
        retried.SaveSettings(retried.Settings);
        var cleared = Scanner(sandbox.Core());
        Assert.Equal(ToolStatus.Available, cleared.Status);
        Assert.False(cleared.Failed);
        Assert.Equal("Not installed", cleared.StatusText);
    }
}
