namespace Trex.Desktop.Pages;

/// <summary>
/// Folds crowds of similar items into one counted symbol, for drawing only. The snapshot keeps every record, so search,
/// the inspector and the entity navigator still see all of them; pressing a group opens it on the map.
/// </summary>
internal static class NexusGrouping
{
    internal const string Prefix = "group:";
    private const int SmallMap = 24, SmallGroup = 4;

    internal static NexusSnapshot Collapse(NexusSnapshot snapshot, IReadOnlySet<string> expanded, string keep)
    {
        if (snapshot.Entities.Count <= SmallMap) return snapshot;
        var kinds = snapshot.Entities.DistinctBy(node => node.Id).ToDictionary(node => node.Id, node => node.Kind, StringComparer.Ordinal);
        bool Owner(string id) => kinds.TryGetValue(id, out var kind) && kind is NexusKind.Agent or NexusKind.Task;
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var edge in snapshot.Relationships.OrderBy(edge => edge.From, StringComparer.Ordinal).ThenBy(edge => edge.To, StringComparer.Ordinal))
        {
            if (Owner(edge.From)) owners.TryAdd(edge.To, edge.From);
            if (Owner(edge.To)) owners.TryAdd(edge.From, edge.To);
        }
        var folded = new Dictionary<string, string>(StringComparer.Ordinal);
        var groups = new List<NexusEntity>();
        // Running and failed items stay on their own: they are the part a person is looking for.
        foreach (var group in snapshot.Entities.Where(node => node.Kind is NexusKind.Tool or NexusKind.Artifact or NexusKind.Skill
                     or NexusKind.Source or NexusKind.Memory && !node.Active && !node.Failed && node.Id != keep)
                     .GroupBy(node => (node.Kind, Owner: owners.GetValueOrDefault(node.Id, ""))))
        {
            var id = Prefix + group.Key.Kind + ":" + group.Key.Owner;
            var members = group.ToArray();
            if (members.Length < SmallGroup || expanded.Contains(id)) continue;
            foreach (var member in members) folded[member.Id] = id;
            groups.Add(new NexusEntity(id, group.Key.Kind, $"{members.Length} {Plural(group.Key.Kind)}", "Press to open", "Grouped view",
                EvidenceIds: members.Select(member => member.Id).ToArray()));
        }
        if (groups.Count == 0) return snapshot;
        string Map(string id) => folded.GetValueOrDefault(id, id);
        var relations = snapshot.Relationships.Select(edge => edge with { From = Map(edge.From), To = Map(edge.To) })
            .Where(edge => edge.From != edge.To).DistinctBy(edge => (edge.From, edge.To)).ToArray();
        return new(snapshot.Entities.Where(node => !folded.ContainsKey(node.Id)).Concat(groups).ToArray(), relations, snapshot.Notice);
    }

    private static string Plural(NexusKind kind) => kind switch
    {
        NexusKind.Tool => "tools", NexusKind.Artifact => "files", NexusKind.Skill => "skills",
        NexusKind.Memory => "memories", _ => "sources"
    };
}
