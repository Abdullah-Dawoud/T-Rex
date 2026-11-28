using System.Text.Json;
using Trex.Core.Memory;
using Trex.Core.Runtime;
namespace Trex.Tests;
public sealed class MemoryProviderTests
{
    [Fact]
    public async Task Gemini_selected_project_directory_reads_current_jsonl_patches_without_reasoning()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-gemini-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var chats = Path.Combine(root, "chats"); Directory.CreateDirectory(chats);
        var hash = GeminiLocalHistoryReader.ProjectHash(root);
        await File.WriteAllTextAsync(Path.Combine(chats, "session-fixture.jsonl"), "{\"sessionId\":\"s\",\"projectHash\":\"" + hash + "\",\"startTime\":\"2026-10-21T00:00:00Z\"}\n" + """
            {"id":"u","type":"user","timestamp":"2026-10-21T00:00:01Z","content":"question"}
            {"id":"a","type":"gemini","timestamp":"2026-10-21T00:00:02Z","content":"partial","thoughts":[{"text":"hidden"}]}
            {"$patch":{"id":"a","content":[{"text":"answer"}]}}
            {"$set":{"lastUpdated":"2026-10-21T00:00:03Z"}}
            """);
        var reader = new GeminiLocalHistoryReader(chats); var page = await reader.ListAsync(root); Assert.Single(page.Sessions);
        var chat = await reader.ReadAsync(page.Sessions.Single(), root); Assert.Equal("answer", chat.Messages.Last().Text);
        Assert.DoesNotContain("hidden", JsonSerializer.Serialize(chat));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.ReadAsync(page.Sessions.Single(), Path.Combine(root, "other")));
    }

    [Fact]
    public async Task Codex_paginated_history_reads_all_turn_and_item_pages()
    {
        var calls = new List<string>();
        Task<JsonElement> Rpc(string method, object parameters, CancellationToken token)
        {
            calls.Add(method); var json = method switch
            {
                "thread/read" => """{"thread":{"id":"thread","cwd":"C:/project","historyMode":"paginated","turns":[]}}""",
                "thread/turns/list" => """{"data":[{"id":"t"}],"nextCursor":null}""",
                _ => """{"data":[{"turnId":"t","item":{"id":"a","type":"agentMessage","text":"answer"}}],"nextCursor":null}"""
            };
            return Task.FromResult(JsonDocument.Parse(json).RootElement.Clone());
        }
        var chat = await new CodexHistoryReader(Rpc).ReadAsync(new("thread", "task", "C:/project", DateTimeOffset.UnixEpoch, "visible"), "C:/project");
        Assert.Single(chat.Messages); Assert.Equal(new[] { "thread/read", "thread/turns/list", "thread/items/list" }, calls);
    }
    [Fact]
    public async Task Codex_lists_pages_with_project_filter_and_reads_without_resume()
    {
        var calls = new List<string>();
        Task<JsonElement> Rpc(string method, object parameters, CancellationToken token)
        {
            calls.Add(method);
            var json = method == "thread/list" ? """{"data":[{"id":"thread","cwd":"C:/project","preview":"task","createdAt":1}],"nextCursor":null}"""
                : """{"thread":{"id":"thread","cwd":"C:/project","preview":"task","createdAt":1,"turns":[{"id":"t","items":[{"id":"u","type":"userMessage","content":[{"type":"text","text":"question"}]},{"id":"a","type":"agentMessage","text":"answer"}]}]}}""";
            return Task.FromResult(JsonDocument.Parse(json).RootElement.Clone());
        }
        var reader = new CodexHistoryReader(Rpc);
        var page = await reader.ListAsync("C:/project"); Assert.Single(page.Sessions);
        var chat = await reader.ReadAsync(page.Sessions[0], "C:/project"); Assert.Equal(2, chat.Messages.Count);
        Assert.Equal(new[] { "thread/list", "thread/read" }, calls);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.ReadAsync(page.Sessions[0], "C:/other"));
    }
    [Fact]
    public async Task OpenCode_uses_fixed_list_export_arguments_and_rejects_wrong_directory()
    {
        var calls = new List<string>();
        Task<ProcessResult> Run(ProcessRequest request, CancellationToken token)
        {
            calls.Add(string.Join(' ', request.Arguments));
            return Task.FromResult(new ProcessResult { Outcome = ProcessOutcome.Ok, Stdout = """[{"id":"ses_one","title":"task","directory":"C:/project","created":1000}]""" });
        }
        var reader = new OpenCodeHistoryReader("C:/opencode.exe", Run);
        var page = await reader.ListAsync("C:/project"); Assert.Single(page.Sessions);
        Assert.Equal("session list --max-count 100 --format json", calls.Single());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.ReadAsync(page.Sessions[0], "C:/other"));
        Assert.Single(calls);
    }
    [Fact]
    public async Task Selected_zip_entries_are_streamed_without_extraction_and_reject_traversal()
    {
        var file = Path.Combine(Path.GetTempPath(), "tirex-archive-" + Guid.NewGuid() + ".zip");
        using (var archive = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create))
        { using var w = new StreamWriter(archive.CreateEntry("conversations.json").Open()); w.Write("[]"); }
        var entries = MemoryExportArchive.List(file); Assert.Equal("conversations.json", entries.Single().Name);
        using var content = await MemoryExportArchive.OpenSelectedAsync(file, "conversations.json");
        using var reader = new StreamReader(content); Assert.Equal("[]", await reader.ReadToEndAsync());
        var bad = Path.Combine(Path.GetTempPath(), "tirex-archive-" + Guid.NewGuid() + ".zip");
        using (var archive = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create)) archive.CreateEntry("../conversations.json");
        Assert.Throws<ArgumentException>(() => MemoryExportArchive.List(bad));
    }
}
