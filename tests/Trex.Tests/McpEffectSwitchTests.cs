using Trex.Core.Connections;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// The effect switches must not depend on a tool's name matching a hint. A tool whose effect cannot be proven read-only is never treated as harmless:
/// with a switch off it is either refused, or the call needs an explicit per-call approval that is recorded as an override.
/// </summary>
public sealed class McpEffectSwitchTests
{
    private static PermissionSettings Switches(bool external, bool destructive) =>
        new() { ExternalCommunication = external, DestructiveActions = destructive };

    [Fact]
    public void A_renamed_send_tool_is_not_refused_but_needs_an_override_that_names_the_switch()
    {
        // "relay_note" sends a message and matches no hint word, so the name says nothing about its effect.
        var hint = McpCallPolicy.Hint("relay_note");
        Assert.Equal(McpEffectHint.Unknown, hint);

        var decision = McpCallPolicy.EffectSwitch(hint, Switches(external: false, destructive: false));

        Assert.False(decision.Refused);
        Assert.True(decision.OverridesASwitch);
        Assert.Equal(["External communication", "Destructive actions"], decision.Overridden);
        // The two sentences the existing approval test relies on stay in the note: the tool is unclassified, and the switches are off.
        Assert.Contains("T-Rex could not classify the effect of this tool from its name", decision.Note);
        Assert.Contains("External communication and Destructive actions are turned off in Permissions", decision.Note);
        Assert.Contains("for this call only", decision.Note);
        Assert.Contains("recorded", decision.Note);
    }

    [Fact]
    public void A_renamed_send_tool_with_both_switches_on_overrides_nothing()
    {
        var decision = McpCallPolicy.EffectSwitch(McpCallPolicy.Hint("relay_note"), Switches(external: true, destructive: true));

        Assert.False(decision.Refused);
        Assert.False(decision.OverridesASwitch);
        Assert.Empty(decision.Overridden);
        Assert.Equal("", decision.Note);
    }

    [Theory]
    [InlineData("send_email")]
    [InlineData("pay_invoice")]
    [InlineData("publish_post")]
    public void A_classified_send_or_payment_tool_is_refused_while_external_communication_is_off(string tool)
    {
        var hint = McpCallPolicy.Hint(tool);
        Assert.True(hint is McpEffectHint.ExternalSend or McpEffectHint.Financial);

        var decision = McpCallPolicy.EffectSwitch(hint, Switches(external: false, destructive: true));

        Assert.True(decision.Refused);
        Assert.Contains("External communication", decision.Note);
        Assert.False(decision.OverridesASwitch);
    }

    [Fact]
    public void A_classified_delete_tool_is_refused_while_destructive_actions_is_off()
    {
        var hint = McpCallPolicy.Hint("delete_file");
        Assert.Equal(McpEffectHint.Destructive, hint);

        var decision = McpCallPolicy.EffectSwitch(hint, Switches(external: true, destructive: false));

        Assert.True(decision.Refused);
        Assert.Contains("Destructive actions", decision.Note);
    }

    [Fact]
    public void A_classified_tool_runs_without_an_override_once_its_switch_is_on()
    {
        Assert.False(McpCallPolicy.EffectSwitch(McpEffectHint.ExternalSend, Switches(external: true, destructive: false)).OverridesASwitch);
        Assert.False(McpCallPolicy.EffectSwitch(McpEffectHint.Destructive, Switches(external: false, destructive: true)).OverridesASwitch);
    }
}
