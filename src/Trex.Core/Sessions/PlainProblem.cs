using System.Text.RegularExpressions;

namespace Trex.Core.Sessions;

/// <summary>
/// One plain sentence for a request an agent could not finish: what happened and what to do now. The provider's own words stay in the technical
/// details. It reads only the reason of a call that did not succeed, never an agent's answer.
/// </summary>
public static partial class PlainProblem
{
    /// <summary>The sentence for this request, or "" when nothing here knows a better one than what the request already says.</summary>
    public static string For(Session session)
    {
        if (session.Status is not (SessionStatus.Failed or SessionStatus.StartFailed)) return "";
        // Recorded by earlier versions, which refused a plan over its form.
        if (session.Outcome?.Reason.StartsWith("The leader returned an invalid plan twice", StringComparison.Ordinal) == true)
            return $"T-Rex did not understand the shape of {session.Leader}'s reply. That was T-Rex's mistake, not yours, and it is fixed: send it again.";
        if (session.Runs.LastOrDefault() is { Outcome: not ("Ok" or "Cancelled") } run) return Of(run.Reason, run.Agent);
        // No call was made at all: the reason is T-Rex's own sentence.
        return session.Runs.Count == 0 ? Of(session.Outcome?.Reason ?? "", session.Leader) : "";
    }

    public static string Of(string reason, string agent)
    {
        if (agent.Length == 0) agent = "The agent";
        bool Has(params string[] words) => words.Any(word => reason.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (Has("used up the consumption you allowed"))
            return $"{agent} reached the share of its quota you let T-Rex use. Raise Consumption on its card in AI Team, or choose another agent.";
        if (Has("requires usage credits", "insufficient_quota", "HTTP 402"))
            return $"This model needs paid credits in {agent}. Choose another model and send it again.";
        if (Has("usage limit", "weekly limit", "session limit", "hit your limit", "quota exceeded", "usage_limit_reached"))
        {
            var resets = Resets().Match(reason);
            return $"{agent} has used up its limit{(resets.Success ? $" ({resets.Value.Trim()})" : "")}. Choose another agent, or continue when the limit resets.";
        }
        if (Has("not eligible", "verify your account")) return $"{agent} does not accept this account yet. Verify the account with its provider, or choose another agent.";
        if (Has("failed to authenticate", "session expired", "needs sign-in", "not signed in", "not logged in", "HTTP 401"))
            return $"{agent} is signed out. Sign in to it once from AI Team, then send your message again.";
        if (Has("invalid model selection", "model unavailable", "model not found", "Adapter configuration error"))
            return $"{agent} does not offer this model with these settings. Choose another model and send it again.";
        if (Has("code 503", "no capacity", "temporary provider unavailability", "overloaded", "HTTP 503", "HTTP 529"))
            return $"{agent}'s service is busy right now. Try again in a minute, or choose another agent.";
        if (Has("ConnectionRefused", "unable to connect", "exit code 1. Transport", "connection interrupted", "network", "request failed: Post"))
            return $"The connection to {agent} was lost. Check the internet, then continue.";
        if (Has("without returning a result", "Step interrupted", "empty conversation id"))
            return $"{agent} stopped before it answered. Send it again, or choose another agent.";
        return "";
    }

    [GeneratedRegex(@"resets?\s+(?!when)[^.\n]{1,60}", RegexOptions.IgnoreCase)]
    private static partial Regex Resets();
}
