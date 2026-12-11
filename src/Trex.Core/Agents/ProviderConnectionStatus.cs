using System.Net.Sockets;
using Trex.Core.Sessions;

namespace Trex.Core.Agents;

public static class ProviderConnectionStatus
{
    internal static ProviderFailure? FromTransportError(string evidence, bool streamIncomplete = false)
    {
        if (QuotaSignal(evidence) is { } quota) return quota;
        if (Has("EAI_AGAIN") || Has("ENOTFOUND") || Has("name resolution") || Has("could not resolve host") || Has("no such host is known"))
            return new(AgentAvailabilityState.Disconnected, "dns_failure");
        if (Has("ENETUNREACH") || Has("network is unreachable") || Has("network is down"))
            return new(AgentAvailabilityState.Disconnected, "network_unreachable");
        if (Has("ECONNREFUSED") || Has("actively refused") || Has("connection refused") || Has("failed to connect") || Has("proxy connection"))
            return new(AgentAvailabilityState.Disconnected, "endpoint_unreachable");
        if (Has("ETIMEDOUT") || Has("connection timed out") || Has("connect timeout"))
            return new(AgentAvailabilityState.NotResponding, "connection_timeout");
        // OpenCode reports a dropped provider connection as a structured error whose whole message is "Transport" (seen with its free
        // routes, which recover seconds later); Node's fetch says "fetch failed" or "socket hang up". These are interruptions to reconnect
        // after, not reasons to end the request.
        if (evidence.Split('\n').Any(line => line.Trim().Equals("Transport", StringComparison.OrdinalIgnoreCase))
            || Has("TransportError") || Has("fetch failed") || Has("socket hang up") || Has("APIConnectionError") || Has("UND_ERR_SOCKET"))
            return new(AgentAvailabilityState.Disconnected, "stream_interrupted");
        if (streamIncomplete || Has("stream disconnected") || Has("stream interrupted") || Has("ECONNRESET") || Has("connection reset") || Has("response ended prematurely"))
            return new(AgentAvailabilityState.Disconnected, "stream_interrupted");
        return null;

        bool Has(string value) => evidence.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Quota and rate-limit refusals written by agent CLIs to their diagnostic stream (never the assistant's reply).
    /// Exhausted usage is not retried in the same request; a rate limit is temporary.
    /// </summary>
    internal static ProviderFailure? QuotaSignal(string diagnostics)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(diagnostics,
                @"usage limit (?:reached|exceeded)|hit your usage limit|quota (?:exceeded|exhausted|reached)|exceeded your current quota|insufficient_quota|RESOURCE_EXHAUSTED|credit balance is too low|out of credits|limit reached for",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)))
            return new(AgentAvailabilityState.UsageExhausted, "usage_limit_reached");
        if (System.Text.RegularExpressions.Regex.IsMatch(diagnostics, @"rate[ _-]?limit(?:ed| exceeded| reached)|too many requests|HTTP 429|status(?: code)?[: ]+429",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)))
            return new(AgentAvailabilityState.RateLimited, "rate_limited");
        return null;
    }

    internal static ProviderFailure FromHttpTransport(HttpRequestException error)
    {
        if (error.HttpRequestError == HttpRequestError.NameResolutionError) return new(AgentAvailabilityState.Disconnected, "dns_failure");
        if (error.HttpRequestError == HttpRequestError.ResponseEnded) return new(AgentAvailabilityState.Disconnected, "stream_interrupted");
        if (error.InnerException is SocketException socket)
            return socket.SocketErrorCode switch
            {
                SocketError.NetworkDown or SocketError.NetworkUnreachable => new(AgentAvailabilityState.Disconnected, "network_unreachable"),
                SocketError.TimedOut => new(AgentAvailabilityState.NotResponding, "connection_timeout"),
                SocketError.ConnectionReset or SocketError.ConnectionAborted => new(AgentAvailabilityState.Disconnected, "stream_interrupted"),
                _ => new(AgentAvailabilityState.Disconnected, "endpoint_unreachable"),
            };
        return new(AgentAvailabilityState.Disconnected, "endpoint_unreachable");
    }

    internal static bool RequiresExplicitContinuation(ProviderFailure? failure) => IsTransportInterruption(failure?.Code);

    public static bool IsTransportInterruption(string? code) => code is
        "dns_failure" or "network_unreachable" or "endpoint_unreachable" or "connection_timeout" or "stream_interrupted" or "session.interrupted";

    public static string Describe(RunRecord run) => run.Outcome is nameof(RunOutcome.Ok) or nameof(RunOutcome.Cancelled)
        ? "" : run.ProviderFailureCode switch
    {
        "dns_failure" => "Provider address could not be resolved · Your work is saved.",
        "network_unreachable" => "Network unreachable · Your work is saved.",
        "endpoint_unreachable" => "Provider endpoint unreachable · Your work is saved.",
        "connection_timeout" => "Provider connection timed out · Your work is saved.",
        "stream_interrupted" or "session.interrupted" => "Provider connection interrupted · Your work is saved.",
        _ when run.Outcome == nameof(RunOutcome.AuthRequired) => "Provider sign-in required.",
        _ when run.Outcome == nameof(RunOutcome.TimedOut) => "Provider timed out · Your work is saved.",
        _ when run.ProviderAvailability == AgentAvailabilityState.RateLimited => "Provider rate limited · Your work is saved.",
        _ when run.ProviderAvailability == AgentAvailabilityState.UsageExhausted => "Provider quota exhausted · Your work is saved.",
        _ when run.ProviderAvailability == AgentAvailabilityState.TemporarilyUnavailable => "Provider unavailable · Your work is saved.",
        _ when run.ProviderAvailability is null or AgentAvailabilityState.Unknown
            && run.ProcessOutcome == nameof(Trex.Core.Runtime.ProcessOutcome.ExitNonZero) => "Provider process stopped · Your work is saved.",
        _ => "",
    };
}
