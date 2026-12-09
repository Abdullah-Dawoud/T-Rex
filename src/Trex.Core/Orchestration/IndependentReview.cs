using System.Text.Json;

namespace Trex.Core.Orchestration;

/// <summary>
/// What an independent reviewer reported before a person accepts work: claims the evidence does not support, changes outside the
/// request, and things nobody could check. It is deliberately three lists and no verdict, so it cannot read as an opinion on whether
/// the work is good and cannot drift into prose.
/// </summary>
public sealed class IndependentReviewResult
{
    public string Reviewer { get; set; } = "";
    public string Provider { get; set; } = "";
    public List<string> UnsupportedClaims { get; set; } = [];
    public List<string> OutsideRequest { get; set; } = [];
    public List<string> Unchecked { get; set; } = [];
    public int Items => UnsupportedClaims.Count + OutsideRequest.Count + Unchecked.Count;
    public bool Empty => Items == 0;
}

/// <summary>
/// The setting behind this is off by default and nothing here runs unless it is on. The one rule it must never break: a review only
/// counts when the reviewer runs on a provider that did not do the work. When no such member exists the result says it is unreviewed
/// rather than asking the same provider to mark its own work.
/// </summary>
public static class IndependentReview
{
    public const string NoReviewer = "No independent reviewer is configured: every member that could review runs on the same provider that did this work, so the result is unreviewed. Add an agent on a different provider, or pin one as this team's reviewer.";
    public const string Unreadable = "The independent reviewer answered in a shape other than the three lists asked for, so the result is unreviewed.";
    public const string RecordedStatus = "Independent review recorded";
    public const string NoReviewerStatus = "No independent reviewer";
    public const string FailedStatus = "Independent review did not run";

    public static string StatusFor(IndependentReviewResult result) =>
        result.Empty ? RecordedStatus : $"Independent review: {result.Items} item{(result.Items == 1 ? "" : "s")}";

    public static string Failed(string reason) => $"The independent review did not run: {reason}. The result is unreviewed.";

    /// <summary>
    /// The member who may review, chosen so that its provider did none of the work. The pinned reviewer wins when it is independent;
    /// otherwise the first member on a provider that did not do the work. Null when there is no such member, which the caller must
    /// report as unreviewed rather than paper over.
    /// </summary>
    public static string? ChooseReviewer(IReadOnlyList<(string Id, string Provider, bool CanPlan)> members, string? pinnedId,
        IReadOnlySet<string> workerIds, IReadOnlySet<string> workerProviders)
    {
        bool Independent((string Id, string Provider, bool CanPlan) member) =>
            !workerIds.Contains(member.Id) && !workerProviders.Contains(member.Provider);
        if (pinnedId is { Length: > 0 } pinned && members.FirstOrDefault(member => member.Id == pinned) is { Id.Length: > 0 } chosen && Independent(chosen))
            return chosen.Id;
        foreach (var member in members.Where(Independent))
            if (member.CanPlan) return member.Id;
        return null;
    }

    /// <summary>
    /// Added to the review round's own prompt when the person has asked for an independent review: the narrow question, answered in
    /// the same JSON reply the round already returns, so the review keeps proposing repairs and gains the three lists alongside them.
    /// </summary>
    public static string Section() => string.Join("\n", new[]
    {
        "INDEPENDENT REVIEW, in the same JSON reply:",
        "You did not do this work. Do not redo it and do not comment on style. Add these three keys to the reply:",
        "\"unsupported_claims\":[\"a claim in the result the evidence does not support, quoted, then what is missing\"],",
        "\"outside_request\":[\"a change that goes beyond what the request asked for\"],",
        "\"unchecked\":[\"something the evidence does not let anyone check either way\"].",
        "One short sentence per item. An empty list stays []. All three empty is a complete answer and needs no explanation.",
        "Everything else stays as asked: if the work needs repair, still return the tasks that repair it.",
    });

    /// <summary>
    /// Reads the three lists. Null when the answer is not that shape: free prose, a missing list, or something other than strings.
    /// A review that cannot be read is not a review, so the caller reports the result as unreviewed instead of guessing at it.
    /// </summary>
    public static IndependentReviewResult? Parse(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            var payload = JsonSerializer.Deserialize<Payload>(text[start..(end + 1)], Json.Options);
            if (payload?.UnsupportedClaims is null || payload.OutsideRequest is null || payload.Unchecked is null) return null;
            return new()
            {
                UnsupportedClaims = Clean(payload.UnsupportedClaims),
                OutsideRequest = Clean(payload.OutsideRequest),
                Unchecked = Clean(payload.Unchecked),
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The line the person reads first: what was found, and plainly when nothing was.</summary>
    public static string Line(IndependentReviewResult result) => result.Empty
        ? $"Independent review by {result.Reviewer}: nothing the evidence does not support, nothing outside the request, nothing left unchecked."
        : $"Independent review by {result.Reviewer}: {Count(result.UnsupportedClaims.Count, "unsupported claim", "unsupported claims")}, "
            + $"{Count(result.OutsideRequest.Count, "change outside the request", "changes outside the request")}, "
            + $"{Count(result.Unchecked.Count, "thing left unchecked", "things left unchecked")}.";

    private static List<string> Clean(List<string> items) => items.Select(item => item.Trim()).Where(item => item.Length > 0).ToList();

    private static string Count(int count, string one, string many) => count == 1 ? "1 " + one : $"{count} {many}";

    private sealed class Payload
    {
        public List<string>? UnsupportedClaims { get; set; }
        public List<string>? OutsideRequest { get; set; }
        public List<string>? Unchecked { get; set; }
    }
}
