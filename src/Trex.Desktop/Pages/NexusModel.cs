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

/// <summary>
/// A compact, deterministic map: rows of cells filled outward from the middle, each new symbol taking the free cell nearest to what it is
/// linked to. A symbol keeps its cell as work is added, so nothing jumps while a run is watched. The cells fill the shape of the canvas
/// (<c>aspect</c> is height over width), so a tall side panel and a wide window are both used whole.
/// </summary>
public sealed class NexusLayout
{
    // One cell holds the symbol, two lines of label and its state, with clear space around them.
    private const double CellWidth = 184, CellHeight = 134;
    private readonly Dictionary<string, (int Column, int Row)> _cells = new(StringComparer.Ordinal);
    private readonly HashSet<(int Column, int Row)> _taken = [];
    private double _shape = 1;

    public IReadOnlyDictionary<string, Rect> Arrange(IReadOnlyList<NexusEntity> nodes, double aspect = 1, IReadOnlyList<NexusRelationship>? links = null)
    {
        // Small changes of size keep the arrangement; only a really different shape (panel to window) is worth laying out again.
        var shape = double.IsFinite(aspect) && aspect > 0 ? Math.Clamp(aspect, .4, 2.6) : 1;
        if (Math.Max(shape, _shape) / Math.Min(shape, _shape) > 1.35) { _shape = shape; _cells.Clear(); _taken.Clear(); }
        var live = nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _cells.Keys.Where(id => !live.Contains(id)).ToArray()) { _taken.Remove(_cells[id]); _cells.Remove(id); }
        var linked = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var link in links ?? [])
        {
            (linked.TryGetValue(link.From, out var from) ? from : linked[link.From] = []).Add(link.To);
            (linked.TryGetValue(link.To, out var to) ? to : linked[link.To] = []).Add(link.From);
        }
        // Who does the work first, then what it touched, so the actors hold the middle and their things gather around them.
        foreach (var node in nodes.OrderBy(node => _cells.Count == 0 ? Rank(node.Kind) : 0))
        {
            if (_cells.ContainsKey(node.Id)) continue;
            var cell = Free(linked.TryGetValue(node.Id, out var near) ? near.Where(_cells.ContainsKey).Take(12).Select(id => _cells[id]).ToArray() : []);
            _cells[node.Id] = cell;
            _taken.Add(cell);
        }
        return nodes.ToDictionary(node => node.Id, node => Box(_cells[node.Id]), StringComparer.Ordinal);
    }

    private static int Rank(NexusKind kind) => kind switch { NexusKind.Project => 0, NexusKind.Task => 1, NexusKind.Agent => 2, _ => 3 };

    private static Rect Box((int Column, int Row) cell)
    {
        // Every other row sits half a cell over, so links pass between symbols instead of through them.
        var x = cell.Column * CellWidth + (cell.Row % 2 == 0 ? 0 : CellWidth / 2);
        return new Rect(x - 88, cell.Row * CellHeight - 38, 176, 116);
    }

    private (int Column, int Row) Free((int Column, int Row)[] near)
    {
        double FromMiddle((int Column, int Row) cell)
        {
            var box = Box(cell).Center;
            double across = Math.Abs(box.X) * Math.Sqrt(_shape), down = Math.Abs(box.Y - 20) / Math.Sqrt(_shape);
            // Mostly the distance to the nearest edge of a box: a round cloud left all four corners of the panel empty and drew everything smaller.
            return Math.Max(across, down) * .85 + Math.Sqrt(across * across + down * down) * .15;
        }
        // The rings grow until they hold a free cell; one more ring is looked at too, because a cell there can be nearer in this shape.
        var rows = (int)Math.Ceiling(Math.Sqrt((_taken.Count + 1) * _shape * CellWidth / CellHeight) / 2) + 1;
        var columns = (int)Math.Ceiling(Math.Sqrt((_taken.Count + 1) / _shape * CellHeight / CellWidth) / 2) + 1;
        var best = (0, 0);
        var score = double.MaxValue;
        for (var row = -rows; row <= rows; row++)
            for (var column = -columns; column <= columns; column++)
            {
                var cell = (column, row);
                if (_taken.Contains(cell)) continue;
                var value = FromMiddle(cell);
                if (near.Length > 0)
                {
                    var here = Box(cell).Center;
                    value = value * .55 + near.Average(other => { var there = Box(other).Center; return Math.Sqrt((there.X - here.X) * (there.X - here.X) + (there.Y - here.Y) * (there.Y - here.Y)); }) * .45;
                }
                if (value < score) { score = value; best = cell; }
            }
        return best;
    }
}
