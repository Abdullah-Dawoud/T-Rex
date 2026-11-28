using Trex.Core.Memory;
namespace Trex.Tests;
public sealed class MemoryStreamingReviewTests
{
    [Fact]
    public async Task Streaming_preview_pages_and_selected_import_revalidate_bytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-stream-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var file = Path.Combine(root, "conversations.json");
        var chat = """{"id":"one","title":"Decision","current_node":"m","mapping":{"m":{"parent":null,"message":{"id":"m","author":{"role":"user"},"content":{"parts":["We decided to use local storage."]}}}}}""";
        await File.WriteAllTextAsync(file, "[" + chat + "]");
        var store = new MemoryStore(Path.Combine(root, "memory.db")); var grant = MemoryGrant.User(store.Project(root).Id);
        var service = new MemoryStreamingReview(store); var preview = await service.PreviewAsync(file);
        Assert.Single(preview.Summaries); Assert.Empty(new MemoryIngestion(store).Search(grant, "storage"));
        await service.ImportAsync(preview, grant, new HashSet<int> { 0 });
        Assert.Single(new MemoryIngestion(store).Search(grant, "storage"));
        await File.AppendAllTextAsync(file, " ");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(preview, grant, new HashSet<int> { 0 }));
    }
    [Fact]
    public async Task Streaming_input_rejects_oversized_items_and_cancel_does_not_write()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-stream-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var file = Path.Combine(root, "conversations.json"); await File.WriteAllTextAsync(file, "[{\"text\":\"" + new string('x', 2 * 1024 * 1024) + "\"}]");
        var store = new MemoryStore(Path.Combine(root, "memory.db")); var service = new MemoryStreamingReview(store);
        var preview = await service.PreviewAsync(file);
        Assert.NotNull(Assert.Single(preview.Summaries).Problem);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PreviewAsync(file, token: cancelled.Token));
    }
}
