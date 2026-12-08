using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Every permission string is written from what the host actually intercepts. A string that promises a gate T-Rex does not implement fails here,
/// because a native agent's own shell never passes through T-Rex.
/// </summary>
public sealed class NativeAccessWordingTests
{
    /// <summary>Phrases that promise a gate the host does not implement.</summary>
    private static readonly string[] Promises =
    [
        "asks T-Rex about anything else", "asks T-Rex about anything", "asks before each", "always asks", "asks you before every", "will ask before",
    ];

    public static IEnumerable<object[]> EveryPermissionText()
    {
        yield return [NativeAccess.StandardAllows];
        yield return [NativeAccess.ManagedToolsOnly];
        yield return [FullAccessPolicy.GrantConfirmation];
        foreach (var agent in NativeAccess.Agents)
            foreach (var level in new[] { NativeAccessLevel.Standard, NativeAccessLevel.Extended, NativeAccessLevel.Full })
            {
                var contract = NativeAccess.Contract(agent, level);
                yield return [contract.Allows];
                yield return [NativeAccess.ConsentText(contract)];
            }
    }

    [Theory]
    [MemberData(nameof(EveryPermissionText))]
    public void No_permission_text_promises_a_gate_the_host_does_not_implement(string text)
    {
        foreach (var promise in Promises) Assert.DoesNotContain(promise, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_gated_list_is_the_one_the_host_intercepts()
    {
        // ManagedToolsOnly is the wording every surface shares, and it names exactly the intercepted calls.
        foreach (var item in NativeAccess.Intercepted) Assert.Contains(item, NativeAccess.ManagedToolsOnly);
        Assert.Contains("own shell", NativeAccess.ManagedToolsOnly);
        Assert.Contains("does not pass through them", NativeAccess.ManagedToolsOnly);
    }

    [Fact]
    public void The_default_level_names_what_stays_gated_and_what_does_not()
    {
        Assert.Contains("own shell", NativeAccess.StandardAllows);
        Assert.Contains("neither sees nor approves", NativeAccess.StandardAllows);
        foreach (var item in NativeAccess.Intercepted) Assert.Contains(item, NativeAccess.StandardAllows);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("claude-code")]
    [InlineData("antigravity")]
    public void A_full_level_states_that_the_agent_acts_without_a_per_action_approval(string agent)
    {
        var contract = NativeAccess.Contract(agent, NativeAccessLevel.Full);
        Assert.Equal(NativeAccessLevel.Full, contract.Level);
        Assert.Contains("without asking", contract.Allows);
        Assert.Contains("your account can reach", contract.Allows);
        Assert.NotEmpty(contract.Flags);
    }
}
