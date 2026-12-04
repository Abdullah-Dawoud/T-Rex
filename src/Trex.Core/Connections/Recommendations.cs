using System.Text.RegularExpressions;
using Trex.Core.Attachments;
using Trex.Core.Settings;

namespace Trex.Core.Connections;

public enum TipAction { AddSkill, Connect, UseTeam }

/// <summary>One optional suggestion shown above the composer. The user can apply it or dismiss it for good.</summary>
public sealed record Tip(string Id, string Text, TipAction Action, string Argument, string ButtonLabel);

public sealed record TipContext
{
    public string Request { get; init; } = "";
    public IReadOnlyList<AttachmentKind> Attachments { get; init; } = [];
    public string? TeamId { get; init; }
    /// <summary>Skills that will be used for this request.</summary>
    public IReadOnlySet<string> ActiveSkills { get; init; } = new HashSet<string>();
    /// <summary>Skills installed on this computer (enabled or not).</summary>
    public IReadOnlySet<string> InstalledSkills { get; init; } = new HashSet<string>();
    public IReadOnlyList<ConnectionItem> TeamConnections { get; init; } = [];
    public IReadOnlyCollection<string> Dismissed { get; init; } = [];
}

/// <summary>
/// Anticipates obvious next steps from what the user is doing. Rules are simple
/// and visible; at most two tips show at once, and a dismissed tip never returns.
/// </summary>
public static partial class Recommendations
{
    public static IReadOnlyList<Tip> For(TipContext context, int max = 2)
    {
        var tips = new List<Tip>();
        void Add(Tip tip) { if (!context.Dismissed.Contains(tip.Id) && tips.All(existing => existing.Id != tip.Id)) tips.Add(tip); }
        bool Active(string id) => context.ActiveSkills.Contains(id);
        string Verb(string id) => context.InstalledSkills.Contains(id) ? "Add" : "Install";

        // A program the team needs is on this computer but not connected.
        foreach (var connection in context.TeamConnections.Where(item => item.State == ConnectionState.AvailableToConnect && item.Actions.Any(action => action.Kind == ConnectionActionKind.ConnectBridge)))
            Add(new Tip($"connect:{connection.Id}", $"{connection.Name} is on this computer. Connect it so the team can use it?", TipAction.Connect, connection.Id, "Connect"));

        if (context.Attachments.Contains(AttachmentKind.Pdf) && !Active("pdf-documents"))
            Add(new Tip("skill:pdf", "You attached a PDF. The PDF Documents skill reads drawings and forms more reliably.", TipAction.AddSkill, "pdf-documents", Verb("pdf-documents") + " PDF skill"));

        // Tips come from structure only (attachments, connections). Words in the message never suggest a skill, tool or install.

        return tips.Take(max).ToList();
    }
}
