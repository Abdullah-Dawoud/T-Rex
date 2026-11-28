namespace Trex.Core.Agents;

public enum AgentAvailabilityState
{
    Unknown, Healthy, Busy, NotResponding, Disconnected, AuthenticationRequired,
    RateLimited, UsageExhausted, TemporarilyUnavailable, UnsupportedCapability, AdapterConfigurationError, PermissionBlocked,
}

/// <summary>Provider or transport evidence, not a prediction of quota or a model-quality rank.</summary>
public sealed record ProviderFailure(AgentAvailabilityState State, string Code = "", DateTimeOffset? RetryAfter = null);

public static class AgentAvailability
{
    public static ProviderFailure FromResult(AgentRunResult result) => result.Failure ?? new(result.Outcome switch
    {
        RunOutcome.Ok when result.Success => AgentAvailabilityState.Healthy,
        RunOutcome.AuthRequired => AgentAvailabilityState.AuthenticationRequired,
        RunOutcome.TimedOut => AgentAvailabilityState.NotResponding,
        RunOutcome.StartFailed => AgentAvailabilityState.Disconnected,
        RunOutcome.Unavailable => AgentAvailabilityState.TemporarilyUnavailable,
        _ => AgentAvailabilityState.Unknown,
    });

    /// <summary>Only structured HTTP status/error codes establish rate/quota state. Never parse assistant claims.</summary>
    public static ProviderFailure HttpFailure(int status, string code, DateTimeOffset? retryAfter = null) => new(
        code is "insufficient_quota" or "usage_limit_reached" or "quota_exceeded" ? AgentAvailabilityState.UsageExhausted
        : status is 401 or 403 ? AgentAvailabilityState.AuthenticationRequired
        : status == 429 ? AgentAvailabilityState.RateLimited
        : status >= 500 ? AgentAvailabilityState.TemporarilyUnavailable
        : AgentAvailabilityState.Unknown, code, retryAfter);
}
