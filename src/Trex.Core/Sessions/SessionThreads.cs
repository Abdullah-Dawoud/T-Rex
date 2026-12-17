namespace Trex.Core.Sessions;

/// <summary>
/// Side threads. A thread is an ordinary session whose <see cref="Session.ParentSessionId"/> names the first session of the chat it
/// was opened from. A chat grows one session per turn, so the first one is the only id that stays the same.
/// </summary>
public static class SessionThreads
{
    public static bool IsThread(SessionSummary item) => item.ParentSessionId.Length > 0;

    /// <summary>The first session of the chat that <paramref name="id"/> continues, following "continued from" links.</summary>
    public static string RootId(string id, IReadOnlyDictionary<string, SessionSummary> byId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        while (byId.TryGetValue(id, out var item) && item.ContinuedFrom.Length > 0 && seen.Add(item.ContinuedFrom)) id = item.ContinuedFrom;
        return id;
    }

    /// <summary>The newest turn of each thread opened from the chat whose first session is <paramref name="parentRoot"/>, newest first.</summary>
    public static IReadOnlyList<SessionSummary> HeadsOf(string parentRoot, IReadOnlyList<SessionSummary> all)
    {
        if (parentRoot.Length == 0) return [];
        var continued = all.Select(item => item.ContinuedFrom).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        return all.Where(item => item.ParentSessionId == parentRoot && !continued.Contains(item.Id)).OrderByDescending(item => item.UpdatedAt).ToList();
    }

    /// <summary>The chat a thread belongs to: the newest turn of the chat whose first session is <paramref name="parentRoot"/>.</summary>
    public static SessionSummary? ParentHead(string parentRoot, IReadOnlyList<SessionSummary> all)
    {
        var continued = all.Select(item => item.ContinuedFrom).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        var byId = all.ToDictionary(item => item.Id, StringComparer.Ordinal);
        return all.Where(item => item.ParentSessionId.Length == 0 && !continued.Contains(item.Id) && RootId(item.Id, byId) == parentRoot)
            .OrderByDescending(item => item.UpdatedAt).FirstOrDefault();
    }

    /// <summary>The chat a session belongs to, and whether the session is itself a thread. A thread reports the chat it was opened from.</summary>
    public static (string Root, bool IsThread) ChatOf(string sessionId, IReadOnlyList<SessionSummary> all)
    {
        var byId = all.GroupBy(item => item.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        if (byId.TryGetValue(sessionId, out var own) && own.ParentSessionId.Length > 0) return (own.ParentSessionId, true);
        return (RootId(sessionId, byId), false);
    }

    /// <summary>
    /// A look at a thread that is still working: its state and the last few things it did, one short line each, so its owner can catch
    /// a thread that went wrong before the end. Never the thread's reasoning; <see cref="Report"/> stays the way to collect the result.
    /// </summary>
    public static string Progress(Session session, int steps = 6, int max = 1800)
    {
        var state = session.Status switch
        {
            SessionStatus.WaitingForInput => "waiting for the user's answer",
            SessionStatus.WaitingForApproval => "waiting for the user's approval",
            var status when SessionStatusText.IsActive(status) => "running",
            var status when SessionStatusText.IsSuccessful(status) => "done",
            var status => status.ToString().ToLowerInvariant(),
        };
        var recent = session.Messages.Where(message => message.Type is MessageType.ToolEvent or MessageType.Status && message.Text.Length > 0)
            .TakeLast(Math.Clamp(steps, 1, 12)).Select(message => "- " + (message.Text.Length <= 220 ? message.Text : message.Text[..220] + "…").ReplaceLineEndings(" ")).ToList();
        var text = "state: " + state + "\n" + (recent.Count == 0 ? "No steps recorded yet." : "last steps:\n" + string.Join("\n", recent));
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// A short brief of the chat that opens a thread, put in front of the task so the thread does not start blind: what the person asked
    /// most recently and what the chat last answered. Empty when the chat has nothing yet. Cut to <paramref name="max"/> characters.
    /// </summary>
    public static string ContextBrief(Session? parent, int max = 2500)
    {
        if (parent is null) return "";
        var asked = parent.Messages.Where(message => message.Type == MessageType.Assignment && message.Text.Length > 0).TakeLast(3).ToList();
        var answer = parent.Messages.LastOrDefault(message => message.Type is MessageType.Answer or MessageType.Result && message.Text.Length > 0);
        if (asked.Count == 0 && answer is null) return "";
        static string Cut(string text, int length) => text.Length <= length ? text : text[..length] + "…";
        var lines = new List<string> { "BACKGROUND FROM THE CHAT THAT OPENED THIS THREAD (context only; the task below is your work):" };
        foreach (var message in asked) lines.Add("- The person asked: " + Cut(message.Text.ReplaceLineEndings(" "), 600));
        if (answer is not null) lines.Add("- The chat last answered: " + Cut(answer.Text.ReplaceLineEndings(" "), 800));
        var text = string.Join("\n", lines);
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>A thread's last turn, ended: nothing more will change in it unless its owner sends it another message.</summary>
    public static bool Finished(SessionStatus status) => !SessionStatusText.IsActive(status);

    /// <summary>
    /// What a thread's owner gets back: only the end of the work, never its steps (the way a helper hands back one final message).
    /// The state, the headline, the results the thread named and its last answer, cut to <paramref name="max"/> characters.
    /// </summary>
    public static string Report(Session session, int max = 6000)
    {
        var lines = new List<string> { "state: " + (session.Status switch
        {
            SessionStatus.WaitingForInput => "waiting for the user's answer",
            SessionStatus.WaitingForApproval => "waiting for the user's approval",
            var status when SessionStatusText.IsActive(status) => "running",
            var status when SessionStatusText.IsSuccessful(status) => "done",
            var status => status.ToString().ToLowerInvariant(),
        }) };
        if (session.Outcome is { } outcome)
        {
            if (outcome.Headline.Length > 0) lines.Add("headline: " + outcome.Headline);
            if (outcome.PrimaryFailure.Length > 0) lines.Add("problem: " + outcome.PrimaryFailure);
            foreach (var result in outcome.Results.Take(8)) lines.Add("result: " + result);
        }
        var last = session.Messages.LastOrDefault(message => message.Type is MessageType.Answer or MessageType.Result && message.Text.Length > 0);
        if (last is not null) lines.Add("answer: " + last.Text);
        var text = string.Join("\n", lines);
        return text.Length <= max ? text : text[..max] + "…";
    }
}
