using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Trex.Core.Memory;

public sealed record HistorySummary(int Index, string Title, string SourceId, string? SuggestedProject, string? Problem = null);
public sealed record StreamingHistoryReview(string File, string Fingerprint, string Provider, string? ArchiveEntry, IReadOnlyList<HistorySummary> Summaries);

/// <summary>Bounded array/ZIP preview. Selected content is staged only after approval and hash-checked before writes.</summary>
public sealed class MemoryStreamingReview(MemoryStore store)
{
    public const int MaxItemBytes = 2 * 1024 * 1024;
    public const int MaxItems = 50000;

    public async Task<StreamingHistoryReview> PreviewAsync(string file, string? archiveEntry = null, CancellationToken token = default)
    {
        var summaries = new List<HistorySummary>();
        var projects = store.Projects();
        var (provider, fingerprint) = await ScanAsync(file, archiveEntry, (index, conversation) =>
        {
            summaries.Add(new(index, Bound(conversation.Title, 160), Bound(conversation.OriginalId, 128), MemoryIngestion.SuggestProject(conversation, projects)));
            return Task.CompletedTask;
        }, token, (index, problem) => summaries.Add(new(index, $"Entry {index + 1} · excluded", "", null, problem))).ConfigureAwait(false);
        return new(Path.GetFullPath(file), fingerprint, provider, archiveEntry, summaries.AsReadOnly());
    }

    public async Task<ImportReviewResult> ImportAsync(StreamingHistoryReview preview, MemoryGrant grant, IReadOnlySet<int> selected,
        IProgress<ImportProgress>? progress = null, CancellationToken token = default, bool retainRaw = false)
    {
        grant.DemandWrite(MemoryScope.Project);
        if (!grant.ReadImports) throw new UnauthorizedAccessException("History permission is required.");
        token.ThrowIfCancellationRequested();
        if (selected.Count > MaxItems || selected.Any(index => index < 0 || index >= MaxItems)) throw new ArgumentException("Invalid history selection.");
        if (selected.Any(index => preview.Summaries.All(summary => summary.Index != index || summary.Problem is not null))) throw new InvalidOperationException("Excluded or unavailable history entries cannot be imported.");
        var directory = Path.Combine(Path.GetDirectoryName(store.DatabasePath)!, "import-staging");
        Directory.CreateDirectory(directory);
        MemorySelectedFiles.DemandRegular(directory);
        var staged = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            int found = 0;
            await using var stagingStream = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await using (var writer = new StreamWriter(stagingStream, new UTF8Encoding(false), 65536, leaveOpen: true))
            {
                var (provider, fingerprint) = await ScanAsync(preview.File, preview.ArchiveEntry, async (index, conversation) =>
                {
                    if (!selected.Contains(index)) return;
                    found++;
                    await writer.WriteLineAsync(JsonSerializer.Serialize(retainRaw ? conversation : conversation with { RawJson = null }, Json.Compact).AsMemory(), token).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
                if (provider != preview.Provider || fingerprint != preview.Fingerprint || found != selected.Count)
                    throw new InvalidOperationException("The selected source changed after preview. Refresh it before importing.");
            }
            var ingestion = new MemoryIngestion(store); var intelligence = new MemoryIntelligence(store); int imported = 0, candidates = 0;
            stagingStream.Position = 0;
            using var reader = new StreamReader(stagingStream, new UTF8Encoding(false, true), false, 65536, leaveOpen: true);
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                token.ThrowIfCancellationRequested();
                var conversation = JsonSerializer.Deserialize<ImportedConversation>(line, Json.Options) ?? throw new JsonException("Invalid staged conversation.");
                var id = ingestion.Import(grant, conversation);
                candidates += intelligence.Extract(grant, id).Count;
                imported++; progress?.Report(new(imported, id));
            }
            return new(imported, Math.Max(0, preview.Summaries.Count - imported), candidates);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }

    private static async Task<(string Provider, string Fingerprint)> ScanAsync(string file, string? entry,
        Func<int, ImportedConversation, Task> consume, CancellationToken token, Action<int, string>? reject = null)
    {
        token.ThrowIfCancellationRequested(); MemorySelectedFiles.DemandRegular(file);
        await using var stream = entry is null
            ? new BoundedReadStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true), MemoryExportArchive.MaxBytes)
            : await MemoryExportArchive.OpenSelectedAsync(file, entry, token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var item = new MemoryStream();
        var buffer = new byte[65536];
        var syntax = new JsonStreamSyntax();
        string? provider = null; int count = 0, depth = 0, state = 0, bom = 0; long position = 0, itemBytes = 0; bool quoted = false, escaped = false, sawItem = false;
        // States: 0 opening [, 1 item-or-close, 2 collecting item, 3 comma-or-close, 4 finished, 5 item-required.
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) break;
            syntax.ValidateEncoding(buffer, read);
            hash.AppendData(buffer, 0, read);
            for (var offset = 0; offset < read; offset++)
            {
                token.ThrowIfCancellationRequested(); var value = buffer[offset];
                var at = position++;
                if (at == 0 && value == 0xEF) { bom = 1; continue; }
                if (bom is 1 or 2)
                {
                    if (value != (bom == 1 ? 0xBB : 0xBF)) throw new JsonException("Invalid UTF-8 byte-order marker.");
                    bom++; continue;
                }
                var white = value is 9 or 10 or 13 or 32;
                syntax.Push(value);
                if (state != 2 && white) continue;
                if (state == 0) { if (value != '[') throw new ArgumentException("Streaming history needs a JSON conversation/activity array. Select a supported JSON/JSONL session through manual import."); state = 1; continue; }
                if (state == 4) throw new JsonException("Unexpected content after history array.");
                if (state == 3)
                {
                    if (value == ',') { state = 5; continue; }
                    if (value == ']') { state = 4; continue; }
                    throw new JsonException("Expected comma or closing history array.");
                }
                if (state is 1 or 5)
                {
                    if (state == 1 && value == ']') { state = 4; continue; }
                    if (value != '{') throw new JsonException("Each history entry must be an object.");
                    state = 2; depth = 0; quoted = false; escaped = false; item.SetLength(0); itemBytes = 0;
                }
                if (++itemBytes <= MaxItemBytes) item.WriteByte(value);
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (value == '\\') escaped = true;
                    else if (value == '"') quoted = false;
                }
                else if (value == '"') quoted = true;
                else if (value is (byte)'{' or (byte)'[') { if (++depth > 64) throw new JsonException("History nesting exceeds 64 levels."); }
                else if (value is (byte)'}' or (byte)']') depth--;
                if (depth != 0 || quoted) continue;
                if (++count > MaxItems) throw new ArgumentException("History exceeds 50,000 entries.");
                sawItem = true; state = 3;
                if (itemBytes > MaxItemBytes)
                {
                    reject?.Invoke(count - 1, "Entry exceeds 2 MiB; excluded without truncation. Other selected entries can continue.");
                    continue;
                }
                var raw = new UTF8Encoding(false, true).GetString(item.GetBuffer(), 0, checked((int)item.Length));
                var detected = MemoryImportReview.Detect("[" + raw + "]");
                if (provider is not null && provider != detected) throw new JsonException("Mixed provider arrays need separate explicit sources.");
                provider = detected;
                var importer = MemoryIngestion.Importers.Single(candidate => candidate.Provider == provider);
                var conversation = importer.Parse("[" + raw + "]").Single();
                if (conversation.Messages.Count > 10000 || Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(conversation, Json.Compact)) > MaxItemBytes)
                {
                    reject?.Invoke(count - 1, "Normalized conversation exceeds 2 MiB / 10,000 messages; excluded without truncation.");
                    continue;
                }
                await consume(count - 1, conversation).ConfigureAwait(false);
                sawItem = true; state = 3;
            }
        }
        syntax.Finish();
        if (state != 4 || !sawItem) throw new JsonException("Incomplete or empty history array.");
        return (provider ?? "unsupported", Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static string Bound(string value, int maximum) => value.Length > maximum ? value[..maximum] : value;
}
