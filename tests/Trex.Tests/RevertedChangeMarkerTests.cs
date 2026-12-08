using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// After an undo the files are back but the session still listed them as changed, so the changes surface, the exported summary and anything
/// reading the list told the user their files differed when they did not. The rows are marked instead of cleared: the record of what the turn
/// did is what memory recording and artifact lists read.
/// </summary>
public sealed class RevertedChangeMarkerTests
{
    private static Session Session()
    {
        var session = new Session { Id = "s", Request = "change two files", Title = "Change two files" };
        session.Changes =
        [
            new FileChange { Path = "src/a.cs", Kind = "modified", Added = 3, Removed = 1 },
            new FileChange { Path = "src/b.cs", Kind = "modified", Added = 1, Removed = 0 },
        ];
        return session;
    }

    [Fact]
    public void An_undone_file_reads_as_reverted_and_keeps_what_the_turn_did()
    {
        var session = Session();

        var marked = ConversationRewind.MarkReverted(session, ["src/a.cs"]);

        Assert.Equal(1, marked);
        Assert.True(session.Changes[0].Reverted);
        Assert.Equal("modified", session.Changes[0].Kind); // the record of the turn survives
        Assert.Equal(3, session.Changes[0].Added);
        Assert.False(session.Changes[1].Reverted);         // a file the undo did not put back still reads as changed
    }

    [Fact]
    public void The_exported_summary_says_which_files_were_reverted()
    {
        var session = Session();
        ConversationRewind.MarkReverted(session, ["src/a.cs"]);

        var markdown = SessionStore.ExportMarkdown(session);

        Assert.Contains("- reverted: src/a.cs", markdown);
        Assert.Contains("- modified: src/b.cs", markdown);
    }

    [Fact]
    public void A_renamed_file_is_marked_through_its_old_name()
    {
        var session = new Session { Id = "r", Request = "rename" };
        session.Changes = [new FileChange { Path = "b.cs", Kind = "renamed", OldPath = "a.cs" }];

        Assert.Equal(1, ConversationRewind.MarkReverted(session, ["a.cs"]));
        Assert.True(session.Changes[0].Reverted);
    }
}
