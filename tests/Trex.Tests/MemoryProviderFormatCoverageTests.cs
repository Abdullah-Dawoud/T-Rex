using Trex.Core.Memory;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>Synthetic unversioned shape coverage; these tests do not certify installed provider versions.</summary>
public sealed class MemoryProviderFormatCoverageTests
{
    [Fact]
    public async Task Claude_helper_shape_reads_selected_main_transcript_without_query_or_resume()
    {
        using var box = new Sandbox(); var module = Path.Combine(box.Root, "sdk.mjs"); await File.WriteAllTextAsync(module, "// Fixture path; no module is executed.");
        const string session = "11111111-1111-1111-1111-111111111111";
        var operations = new List<string>();
        Task<ProcessResult> Run(ProcessRequest request, CancellationToken token)
        {
            var operation = request.Arguments[3]; operations.Add(operation);
            Assert.Contains("listSessions", request.StdinText); Assert.DoesNotContain("sdk.query", request.StdinText);
            var output = operation == "list" ? System.Text.Json.JsonSerializer.Serialize(new[] { new { cwd = box.Project, sessionId = session, summary = "Fixture", lastModified = 1 } })
                : """[{"session_id":"11111111-1111-1111-1111-111111111111","uuid":"m1","type":"assistant","parent_tool_use_id":null,"message":{"content":[{"type":"text","text":"Visible answer"},{"type":"thinking","thinking":"Not retained"}]}}]""";
            return Task.FromResult(new ProcessResult { Outcome = ProcessOutcome.Ok, Stdout = output });
        }
        var reader = new ClaudeSdkHistoryReader("synthetic-node", module, Run);
        var selected = Assert.Single((await reader.ListAsync(box.Project)).Sessions);
        var chat = await reader.ReadAsync(selected, box.Project);
        Assert.Equal("Visible answer", Assert.Single(chat.Messages).Text);
        Assert.Equal(new[] { "list", "read" }, operations);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.ReadAsync(selected, Path.Combine(box.Root, "other")));
        Assert.Equal(2, operations.Count);
    }

    [Fact]
    public void Claude_consumer_text_fixture_does_not_import_attachment_or_tool_claims()
    {
        const string json = """[{"uuid":"chat","name":"Fixture","created_at":"2026-10-21T00:00:00Z","chat_messages":[{"uuid":"m1","sender":"human","text":"Question","attachments":[{"text":"Not transcript"}]},{"uuid":"m2","sender":"assistant","text":"Answer"}]}]""";
        var chat = Assert.Single(new ClaudeExportImporter().Parse(json));
        Assert.Equal(new[] { "Question", "Answer" }, chat.Messages.Select(message => message.Text));
        Assert.Null(chat.RawJson); Assert.Contains("subset", chat.SourceMetadata);
        Assert.Throws<System.Text.Json.JsonException>(() => new ClaudeExportImporter().Parse(json.Replace("\"human\"", "\"system\"")).ToArray());
    }

    [Fact]
    public void Gemini_Apps_activity_fixture_is_not_presented_as_a_complete_conversation()
    {
        const string json = """[{"title":"Prompt activity","time":"2026-10-21T00:00:00Z","products":["Gemini Apps"],"response":"Unverified unrecognized response field"}]""";
        var chat = Assert.Single(new GeminiActivityImporter().Parse(json));
        Assert.Equal("activity", Assert.Single(chat.Messages).Role); Assert.Equal("Prompt activity", chat.Messages[0].Text);
        Assert.Contains("not a reconstructed conversation", chat.SourceMetadata);
        Assert.Throws<System.Text.Json.JsonException>(() => new GeminiActivityImporter().Parse(json.Replace("Gemini Apps", "Other product")).ToArray());
    }
}
