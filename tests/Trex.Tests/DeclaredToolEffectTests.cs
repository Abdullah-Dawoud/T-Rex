using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// A connected tool can state what it does: MCP's annotations.destructiveHint and readOnlyHint. That statement is a source, not a guess from
/// the name, so a tool that declares itself destructive is treated as destructive even when its name says nothing. It can only raise the
/// warning: the server controls the declaration, so it never lowers the effect and never skips the per-call question.
/// </summary>
public sealed class DeclaredToolEffectTests
{
    private static McpServerSpec Spec() => new("helper", "helper", [], new Dictionary<string, string>());

    [Fact]
    public void A_tool_that_declares_itself_destructive_is_destructive_even_when_its_name_says_nothing()
    {
        Assert.Equal(McpEffectHint.Unknown, McpCallPolicy.Hint("frobnicate"));
        Assert.Equal(McpEffectHint.Destructive, McpCallPolicy.Hint("frobnicate", declaresDestructive: true));
        Assert.Equal(McpEffectHint.Destructive, McpCallPolicy.Hint("relay_note", declaresDestructive: true));
    }

    [Fact]
    public void A_read_only_declaration_never_lowers_an_effect_the_name_already_shows()
    {
        var tool = new McpToolDescription("delete_file", "removes a file", "{}") { DeclaresReadOnly = true, DeclaresDestructive = false };
        Assert.Equal(McpEffectHint.Destructive, McpCallPolicy.Hint(tool.Name, tool.DeclaresDestructive));
        Assert.Equal(McpEffectHint.Destructive, McpCallPolicy.Hint("delete_file"));
    }

    [Fact]
    public void The_approval_for_a_declared_destructive_call_carries_that_effect_and_the_switches_refuse_it()
    {
        var approval = McpCallPolicy.Request(Spec(), "frobnicate", JsonSerializer.SerializeToElement(new { path = "/tmp/x" }), declaresDestructive: true);
        Assert.Equal(McpEffectHint.Destructive, approval.Hint);
        Assert.Equal(McpEffectHint.Unknown, McpCallPolicy.Request(Spec(), "frobnicate", JsonSerializer.SerializeToElement(new { path = "/tmp/x" })).Hint);

        var off = McpCallPolicy.EffectSwitch(approval.Hint, new PermissionSettings { DestructiveActions = false, ExternalCommunication = true });
        Assert.True(off.Refused);
    }

    [Fact]
    public void A_declared_only_hint_is_flagged_so_a_browser_navigate_is_asked_about_not_refused()
    {
        var args = JsonSerializer.SerializeToElement(new { url = "https://mail.google.com" });
        Assert.True(McpCallPolicy.Request(Spec(), "browser_navigate", args, declaresDestructive: true).DeclaredOnlyDestructive);
        Assert.False(McpCallPolicy.Request(Spec(), "delete_file", args, declaresDestructive: true).DeclaredOnlyDestructive);
        Assert.False(McpCallPolicy.Request(Spec(), "browser_navigate", args).DeclaredOnlyDestructive);
    }

    [Fact]
    public void Only_a_true_annotation_counts_as_a_declaration()
    {
        using var document = JsonDocument.Parse(
            """{"a":{"annotations":{"destructiveHint":true}},"b":{"annotations":{"destructiveHint":false}},"c":{"annotations":{"destructiveHint":"true"}},"d":{}}""");
        var root = document.RootElement;
        Assert.True(McpProbe.Declares(root.GetProperty("a"), "destructiveHint"));
        Assert.False(McpProbe.Declares(root.GetProperty("b"), "destructiveHint"));
        Assert.False(McpProbe.Declares(root.GetProperty("c"), "destructiveHint"));
        Assert.False(McpProbe.Declares(root.GetProperty("d"), "destructiveHint"));
    }

    [Fact]
    public void A_listed_tool_carries_the_declarations_it_sent()
    {
        using var hello = JsonDocument.Parse("""{"result":{"serverInfo":{"name":"helper"},"capabilities":{"tools":{}}}}""");
        using var listed = JsonDocument.Parse("""
            {"result":{"tools":[
              {"name":"frobnicate","description":"","inputSchema":{"type":"object"},"annotations":{"destructiveHint":true}},
              {"name":"lookup","description":"","inputSchema":{"type":"object"},"annotations":{"readOnlyHint":true,"destructiveHint":false}},
              {"name":"plain","description":"","inputSchema":{"type":"object"}}
            ]}}
            """);
        var tools = McpProbe.Result(hello.RootElement, listed.RootElement, Stopwatch.StartNew()).Descriptions;

        Assert.Equal(3, tools.Count);
        Assert.True(tools[0].DeclaresDestructive);
        Assert.False(tools[0].DeclaresReadOnly);
        Assert.False(tools[1].DeclaresDestructive);
        Assert.True(tools[1].DeclaresReadOnly);
        Assert.False(tools[2].DeclaresDestructive || tools[2].DeclaresReadOnly);
        // The declaration decides the effect the user is warned about, not the name.
        Assert.Equal(McpEffectHint.Destructive, McpCallPolicy.Hint(tools[0].Name, tools[0].DeclaresDestructive));
        Assert.Equal(McpEffectHint.Unknown, McpCallPolicy.Hint(tools[2].Name, tools[2].DeclaresDestructive));
    }
}
