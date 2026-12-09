using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>A second request in a chat was titled "Revise the existing editable project. Reuse completed work and change only wh..." instead of what the person typed.</summary>
public sealed class RevisionTitleTests
{
    [Fact]
    public void A_revision_request_is_titled_by_the_persons_words_not_the_instruction_in_front_of_them()
    {
        var request = RevisionRequest.Prefix + "create a file named r20b.txt with one line: hello r20b";
        Assert.Equal("create a file named r20b.txt with one line: hello r20b", SessionStore.MakeTitle(request));
    }

    [Fact]
    public void A_plain_request_keeps_its_first_line_and_an_empty_revision_has_a_plain_name()
    {
        Assert.Equal("Write a two-line poem", SessionStore.MakeTitle("Write a two-line poem\nmore detail"));
        Assert.Equal("Request revision", SessionStore.MakeTitle(RevisionRequest.Prefix));
    }
}

public sealed class SavedRevisionTitleTests
{
    [Fact]
    public void A_chat_saved_with_the_revision_sentence_as_its_title_is_listed_by_the_persons_words()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-title-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SessionStore(root);
            var session = new Session { Id = "old1", Request = RevisionRequest.Prefix + "add a fourth line", Title = "Revise the existing editable project. Reuse completed work and change only wh..." };
            store.Save(session);
            var listed = store.List(null).Single(item => item.Id == "old1");
            Assert.Equal("add a fourth line", listed.Title);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
