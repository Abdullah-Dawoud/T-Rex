using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A provider writes colour codes into its output, and they were stored in a chat's reason and drawn on screen as "[93m[1m[0m".
/// </summary>
public sealed class OutcomeTextTests
{
    [Fact]
    public void Terminal_control_characters_never_reach_the_reader()
    {
        var session = new Session { Status = SessionStatus.ExecutionReview };
        var stored = "\u001b[93m\u001b[1m\u001b[0mpermission requested: external_directory (/tmp/x/*); auto-rejecting";

        var shown = OutcomeText.Reason(session, stored);

        Assert.DoesNotContain('\u001b', shown);
        Assert.Contains("permission requested", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void The_old_instruction_is_replaced_by_the_state()
    {
        var session = new Session { Status = SessionStatus.ExecutionReview };
        session.RecoveryCheckpoints.Add(new() { WriteInspectionRequired = true });

        var shown = OutcomeText.Reason(session, "Your message is saved. Select an agent with enforced read-only access for a provider answer. Files remain available.");

        Assert.Equal("This chat recorded changes that were never checked, so its next message is saved instead of run.", shown);
    }
}
