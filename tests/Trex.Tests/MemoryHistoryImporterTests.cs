using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryHistoryImporterTests
{
    private const string CodexExport = """
        {"timestamp":"2025-12-01T10:00:00Z","type":"session_meta","payload":{"id":"11111111-1111-1111-1111-111111111111","timestamp":"2025-12-01T10:00:00Z","cli_version":"0.77.0"}}
        {"timestamp":"2025-12-01T10:00:01Z","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"حل مشكلة cache"},{"type":"input_image","image_url":"https://example.invalid/private.png"}]}}
        {"timestamp":"2025-12-01T10:00:02Z","type":"event_msg","payload":{"type":"user_message","message":"duplicate event"}}
        {"timestamp":"2025-12-01T10:00:03Z","type":"response_item","payload":{"type":"message","id":"msg_answer","role":"assistant","content":[{"type":"output_text","text":"Use bounded cache."}]}}
        """;

    [Fact]
    public void Codex_imports_response_messages_once_with_stable_missing_ids_and_attachment_metadata()
    {
        var importer = new CodexRolloutImporter();
        var chat = Assert.Single(importer.Parse(CodexExport));
        Assert.Equal("codex", chat.Provider);
        Assert.Equal("11111111-1111-1111-1111-111111111111", chat.OriginalId);
        Assert.Equal(2, chat.Messages.Count);
        Assert.Equal("حل مشكلة cache", chat.Messages[0].Text);
        Assert.Equal("line:2", chat.Messages[0].Id);
        Assert.Equal("msg_answer", chat.Messages[1].Id);
        Assert.Equal("assistant", chat.Messages[1].Role);
        Assert.Equal(DateTimeOffset.Parse("2025-12-01T10:00:03Z"), chat.Messages[1].At);
        Assert.Single(chat.Messages[0].Attachments!);
        Assert.DoesNotContain("https://", chat.Messages[0].Attachments![0]);
        Assert.Equal(chat.Messages.Select(x => x.Id), Assert.Single(importer.Parse(CodexExport)).Messages.Select(x => x.Id));
    }

    [Theory]
    [InlineData("\"role\":\"user\"", "\"role\":\"owner\"")]
    [InlineData("\"type\":\"event_msg\"", "\"type\":\"compacted\"")]
    [InlineData("\"type\":\"user_message\"", "\"type\":\"thread_rolled_back\"")]
    [InlineData("\"id\":\"msg_answer\"", "\"id\":\"line:2\"")]
    [InlineData("\"2025-12-01T10:00:00Z\"", "\"invalid\"")]
    [InlineData("\"11111111-1111-1111-1111-111111111111\"", "\"\"")]
    public void Codex_rejects_invalid_or_branch_altering_records(string from, string to) =>
        Assert.Throws<JsonException>(() => new CodexRolloutImporter().Parse(CodexExport.Replace(from, to)).ToList());

    [Fact]
    public void Codex_rejects_mixed_sessions_and_missing_header()
    {
        Assert.Throws<JsonException>(() => new CodexRolloutImporter().Parse(CodexExport + "\n" + CodexExport).ToList());
        Assert.Throws<JsonException>(() => new CodexRolloutImporter().Parse(CodexExport[(CodexExport.IndexOf('\n') + 1)..]).ToList());
    }

    private const string Export = """
        {"info":{"id":"ses_one","title":"قرار Cache","version":"1.2.27","time":{"created":1700000000000}},"messages":[
          {"info":{"id":"msg_user","sessionID":"ses_one","role":"user","time":{"created":1700000000100}},"parts":[
            {"id":"prt_a","messageID":"msg_user","sessionID":"ses_one","type":"text","text":"نستخدم cache هنا"},
            {"id":"prt_b","messageID":"msg_user","sessionID":"ses_one","type":"file","filename":"design.png","mime":"image/png","url":"https://example.invalid/private.png"}]},
          {"info":{"id":"msg_assistant","sessionID":"ses_one","role":"assistant","parentID":"msg_user","time":{"created":1700000000200}},"parts":[
            {"id":"prt_c","messageID":"msg_assistant","sessionID":"ses_one","type":"text","text":"Use local cache."},
            {"id":"prt_d","messageID":"msg_assistant","sessionID":"ses_one","type":"reasoning","text":"private reasoning"},
            {"id":"prt_e","messageID":"msg_assistant","sessionID":"ses_one","type":"text","text":"hidden","ignored":true}]}
        ]}
        """;

    [Fact]
    public void OpenCode_preserves_source_identity_roles_times_text_and_unavailable_attachment_metadata()
    {
        var result = Assert.Single(new OpenCodeExportImporter().Parse(Export));
        Assert.Equal("opencode", result.Provider);
        Assert.Equal("ses_one", result.OriginalId);
        Assert.Equal("قرار Cache", result.Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), result.At);
        Assert.Equal(new[] { "user", "assistant" }, result.Messages.Select(x => x.Role));
        Assert.Equal(new[] { "msg_user", "msg_assistant" }, result.Messages.Select(x => x.Id));
        Assert.Equal("نستخدم cache هنا", result.Messages[0].Text);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000100), result.Messages[0].At);
        Assert.Equal("Use local cache.", result.Messages[1].Text);
        Assert.Contains("design.png", Assert.Single(result.Messages[0].Attachments!));
        Assert.DoesNotContain("https://", result.Messages[0].Attachments![0]);
        Assert.Contains("private reasoning", result.RawJson);
    }

    [Theory]
    [InlineData("\"ses_one\",\"title\"", "\"\",\"title\"")]
    [InlineData("\"role\":\"user\"", "\"role\":\"system\"")]
    [InlineData("\"parentID\":\"msg_user\"", "\"parentID\":\"missing\"")]
    [InlineData("\"id\":\"msg_assistant\"", "\"id\":\"msg_user\"")]
    [InlineData("\"sessionID\":\"ses_one\"", "\"sessionID\":\"ses_other\"")]
    [InlineData("\"created\":1700000000000", "\"created\":-1")]
    [InlineData("\"title\":\"قرار Cache\"", "\"title\":\"قرار Cache\",\"revert\":{\"messageID\":\"msg_user\"}")]
    [InlineData("\"id\":\"prt_b\"", "\"id\":\"prt_a\"")]
    [InlineData("\"title\":\"قرار Cache\"", "\"title\":\"one\",\"title\":\"two\"")]
    public void OpenCode_rejects_ambiguous_malformed_or_cross_session_exports(string from, string to)
    {
        Assert.Throws<JsonException>(() => new OpenCodeExportImporter().Parse(Export.Replace(from, to)).ToList());
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"info\":{},\"messages\":[]}")]
    [InlineData("{\"info\":{\"id\":\"ses_x\"},\"messages\":null}")]
    [InlineData("{")]
    public void OpenCode_rejects_unrecognized_containers(string json) =>
        Assert.ThrowsAny<JsonException>(() => new OpenCodeExportImporter().Parse(json).ToList());

    [Fact]
    public void OpenCode_rejects_oversized_input_before_parsing() =>
        Assert.Throws<ArgumentException>(() => new OpenCodeExportImporter().Parse(new string(' ', 2 * 1024 * 1024 + 1)).ToList());

    [Fact]
    public void OpenCode_preserves_attachment_only_messages_and_does_not_index_synthetic_text()
    {
        var json = Export.Replace("\"text\":\"نستخدم cache هنا\"", "\"text\":\"نستخدم cache هنا\",\"synthetic\":true");
        var conversation = Assert.Single(new OpenCodeExportImporter().Parse(json));
        Assert.Empty(conversation.Messages[0].Text);
        Assert.Single(conversation.Messages[0].Attachments!);
    }
}
