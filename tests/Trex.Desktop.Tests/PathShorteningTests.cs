using Avalonia.Headless.XUnit;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester found raw absolute paths on three surfaces in one sitting: the Details brief, the verification line ("Read
/// /home/sandbox/trex-demo/a1.txt (content: hello a1, 8 bytes).") and the agent's own message ("[#1] Created a1.txt in /home/sandbox/trex-demo
/// containing exactly one line..."). Shortening per surface is a losing game, so every readable string built through Kit goes through the
/// shortener in one place.
/// </summary>
public sealed class PathShorteningTests
{
    [AvaloniaFact]
    public void A_path_handed_to_a_readable_control_is_written_the_short_way()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var raw = $"Read {home}/trex-demo/a1.txt (content: hello a1, 8 bytes).";

        Assert.DoesNotContain(home, Kit.Readable(raw));
        Assert.StartsWith("Read ~/trex-demo/a1.txt", Kit.Readable(raw));

        // The controls themselves carry the shortened text, so no surface can print the raw one.
        Assert.DoesNotContain(home, Kit.Text(raw).Text ?? "");
        Assert.DoesNotContain(home, Kit.Selectable(raw).Text ?? "");
        // And a string that is already short is left alone.
        var shortOne = "~/trex-demo/a1.txt";
        Assert.Equal(shortOne, Kit.Readable(shortOne));
    }

    [AvaloniaFact]
    public void The_temporary_workspace_folder_id_never_reaches_a_readable_control()
    {
        // Details on a chat without a project: the brief and every tool line named the 32-character folder.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folder = $"{home}/.local/share/trex/workspaces/50a2000efcd44287973c99f0190b98d4";
        foreach (var raw in new[] { $"In {folder} create a file named r20a.txt containing exactly one line: hello r20a.", $"bash: ls -la {folder}", $"write: {folder}/r20a.txt" })
        {
            Assert.DoesNotContain("50a2000efcd4", Kit.Text(raw).Text ?? "");
            Assert.DoesNotContain("50a2000efcd4", Kit.Selectable(raw).Text ?? "");
            Assert.Contains("the temporary workspace folder", Kit.Selectable(raw).Text ?? "");
        }
    }

    [Fact]
    public void The_preview_badge_says_in_plain_words_what_the_file_is()
    {
        Assert.Equal("The finished file this chat made.", Trex.Desktop.Pages.WorkspacePanel.ModeTip("Final"));
        Assert.Equal("This file is still being written by the run that is going.", Trex.Desktop.Pages.WorkspacePanel.ModeTip("LIVE"));
        Assert.Contains("on the way", Trex.Desktop.Pages.WorkspacePanel.ModeTip("Checkpoint"));
        // No jargon words in a tip.
        foreach (var word in new[] { "Final", "LIVE", "Checkpoint", "Converted" })
            Assert.DoesNotContain(word, Trex.Desktop.Pages.WorkspacePanel.ModeTip(word));
    }
}
