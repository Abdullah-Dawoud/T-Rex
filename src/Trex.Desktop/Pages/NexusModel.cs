using Trex.Core.Sessions;
using Avalonia;

namespace Trex.Desktop.Pages;

public enum NexusKind { Project, Agent, Task, Tool, Artifact, Memory, Source, Skill, Activity }
public enum NexusRelationKind { Membership, Execution, Dependency, Provenance, Collaboration, Reference }
public sealed record NexusEntity(string Id, NexusKind Kind, string Label, string State, string Provenance,
    string Detail = "", string EventId = "", string Resource = "", bool Active = false, bool Failed = false,
    IReadOnlyList<string>? EvidenceIds = null, string EvidenceText = "", string Uses = "");
public sealed record NexusRelationship(string From, string To, string Label, string Evidence,
    NexusRelationKind Kind = NexusRelationKind.Reference, string Confidence = "Recorded");
public sealed record NexusContext(string Project, IReadOnlyList<NexusEntity> Entities, IReadOnlyList<NexusRelationship> Relationships, string Notice);
public sealed record NexusSnapshot(IReadOnlyList<NexusEntity> Entities, IReadOnlyList<NexusRelationship> Relationships, string Notice);

/// <summary>Adapts recorded operational evidence and separately permission-checked project context. No label-based identity joins.</summary>
public static class NexusAdapter
{
    public static NexusSnapshot Build(Session? session, RuntimeEvent[] events, bool live, string selected,
        IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? turns = null, NexusContext? context = null)
    {
        var root = session?.Project ?? "";
        var scoped = turns?.Where(turn => SameProject(root, turn.Session.Project)).ToArray();
        var projection = scoped is { Length: > 1 } ? AgentGraphProjection.BuildConversation(scoped, live, selected)
            : AgentGraphProjection.Build(events, session, live, selected);
        var nodes = projection.Nodes.Select(node => new NexusEntity(node.Key, node.Kind switch
        {
            AgentGraphNodeKind.Agent => NexusKind.Agent, AgentGraphNodeKind.Tool => NexusKind.Tool,
            AgentGraphNodeKind.Artifact => NexusKind.Artifact, AgentGraphNodeKind.Task => NexusKind.Task,
            AgentGraphNodeKind.Capability => node.Activity is AgentGraphProjection.SkillCapability or AgentGraphProjection.LibraryCapability ? NexusKind.Skill : NexusKind.Tool,
            _ => NexusKind.Activity
        }, node.Kind == AgentGraphNodeKind.Capability ? node.Activity + " · " + node.Title : node.Title, node.State, projection.Provenance, node.Detail.Length > 0 ? node.Detail : node.Activity,
            node.EventId, node.NavigationPath, node.Active, node.Failed, node.Evidence.Select(e => e.Id).ToArray(),
            (node.AttemptDetails.Length > 0 ? node.AttemptDetails + "\n\n" : "") + string.Join("\n\n", node.Evidence.TakeLast(12).Select(e =>
                e.Id + " · " + e.Kind + " · " + RuntimeEvents.SourceLabel(e.Source) + "\n" + e.Title +
                (e.Command.Length > 0 ? "\n" + e.Command : "") + (e.Detail.Length > 0 ? "\n" + e.Detail[..Math.Min(1000, e.Detail.Length)] : ""))), node.Uses)).ToList();
        var edges = projection.Edges.Select(edge => new NexusRelationship(edge.From, edge.To, edge.Kind, edge.Evidence, edge.Kind switch
        {
            "Assigned" or "Executed" or "Uses" or "Given skill" or "Called" or "Ran" => NexusRelationKind.Execution,
            "Chosen for step" => NexusRelationKind.Reference,
            "Required by" => NexusRelationKind.Dependency, "Produced" => NexusRelationKind.Provenance,
            "Handoff" => NexusRelationKind.Collaboration, _ => NexusRelationKind.Reference
        })).ToList();
        var projectId = "nexus:project:" + root;
        if (root.Length > 0)
        {
            nodes.Insert(0, new(projectId, NexusKind.Project, Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), "Project", "Session project association", root));
            foreach (var node in nodes.Skip(1).Where(n => n.Kind is NexusKind.Task or NexusKind.Agent))
                edges.Add(new(projectId, node.Id, "Associated work", "Recorded in a session scoped to this project.", NexusRelationKind.Membership));
        }
        // Skills are capability nodes in the projection (one per skill, joined to every agent and step that used it); memory reads stay one per read.
        foreach (var item in events.Where(e => e.Kind is RuntimeEventKind.MemoryRead
            && (session is null || e.SessionId.Length == 0 || e.SessionId == session.Id)).TakeLast(32))
        {
            var id = "nexus:event:" + item.Id;
            nodes.Add(new(id, NexusKind.Memory,
                item.Title, "Recorded use", RuntimeEvents.SourceLabel(item.Source), item.Detail, item.Id));
            // Event identity is an explicit link, not a guessed match on agent names.
            var owner = projection.Nodes.FirstOrDefault(n => n.Evidence.Any(e => e.Id == item.Id));
            if (owner is not null) edges.Add(new(owner.Key, id, "Recorded use", "Runtime event " + item.Id, NexusRelationKind.Execution));
            else if (root.Length > 0) edges.Add(new(projectId, id, "Recorded in project", "Runtime event " + item.Id, NexusRelationKind.Membership));
        }
        var notice = projection.Provenance + (projection.Omitted > 0 ? $" · {projection.Omitted} older items omitted" : "");
        if (context is not null && SameProject(root, context.Project))
        {
            nodes.AddRange(context.Entities); edges.AddRange(context.Relationships);
            if (root.Length > 0)
                foreach (var node in context.Entities.Where(n => n.Kind is NexusKind.Project))
                    edges.Add(new(projectId, node.Id, "Project knowledge", "Loaded from this project's permission-checked namespace.", NexusRelationKind.Membership));
            notice += " · " + context.Notice;
        }
        var bounded = nodes.DistinctBy(n => n.Id).Take(400).ToArray();
        var ids = bounded.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        if (nodes.Count > bounded.Length) notice += " · Bounded to 400 entities";
        return new(bounded, edges.Where(e => e.From != e.To && ids.Contains(e.From) && ids.Contains(e.To))
            .DistinctBy(e => (e.From, e.To, e.Label)).Take(1000).ToArray(), notice);
    }

    public static bool SameProject(string a, string b) => a.Length == 0 || b.Length == 0 ? a == b : SessionStore.SamePath(a, b);
}

/// <summary>A deterministic hexagonal atlas. Persistent slots prevent append-time drift; no force simulation or drag coordinates.</summary>
public sealed class NexusLayout
{
    private readonly Dictionary<string, Rect> _positions = new(StringComparer.Ordinal);
    private readonly HashSet<(int Q, int R)> _occupied = [];

    private readonly Dictionary<string, (int Q, int R)> _slots = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, Rect> Arrange(IReadOnlyList<NexusEntity> nodes, double aspect = 1)
    {
        var live = nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _positions.Keys.Where(id => !live.Contains(id)).ToArray())
        { _positions.Remove(id); _occupied.Remove(_slots[id]); _slots.Remove(id); }
        foreach (var node in nodes)
        {
            if (_positions.ContainsKey(node.Id)) continue;
            var sector = node.Kind switch { NexusKind.Project => -1, NexusKind.Agent => 3, NexusKind.Task => 5,
                NexusKind.Tool or NexusKind.Skill => 0, NexusKind.Artifact => 1, NexusKind.Memory => 2, _ => 4 };
            var slot = Slots().First(s => !_occupied.Contains((s.Q, s.R)) && (sector < 0 || s.Sector == sector));
            _occupied.Add((slot.Q, slot.R));
            _slots[node.Id] = (slot.Q, slot.R);
            // Vertical pitch allows two lines of labels, status and generous glyph clearance.
            var center = new Point(slot.Q * 206 + slot.R * 103, slot.R * 168);
            _positions[node.Id] = new Rect(center.X - 88, center.Y - 38, 176, 116);
        }
        // A canvas with room below and above (the side panel) gets the atlas spread down it, so fitting uses the whole
        // panel instead of leaving a band of nodes with empty canvas above and below. Only the vertical axis moves, so
        // nodes can never be pushed into each other, and a wide window keeps the atlas exactly as it was.
        if (nodes.Count < 2 || !double.IsFinite(aspect) || aspect <= 1) return nodes.ToDictionary(n => n.Id, n => _positions[n.Id], StringComparer.Ordinal);
        var boxes = nodes.Select(n => _positions[n.Id]).ToArray();
        var union = boxes.Aggregate((a, b) => a.Union(b));
        if (union.Width <= 0 || union.Height <= 0) return nodes.ToDictionary(n => n.Id, n => _positions[n.Id], StringComparer.Ordinal);
        var stretch = Math.Clamp(aspect * (union.Width / union.Height), 1, 6);
        if (stretch <= 1.01) return nodes.ToDictionary(n => n.Id, n => _positions[n.Id], StringComparer.Ordinal);
        var middle = union.Center;
        var fitted = new Dictionary<string, Rect>(nodes.Count, StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var rect = _positions[node.Id];
            var y = middle.Y + (rect.Center.Y - middle.Y) * stretch;
            fitted[node.Id] = new Rect(rect.X, y - rect.Height / 2, rect.Width, rect.Height);
        }
        return fitted;
    }

    private static IEnumerable<(int Q, int R, int Sector)> Slots()
    {
        yield return (0, 0, -1);
        for (var ring = 1; ring < 100; ring++)
            for (var r = -ring; r <= ring; r++)
                for (var q = -ring; q <= ring; q++)
                {
                    if (Math.Max(Math.Max(Math.Abs(q), Math.Abs(r)), Math.Abs(q + r)) != ring) continue;
                    var angle = Math.Atan2(r * 168, q * 206 + r * 103);
                    var sector = (int)Math.Floor((angle + Math.PI / 6 + Math.PI * 2) / (Math.PI / 3)) % 6;
                    yield return (q, r, sector);
                }
    }
}
