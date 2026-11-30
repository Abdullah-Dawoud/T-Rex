namespace Trex.Core.Memory;

/// <summary>A bounded projection of stored evidence, never a generated or inferred architecture graph.</summary>
public sealed class MemoryGraphBuilder(MemoryStore store)
{
    public async Task<MemoryGraph> BuildAsync(MemoryGrant grant, string query, CancellationToken cancellationToken = default)
    {
        var nodes = new Dictionary<string, MemoryGraphNode>();
        var edges = new HashSet<MemoryEdge>();
        void Node(string id, string kind, string label, string reference, MemoryRecord? record = null)
        { if (nodes.Count < 100 || nodes.ContainsKey(id)) nodes.TryAdd(id, new(id, kind, label, reference, record)); }
        void Edge(string from, string to, string relation)
        { if (nodes.ContainsKey(from) && nodes.ContainsKey(to) && edges.Count < 200) edges.Add(new(from, to, relation)); }
        void Memory(MemoryRecord item)
        {
            var id = "memory:" + item.Id;
            Node(id, item.Kind.ToString(), item.Content, item.Id, item);
            var sourceId = item.Source.Type == "file" ? "file:" + item.Source.Reference : "source:" + item.Source.Type + ":" + item.Source.Reference;
            Node(sourceId, item.Source.Type == "import" ? "conversation" : item.Source.Type, item.Source.Label, item.Source.Reference);
            Edge(id, sourceId, "derived_from");
            foreach (var entity in item.Entities.Take(4))
            { Node("entity:" + entity, "entity", entity, entity); Edge(id, "entity:" + entity, "related_entity"); }
            Edge("project:" + grant.ProjectId, id, "contains");
        }
        Node("project:" + grant.ProjectId, "project", "Project memory", grant.ProjectId);
        var memories = store.Search(grant with { ReadGlobal = false }, query, 24, includeHistory: true);
        foreach (var hit in memories) Memory(hit.Record);
        foreach (var item in memories)
        foreach (var edge in store.Related(grant, item.Record.Id)) Edge("memory:" + edge.From, "memory:" + edge.To, edge.Relation);
        if (grant.ReadProject)
        foreach (var activity in store.Activities(grant, query, 8))
        {
            var taskId = "activity:" + activity.Id;
            Node(taskId, "task", activity.Task, activity.Id);
            var agentId = "agent:" + activity.Agent;
            Node(agentId, "agent", activity.Agent, activity.Provider + " / " + activity.Model);
            Edge(agentId, taskId, "performed"); Edge("project:" + grant.ProjectId, taskId, "contains");
            if (activity.SessionId.Length > 0)
            { Node("session:" + activity.SessionId, "conversation", activity.SessionId, activity.SessionId); Edge(taskId, "session:" + activity.SessionId, "recorded_in"); }
            foreach (var memoryId in activity.MemoryIds.Take(8))
                if (store.Get(grant, memoryId) is { Scope: MemoryScope.Project } memory) { Memory(memory); Edge(taskId, "memory:" + memory.Id, "used_memory"); }
            foreach (var file in activity.FilesChanged.Take(6))
            { var id = "file:" + file; Node(id, "file", file, file); Edge(taskId, id, "changed"); }
            foreach (var file in activity.FilesInspected.Take(6))
            { var id = "file:" + file; Node(id, "file", file, file); Edge(taskId, id, "inspected"); }
            foreach (var commit in activity.Commits.Take(3))
            { var id = "commit:" + commit; Node(id, "commit", commit, commit); Edge(taskId, id, "related_commit"); }
        }
        if (grant.ReadProject && grant.ReadCode && store.Projects().FirstOrDefault(p => p.Id == grant.ProjectId) is { } project)
            foreach (var symbol in await new MemoryCodeIndex(store).SearchAsync(grant, project.Path, query, 8, cancellationToken).ConfigureAwait(false))
            {
                var id = "code:" + symbol.Path + ":" + symbol.Name;
                var file = "file:" + symbol.Path;
                Node(file, "file", symbol.Path, symbol.Path);
                Node(id, "code", symbol.Name, $"{symbol.Path}:{symbol.Line} · hash-current · syntax-only");
                Edge(id, file, "defined_in_syntax"); Edge("project:" + grant.ProjectId, id, "contains");
            }
        return new(nodes.Values.ToList(), edges.ToList());
    }
}
