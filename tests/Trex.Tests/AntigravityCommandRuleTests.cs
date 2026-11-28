using Trex.Core.Agents;

namespace Trex.Tests;

public sealed class AntigravityCommandRuleTests
{
    [Fact]
    public void Runs_without_command_permission_tell_the_agent_to_use_file_tools_not_a_shell()
    {
        Assert.Contains("do not call run_command", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = false }));
        Assert.Equal("", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true }));
        // Commands allowed but no Full Access grant: agy only runs the read-only probes, so the agent is told to use file tools.
        Assert.Contains("only version checks", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true }));
        Assert.Equal("", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowCommands = false, WorkspaceMcpOnly = true }));
    }
}
