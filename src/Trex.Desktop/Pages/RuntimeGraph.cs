using Trex.Core.Sessions;
using Trex.Core.Settings;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

/// <summary>Stable integration facade. All callers share the Nexus renderer.</summary>
public static class RuntimeGraph
{
    public static void CloseWorkspace(Control? graph) { if (graph is NexusGraphView nexus) nexus.CloseWorkspace(); }
    public static Control Build(RuntimeEvent[] events, Action<string> select, string selected, bool overview = false, bool compact = false)
        => new NexusGraphView(null, events, select, selected, true);
    public static Control Build(Session session, RuntimeEvent[] events, Action<string> select, string selected, bool overview = false, bool compact = false, bool live = false,
        CollaborationGraphState? graphState = null, Action? saveGraphState = null, Action<string>? openArtifact = null,
        IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? turns = null,
        Func<CancellationToken, Task<NexusContext>>? loadContext = null)
        => new NexusGraphView(session, events, select, selected, live, graphState, saveGraphState, openArtifact, turns, loadContext);
    public static bool Update(Control graph, Session session, RuntimeEvent[] events, Action<string> select, string selected, bool live = false,
        IReadOnlyList<(Session Session, RuntimeEvent[] Events)>? turns = null)
    { if (graph is not NexusGraphView nexus) return false; nexus.Update(session, events, select, selected, live, turns); return true; }
    public static bool Update(Control graph, RuntimeEvent[] events, Action<string> select, string selected)
    { if (graph is not NexusGraphView nexus) return false; nexus.Update(null, events, select, selected, true); return true; }
    public static bool Select(Control graph, string eventId) => graph is NexusGraphView nexus && nexus.Select(eventId);
}
