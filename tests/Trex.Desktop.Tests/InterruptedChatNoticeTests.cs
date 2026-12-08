using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 237: TrexCore and Workspace recorded the chat that was working when the app stopped, and no screen read it.
/// After a crash the person opened to a silent chat with no idea that work had been cut off or that files may be
/// half-written.
/// </summary>
public sealed class InterruptedChatNoticeTests
{
    [Fact]
    public void The_notice_appears_for_a_chat_that_was_cut_off()
    {
        Assert.True(HomePage.ShowInterruptedNotice("session-42", currentSession: null));
        Assert.True(HomePage.ShowInterruptedNotice("session-42", currentSession: "session-7"));
    }

    [Fact]
    public void The_notice_stays_quiet_when_nothing_was_cut_off_or_that_chat_is_open()
    {
        Assert.False(HomePage.ShowInterruptedNotice("", currentSession: null));
        Assert.False(HomePage.ShowInterruptedNotice("session-42", currentSession: "session-42"));
    }

    [Fact]
    public void The_notice_says_what_happened_to_the_files_and_opens_the_chat()
    {
        Assert.Equal("This chat was interrupted while working. Files it had written are kept.", HomePage.InterruptedNoticeText);
        var page = Read("Pages", "HomePage.cs");
        Assert.Contains("Kit.Button(\"Open that chat\"", page);
        Assert.Contains("Workspace.ClearUnfinishedSession()", page);
        Assert.Contains("RefreshInterrupted()", page);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
