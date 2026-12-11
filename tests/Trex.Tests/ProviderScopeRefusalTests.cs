using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>
/// A 403 is two different facts. A signed-in account that may not do this needs a permission, not a sign-in, and the provider says
/// which it is in its own error code. These checks fail if that distinction is flattened again.
/// </summary>
public sealed class ProviderScopeRefusalTests
{
    [Theory]
    [InlineData("insufficient_scope")]
    [InlineData("permission_denied")]
    [InlineData("access_denied")]
    public void A_403_the_provider_explains_as_a_scope_or_permission_refusal_is_a_permission_block(string code)
    {
        var failure = AgentAvailability.HttpFailure(403, code);
        Assert.Equal(AgentAvailabilityState.PermissionBlocked, failure.State);
        // The provider's own code travels with it, so the wording can say what was refused instead of inventing a cause.
        Assert.Equal(code, failure.Code);
    }

    [Theory]
    [InlineData(403, "")]
    [InlineData(403, "forbidden")]
    [InlineData(401, "")]
    [InlineData(401, "insufficient_scope")]
    public void Without_a_scope_refusal_a_403_or_401_still_means_sign_in(int status, string code) =>
        Assert.Equal(AgentAvailabilityState.AuthenticationRequired, AgentAvailability.HttpFailure(status, code).State);

    [Theory]
    [InlineData(429, "insufficient_scope")]
    [InlineData(429, "")]
    public void A_limit_status_stays_a_limit_whatever_else_the_body_says(int status, string code) =>
        Assert.Equal(AgentAvailabilityState.RateLimited, AgentAvailability.HttpFailure(status, code).State);

    [Fact]
    public void A_permission_block_never_reads_as_healthy_and_never_starts_a_cooldown()
    {
        Assert.NotEqual(AgentAvailabilityState.Healthy, AgentAvailability.HttpFailure(403, "insufficient_scope").State);
        // A permission block says nothing about the provider's health, so the registry records it without a retry time.
        var signal = AgentAvailability.HttpFailure(403, "insufficient_scope");
        Assert.Null(signal.RetryAfter);
    }
}
