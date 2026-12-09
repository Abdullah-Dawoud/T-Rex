namespace Trex.Core.Sessions;

/// <summary>
/// The sentence "Request revision" puts in the composer ahead of the person's own words. It is an instruction T-Rex wrote for the agent, so it is
/// never what a chat or a task is called: the title is the person's own request, which follows the marker.
/// </summary>
public static class RevisionRequest
{
    public const string Marker = "Requested change:";
    /// <summary>The grey guidance in the box, which cannot be sent: what the person types is only ever their own words.</summary>
    public const string Hint = "What should change? Describe it in your own words.";
    public const string Prefix = "Revise the existing editable project. Reuse completed work and change only what is needed.\n\n" + Marker + " ";

    /// <summary>True when the text is T-Rex's own revision sentence rather than something a person wrote.</summary>
    public static bool IsInstruction(string text) => text.StartsWith(Prefix[..Prefix.IndexOf('\n')][..30], StringComparison.Ordinal);

    /// <summary>The request as the person made it: what follows the marker when the text starts with the revision instruction, otherwise the text itself.</summary>
    public static string PersonsWords(string request)
    {
        if (!request.StartsWith(Prefix[..Prefix.IndexOf('\n')], StringComparison.Ordinal)) return request;
        var at = request.IndexOf(Marker, StringComparison.Ordinal);
        return at < 0 ? "" : request[(at + Marker.Length)..].Trim();
    }
}
