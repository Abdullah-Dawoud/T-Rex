namespace Trex.Core.Sessions;

/// <summary>
/// A message the person sent while the agent worked. It belongs where it was sent: after what the agent had said and done by then, before
/// everything that came later.
/// </summary>
public sealed class LiveMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Text { get; set; } = "";
    /// <summary>The last recorded step before it.</summary>
    public long After { get; set; }
    /// <summary>What the agent had said since the message before this one.</summary>
    public string Said { get; set; } = "";
    /// <summary>An answer that is not part of the agent's own text: T-Rex's report on the run, or the leader's reply.</summary>
    public string Reply { get; set; } = "";
    /// <summary>An agent has it.</summary>
    public bool Read { get; set; }

    /// <summary>
    /// The part of the agent's text that came after the last message. A later call starts its text anew, so only the messages sent during
    /// this one have something to take off.
    /// </summary>
    public static string Since(IReadOnlyList<LiveMessage> messages, string text)
    {
        for (var from = 0; from < messages.Count; from++)
        {
            var before = string.Concat(messages.Skip(from).Select(message => message.Said));
            if (before.Length > 0 && text.StartsWith(before, StringComparison.Ordinal)) return text[before.Length..];
        }
        return text;
    }
}
