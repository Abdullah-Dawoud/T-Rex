using Trex.Core.Memory;
using Trex.Core;

namespace Trex.Tests;

public sealed class MemoryImportReviewTests
{
    [Theory]
    [InlineData("[{\"mapping\":{},\"current_node\":null}]", "chatgpt")]
    [InlineData("{\"info\":{\"id\":\"x\"},\"messages\":[]}", "opencode")]
    [InlineData("{\"type\":\"session_meta\",\"payload\":{\"id\":\"x\"}}\n", "codex")]
    public void Detects_supported_shapes_without_filename_guessing(string json, string provider)
        => Assert.Equal(provider, MemoryImportReview.Detect(json));

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"provider\":\"claude\",\"messages\":[]}")]
    public void Unknown_and_ambiguous_formats_are_not_claimed_supported(string json)
        => Assert.Throws<ArgumentException>(() => MemoryImportReview.Detect(json));

    [Fact]
    public async Task Preview_has_no_writes_and_changed_file_cannot_be_confirmed()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-preview-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var store = new MemoryStore(Path.Combine(root, "memory.db")); var project = store.Project(root); var grant = MemoryGrant.User(project.Id);
        var file = Path.Combine(root, "conversations.json");
        var chat = """[{"id":"one","title":"Decision","current_node":"n","mapping":{"n":{"parent":null,"message":{"id":"m","author":{"role":"user"},"content":{"parts":["We decided to keep local storage."]}}}}}]""";
        await File.WriteAllTextAsync(file, chat);
        var preview = await MemoryImportReview.PreviewAsync(file, store);
        Assert.Single(preview.Conversations); Assert.Empty(new MemoryIngestion(store).Search(grant, "storage"));
        Assert.Null(preview.Conversations[0].SuggestedProject);
        await File.AppendAllTextAsync(file, " ");
        await Assert.ThrowsAsync<InvalidOperationException>(() => MemoryImportReview.ImportAsync(preview, store, grant, false));
        Assert.Empty(new MemoryIngestion(store).Search(grant, "storage"));
    }

    [Fact]
    public void Project_suggestions_require_path_boundaries_not_prefix_substrings()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-path-boundary-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var store = new MemoryStore(Path.Combine(root, "memory.db"));
        var project = store.Project(Path.Combine(root, "pay"));
        ImportedConversation Conversation(string text) => new("chatgpt", "one", "Source", DateTimeOffset.UnixEpoch, [new("m", "user", text, null)]);
        var ingestion = new MemoryIngestion(store);
        Assert.Null(ingestion.SuggestProject(Conversation(project.Path + "ment")));
        Assert.Null(ingestion.SuggestProject(Conversation("unrelated-prefix" + project.Path)));
        Assert.Equal(project.Id, ingestion.SuggestProject(Conversation("Project: `" + project.Path + "`")));
        Assert.Equal(project.Id, ingestion.SuggestProject(Conversation(Path.Combine(project.Path, "source.cs"))));
    }
}
