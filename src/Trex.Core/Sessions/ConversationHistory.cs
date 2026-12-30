using System.Text;

namespace Trex.Core.Sessions;

/// <summary>
/// What the next request is told about its conversation. Each agent process starts knowing nothing, so this text is all it remembers:
/// the last answer goes along nearly whole, because that is what people reply to, and older turns get shorter the further back they are.
/// Nothing here is the full record; the saved chat is, and <see cref="Read"/> hands any turn of it over whole.
/// </summary>
public static class ConversationHistory
{
    /// <summary>The most characters the whole block may take: about a tenth of what starting an agent costs anyway.</summary>
    public const int Limit = 14_000;

    /// <summary>Characters each turn may use, newest first: its request and its answer.</summary>
    private static readonly (int Request, int Answer)[] Room = [(2_000, 6_000), (1_000, 2_000), (500, 700), (400, 400), (300, 300), (300, 300)];

    /// <param name="turns">The conversation's turns, oldest first.</param>
    public static string Build(IEnumerable<Session> turns)
    {
        var all = turns.ToList();
        if (all.Count == 0) return "";
        // A compacted conversation sends its summary instead of the turns it covers. The last turn still goes along as it was:
        // the next message is usually a reply to it.
        var compacted = all.FindLastIndex(turn => turn.CompactedSummary.Length > 0);
        var builder = new StringBuilder();
        if (compacted >= 0) builder.Append("CONVERSATION SUMMARY (earlier turns, compacted):\n").Append(PromptClip.HeadAndTail(all[compacted].CompactedSummary, 4_000)).Append("\n\n");
        var recent = (compacted >= 0 ? all.Skip(Math.Min(compacted + 1, all.Count - 1)) : all).ToList();
        var older = recent.SkipLast(Room.Length).ToList();
        if (older.Count > 0)
            builder.Append("Asked before that: ").Append(PromptClip.HeadAndTail(string.Join(" | ", older.Select(turn => Flat(turn.Request, 120))), 1_200)).Append("\n\n");
        var shown = recent.TakeLast(Room.Length).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            if (i > 0) builder.Append("\n\n");
            builder.Append(Turn(shown[i], Room[shown.Count - 1 - i]));
        }
        return builder.ToString();
    }

    /// <summary>One turn whole, for an agent that looks something up.</summary>
    public static string Read(Session turn, int maximum = 24_000) => PromptClip.HeadAndTail(Turn(turn, (8_000, maximum)), maximum);

    /// <summary>The ids of the turns before <paramref name="sessionId"/> in its chat, the latest first.</summary>
    public static IReadOnlyList<string> Earlier(string sessionId, IReadOnlyList<SessionSummary> all)
    {
        var byId = all.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { sessionId };
        for (var id = byId.GetValueOrDefault(sessionId)?.ContinuedFrom ?? ""; id.Length > 0 && seen.Add(id) && byId.TryGetValue(id, out var turn); id = turn.ContinuedFrom) ids.Add(id);
        return ids;
    }

    /// <summary>The answer the person saw last, without the code of its buttons.</summary>
    public static string LastAnswer(Session? turn) => turn is null ? "" : Answer(turn);

    private static string Turn(Session turn, (int Request, int Answer) room)
    {
        var text = new StringBuilder("User: ").Append(PromptClip.HeadAndTail(turn.Request.Trim(), room.Request));
        string[] answers;
        lock (turn) answers = [.. turn.Answers];
        // What the person answered to a question belongs to what they asked for.
        if (answers.Length > 0) text.Append("\nUser, asked about it: ").Append(PromptClip.HeadAndTail(string.Join("\n", answers), room.Request));
        string[] during;
        lock (turn) during = [.. turn.LiveMessages.Select(message => message.Text)];
        if (during.Length > 0) text.Append("\nUser, while it was being done: ").Append(PromptClip.HeadAndTail(string.Join("\n", during), room.Request));
        text.Append("\nTrex (").Append(turn.Mode).Append(", ").Append(SessionStatusText.Label(turn.Status)).Append("): ").Append(PromptClip.HeadAndTail(WorkRecord.Ending(turn, DateTimeOffset.UtcNow) is { Length: > 0 } ending ? ending : Answer(turn), room.Answer));
        if (turn.PartialResponse.Length > 0) text.Append("\nIncomplete provider response: ").Append(PromptClip.HeadAndTail(turn.PartialResponse, Math.Min(room.Answer, 1_400)));
        // An answer says what was done. Without one, the record does.
        if (!SessionStatusText.IsSuccessful(turn.Status) && WorkRecord.Of(turn) is { Length: > 0 } work) text.Append('\n').Append(PromptClip.HeadAndTail(work, Math.Max(400, room.Answer / 2)));
        if (turn.InstalledFolders.Count > 0) text.Append("\nLibraries were installed in: ").Append(string.Join(", ", turn.InstalledFolders.Take(5)));
        var files = turn.Changes.Where(change => change.Kind != "deleted").Select(change => change.Path).Distinct().Take(12).ToList();
        if (files.Count > 0) text.Append("\nFiles made or changed: ").Append(string.Join(", ", files));
        return text.ToString();
    }

    private static string Answer(Session turn) =>
        Orchestration.AgentActions.Extract(turn.Outcome?.Reason is { Length: > 0 } reason ? reason : turn.Outcome?.Headline ?? "").Text.Trim();

    private static string Flat(string text, int maximum)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= maximum ? flat : flat[..(char.IsHighSurrogate(flat[maximum - 1]) ? maximum - 1 : maximum)] + "...";
    }
}
