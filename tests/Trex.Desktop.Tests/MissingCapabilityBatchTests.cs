using Trex.Core.Orchestration;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 73: a first request with Full Access off could open up to four permission dialogs in a row, one per
/// missing capability. The permissions now arrive as one list with one allow button.
/// </summary>
public sealed class MissingCapabilityBatchTests
{
    private static MissingCapability Item(RecoveryKind fix, string title) => new(NeededCapability.ReadProject, title, title + " detail", fix);

    [Fact]
    public void The_summary_names_every_capability_in_plain_words()
    {
        var summary = MainWindow.MissingSummary([
            Item(RecoveryKind.AllowFileChanges, "Read files"),
            Item(RecoveryKind.EnableCommands, "Run commands"),
            Item(RecoveryKind.EnableNetwork, "Network"),
        ]);
        Assert.Equal("This request needs: read and change files, run commands, network.", summary);
    }

    [Fact]
    public void A_repeated_capability_is_named_once()
    {
        var summary = MainWindow.MissingSummary([
            Item(RecoveryKind.EnableCommands, "Run commands"),
            Item(RecoveryKind.EnableCommands, "Run commands for a tool"),
        ]);
        Assert.Equal("This request needs: run commands.", summary);
    }
}
