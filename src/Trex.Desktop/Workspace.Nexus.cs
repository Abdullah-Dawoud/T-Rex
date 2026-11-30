using Trex.Core.Memory;
using Trex.Core.Projects;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    public async Task<NexusContext> LoadNexusContextAsync(string root, CancellationToken token)
    {
        // Capture current scope and permissions before leaving the UI thread.
        var profile = Project;
        var allowed = profile is not null && NexusAdapter.SameProject(root, profile.Path) && Settings.Permissions.ReadFiles && !Core.Skills.SafeMode;
        var memory = allowed && profile!.MemoryEnabled;
        var code = allowed && profile!.GraphifyEnabled;
        var imports = allowed && profile!.MemoryReadImports;
        var result = await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var nodes = new List<NexusEntity>(); var edges = new List<NexusRelationship>(); var notices = new List<string>();
            if (!allowed) return new NexusContext(root, nodes, edges, "Project context unavailable or read access disabled");
            string Resource(string path)
            {
                try
                {
                    var full = Path.GetFullPath(path, root);
                    if (!ProjectScanner.IsInside(root, full)) return "";
                    MemorySelectedFiles.DemandRegular(full);
                    return File.Exists(full) ? full : "";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return ""; }
            }
            if (memory)
            {
                try
                {
                    var project = Core.Memory.Projects().FirstOrDefault(p => SessionStore.SamePath(p.Path, root));
                    if (project is null) notices.Add("No stored project memory");
                    else
                    {
                        var grant = new MemoryGrant(project.Id, ReadProject: true, ReadImports: imports);
                        var graph = await new MemoryGraphBuilder(Core.Memory).BuildAsync(grant, "", token);
                        foreach (var n in graph.Nodes)
                        {
                            token.ThrowIfCancellationRequested();
                            var kind = n.Record is not null ? NexusKind.Memory : n.Kind switch
                            { "project" => NexusKind.Project, "agent" => NexusKind.Agent, "task" => NexusKind.Task, "file" => NexusKind.Artifact, _ => NexusKind.Source };
                            nodes.Add(new("knowledge:" + n.Id, kind, n.Label, n.Record?.Status.ToString() ?? "Stored evidence",
                                n.Record is { } record ? record.Source.Type + ": " + record.Source.Reference : "Project memory graph",
                                n.Record?.Content ?? n.Reference, Resource: n.Kind == "file" ? Resource(n.Reference) : ""));
                        }
                        edges.AddRange(graph.Edges.Select(e => new NexusRelationship("knowledge:" + e.From, "knowledge:" + e.To,
                            e.Relation.Replace('_', ' '), "Stored project memory relationship: " + e.Relation,
                            e.Relation == "derived_from" ? NexusRelationKind.Provenance : NexusRelationKind.Reference)));
                        notices.Add("Project memory loaded; global memory excluded");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
                { notices.Add("Project memory unavailable: " + ex.Message); }
            }
            else notices.Add("Project memory disabled");
            token.ThrowIfCancellationRequested();
            if (code)
            {
                try
                {
                    if (!File.Exists(Core.Graphify.GraphFile(root))) notices.Add("No Graphify index; index from project tools");
                    else
                    {
                        var graph = Core.Graphify.OpenGraph(root);
                        var seeds = graph.Search("").ToArray();
                        var links = seeds.SelectMany(seed => graph.Neighbors(seed).Take(8).Select(link => (Seed: seed, Link: link))).ToArray();
                        var symbols = seeds.Concat(links.Select(p => p.Link.Symbol)).DistinctBy(s => s.Id).Take(96).ToArray();
                        var ids = symbols.Select(s => s.Id).ToHashSet();
                        nodes.Add(new("code:root", NexusKind.Project, "Source index", "Graphify", "Saved project Graphify index", "Index relationships retain their original confidence. The index may be older than current source."));
                        foreach (var symbol in symbols)
                        {
                            nodes.Add(new("code:" + symbol.Id, NexusKind.Source, symbol.Label, "Indexed source", symbol.File + " " + symbol.Location,
                                "Graphify symbol · " + symbol.Id, Resource: Resource(symbol.File)));
                            edges.Add(new("code:root", "code:" + symbol.Id, "Indexed symbol", "Present in this project's Graphify index.", NexusRelationKind.Membership));
                        }
                        foreach (var (seed, link) in links.Where(p => ids.Contains(p.Seed.Id) && ids.Contains(p.Link.Symbol.Id)))
                            edges.Add(new(link.Incoming ? "code:" + link.Symbol.Id : "code:" + seed.Id,
                                link.Incoming ? "code:" + seed.Id : "code:" + link.Symbol.Id, link.Relation, link.Source,
                                NexusRelationKind.Reference, link.Confidence));
                        notices.Add("Graphify: bounded 96-symbol snapshot; confidence retained");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException or KeyNotFoundException)
                { notices.Add("Graphify unavailable: " + ex.Message); }
            }
            else notices.Add("Graphify disabled for this project");
            token.ThrowIfCancellationRequested();
            return new NexusContext(root, nodes, edges, string.Join(" · ", notices));
        }, token);
        token.ThrowIfCancellationRequested();
        if (Project != profile || !Settings.Permissions.ReadFiles || Core.Skills.SafeMode
            || profile is null || profile.MemoryEnabled != memory || profile.GraphifyEnabled != code || profile.MemoryReadImports != imports)
            return new(root, [], [], "Project or permissions changed; refresh knowledge to reload");
        return result;
    }
}
