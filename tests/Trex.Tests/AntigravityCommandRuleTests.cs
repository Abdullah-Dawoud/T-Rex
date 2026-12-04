using Trex.Core.Agents;

namespace Trex.Tests;

public sealed class AntigravityCommandRuleTests
{
    [Fact]
    public void Standard_runs_get_guidance_about_commands_and_never_a_stated_limit()
    {
        var standard = AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true });
        Assert.Contains("read-only checks", standard);
        Assert.Contains("file tools", standard);
        // Never a limit the agent does not have.
        Assert.DoesNotContain("not permitted", standard);
        Assert.DoesNotContain("do not call run_command", standard);
        Assert.Equal(standard, AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = false, AllowCommands = false }));
        Assert.Equal("", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowWrites = true, AllowCommands = true, AllowNativeWorkspaceAutonomy = true }));
        Assert.Equal("", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", NativeAccess = NativeAccessLevel.Full }));
        Assert.Equal("", AntigravityAdapter.CommandRule(new AgentInvocation { Prompt = "x", WorkingDirectory = "fixture", AllowAnyCommand = true }));
    }
}
