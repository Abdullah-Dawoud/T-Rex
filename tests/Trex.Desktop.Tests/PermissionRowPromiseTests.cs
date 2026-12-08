using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A permission row may only promise what the host can keep. T-Rex intercepts the calls that go through its own tools; it does not see a command a
/// native agent runs in its own shell, at any access level.
/// </summary>
public sealed class PermissionRowPromiseTests
{
    [Fact]
    public void A_row_that_says_something_is_never_read_also_says_the_shell_is_not_intercepted()
    {
        foreach (var row in Trex.Desktop.Pages.PermissionsView.Items.Where(row => row.Help.Contains("never read", StringComparison.OrdinalIgnoreCase)))
            Assert.Contains("own shell", row.Help);
    }

    [Fact]
    public void A_row_that_says_trex_asks_before_each_one_names_what_that_covers()
    {
        foreach (var row in Trex.Desktop.Pages.PermissionsView.Items.Where(row => row.Help.Contains("asks before each", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.Contains("own tools", row.Help);
            Assert.Contains("own shell", row.Help);
        }
    }

    [Fact]
    public void The_always_confirmed_sentence_states_what_the_code_enforces_and_names_the_shell_exception()
    {
        var note = Trex.Desktop.Pages.PermissionsView.AlwaysConfirmedNote;
        // What is enforced: the classified effects, and the unclassified case approved one call at a time.
        Assert.Contains("payments", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("publishing", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("one call at a time", note, StringComparison.OrdinalIgnoreCase);
        // The promise nothing enforced: a named list of actions T-Rex has no classification for.
        Assert.DoesNotContain("account and security changes", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("changing passwords", note, StringComparison.OrdinalIgnoreCase);
        // The exception the rest of this screen states.
        Assert.Contains("own shell", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void No_row_states_a_gate_as_absolute()
    {
        foreach (var row in Trex.Desktop.Pages.PermissionsView.Items)
        {
            Assert.DoesNotContain("always asks", row.Help, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("asks T-Rex about anything else", row.Help, StringComparison.OrdinalIgnoreCase);
        }
    }
}
