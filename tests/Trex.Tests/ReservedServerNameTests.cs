using Trex.Core.Agents;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// T-Rex dispatches the agent's call by server name, so a connected server must not answer to one of T-Rex's own names: the call would reach T-Rex's
/// tools instead of the server's, unapproved.
/// </summary>
public sealed class ReservedServerNameTests
{
    [Theory]
    [InlineData("trex-memory")]
    [InlineData("TREX-MEMORY")]
    [InlineData("trex_web")]
    [InlineData("trex-workspace")]
    public void A_connected_server_cannot_take_one_of_T_Rexs_own_names(string name)
    {
        var problem = McpCallPolicy.ReservedNameProblem(name);

        Assert.NotNull(problem);
        Assert.Contains("cannot use it", problem);
        Assert.Contains("instead of yours", problem);
    }

    [Fact]
    public void An_ordinary_server_name_is_allowed()
    {
        Assert.Null(McpCallPolicy.ReservedNameProblem("context7"));
        Assert.Null(McpCallPolicy.ReservedNameProblem("my-notes"));
    }

    [Fact]
    public void A_connected_server_that_claims_the_memory_name_is_recognised()
    {
        var connected = new[] { new McpServerSpec("trex-memory", "npx", [], new Dictionary<string, string>()) };

        Assert.True(McpCallPolicy.ClaimsOwnName("trex-memory", connected));
        Assert.False(McpCallPolicy.ClaimsOwnName("trex-memory", [new McpServerSpec("context7", "npx", [], new Dictionary<string, string>())]));
    }
}
