using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Core.Connections;

public sealed record GraphifySymbol(string Id, string Label, string File, string Location);
public sealed record GraphifyLink(GraphifySymbol Symbol, bool Incoming, string Relation, string Confidence, string Source);

public sealed class GraphifyGraph
{
    internal const int MaxPreviewBytes = 64 * 1024 * 1024;
    private readonly Dictionary<string, GraphifySymbol> _symbols = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GraphifyLink>> _links = new(StringComparer.Ordinal);

    public IEnumerable<GraphifySymbol> Search(string query) => _symbols.Values
        .Where(symbol => symbol.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || symbol.File.Contains(query, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(symbol => symbol.Label.Equals(query, StringComparison.OrdinalIgnoreCase)).Take(32);

    public IReadOnlyList<GraphifyLink> Neighbors(GraphifySymbol symbol) =>
        _links.TryGetValue(symbol.Id, out var neighbors) ? neighbors : [];

    internal IReadOnlyList<GraphifySymbol> CurrentSourceLeads(string project, string query, DateTime indexedUtc, int limit)
    {
        var candidates = new[] { query }.Concat(System.Text.RegularExpressions.Regex.Matches(query, @"[\p{L}\p{N}_]{4,}")
                .Select(match => match.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
            .SelectMany(term => Search(term).Take(3)).DistinctBy(symbol => symbol.Id).ToArray();
        var related = candidates.SelectMany(symbol => Neighbors(symbol)
            .Where(link => link.Confidence.Equals("EXTRACTED", StringComparison.OrdinalIgnoreCase)).Take(2).Select(link => link.Symbol));
        var paths = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return candidates.Take(Math.Max(1, limit - 2)).Concat(related).Concat(candidates)
            .Where(symbol => symbol.File.Length > 0)
            .Select(symbol => symbol with { File = CurrentPath(symbol.File) ?? "" }).Where(symbol => symbol.File.Length > 0)
            .DistinctBy(symbol => (symbol.File, symbol.Location)).Take(Math.Clamp(limit, 0, 20)).ToArray();

        string? CurrentPath(string source)
        {
            if (paths.TryGetValue(source, out var cached)) return cached;
            paths[source] = null;
            try
            {
                var full = Path.GetFullPath(source, project);
                if (!Projects.ProjectScanner.IsInside(project, full)) return null;
                MemorySelectedFiles.DemandRegular(full);
                var file = new FileInfo(full);
                if (file.Exists && file.LastWriteTimeUtc <= indexedUtc)
                    paths[source] = Path.GetRelativePath(project, full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            return paths[source];
        }
    }

    public static GraphifyGraph Read(string file)
    {
        MemorySelectedFiles.DemandRegular(file);
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > MaxPreviewBytes) throw new InvalidDataException("The graph is too large for the interactive browser. Use Query graph.");
        using var json = JsonDocument.Parse(input);
        if (json.RootElement.ValueKind != JsonValueKind.Object
            || !json.RootElement.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array
            || !(json.RootElement.TryGetProperty("edges", out var links) || json.RootElement.TryGetProperty("links", out links))
            || links.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The saved Graphify index has an invalid structure.");
        var graph = new GraphifyGraph();
        foreach (var node in nodes.EnumerateArray())
        {
            var id = Field(node, "id");
            if (id.Length > 0) graph._symbols[id] = new(id, Field(node, "label"), Field(node, "source_file"), Field(node, "source_location"));
        }
        foreach (var edge in links.EnumerateArray())
        {
            if (!graph._symbols.TryGetValue(Field(edge, "source"), out var from)
                || !graph._symbols.TryGetValue(Field(edge, "target"), out var to)) continue;
            var relation = Field(edge, "relation");
            var confidence = Field(edge, "confidence");
            var provenance = (Field(edge, "source_file") + " " + Field(edge, "source_location")).Trim();
            graph.Add(from.Id, new(to, false, relation, confidence, provenance));
            if (from.Id != to.Id) graph.Add(to.Id, new(from, true, relation, confidence, provenance));
        }
        return graph;
    }

    private void Add(string id, GraphifyLink link)
    {
        if (!_links.TryGetValue(id, out var links)) _links[id] = links = [];
        links.Add(link);
    }

    private static string Field(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
