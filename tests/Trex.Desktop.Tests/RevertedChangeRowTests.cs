using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The changes surface said "Modified" for a file an undo had just put back. It says "Reverted" now.</summary>
public sealed class RevertedChangeRowTests
{
    [Fact]
    public void The_changes_surface_shows_a_file_put_back_as_reverted()
    {
        var session = new Session { Id = "s", Request = "change two files" };
        session.Changes =
        [
            new FileChange { Path = "src/a.cs", Kind = "modified", Added = 3, Removed = 1 },
            new FileChange { Path = "src/b.cs", Kind = "modified", Added = 1, Removed = 0 },
        ];
        ConversationRewind.MarkReverted(session, ["src/a.cs"]);

        var rows = HomePage.ChangeRows(session);

        Assert.Equal("Reverted", rows[0].Status);
        Assert.Equal("Modified", rows[1].Status);
        Assert.Equal("src/a.cs", rows[0].Path);
    }
}
