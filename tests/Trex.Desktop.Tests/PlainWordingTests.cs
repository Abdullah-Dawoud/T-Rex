using Trex.Core.Orchestration;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The plain-wording pass: the user-test lane quoted these strings as unreadable, and each one now says
/// what the feature does in ordinary words instead of naming internal mechanisms.
/// </summary>
public sealed class PlainWordingTests
{
    [Fact]
    public void The_permission_rows_describe_the_effect_and_never_name_an_agents_own_setting()
    {
        var run = Assert.Single(PermissionsView.Items, item => item.Label == "Run commands").Help;
        Assert.Equal("Agents may run programs such as tests, builds and local servers. Off: agents cannot run commands.", run);
        var mcp = Assert.Single(PermissionsView.Items, item => item.Label == "Use connected tools").Help;
        Assert.Equal("Agents may use the tools you connected. Off: no connected tools for any agent.", mcp);
        Assert.DoesNotContain("permission.bash", run);
    }

    [Fact]
    public void The_trust_banner_asks_one_plain_question()
    {
        Assert.Equal("Let the AI change files and run commands in this folder without asking each time?", HomePage.TrustBannerText);
    }

    [Fact]
    public void Full_access_and_auto_are_explained_without_naming_internal_machinery()
    {
        Assert.Equal("Full Access: the AI can change files, run commands and use the internet here without asking, and it turns on connected tools, the T-Rex control bridge, production tools and installs from T-Rex's own catalog. It never decides which team, skills or tools are chosen. Payments, passwords and publishing still ask when they go through T-Rex's own tools.", FullAccessPolicy.Explanation);
        // The limit matters: a line that implies T-Rex stops payments made outside its own tools over-promises.
        Assert.Contains("go through T-Rex's own tools", FullAccessPolicy.Explanation);
        Assert.Equal("Who works on this request: Auto lets T-Rex choose the team, skills and tools; Manual leaves those choices to you. It never widens what agents may do.", AccessAxes.AutoExplanation);
    }

    [Fact]
    public void The_slash_commands_say_what_they_do_in_plain_words()
    {
        Assert.Equal("Summarise this chat to free up space", SlashCommands.BuiltIn.Single(entry => entry.Command == "/compact").Description);
        Assert.Equal("Show what this chat is using", SlashCommands.BuiltIn.Single(entry => entry.Command == "/context").Description);
    }

    [Fact]
    public void No_user_facing_string_still_names_the_windows_key_store_mechanism()
    {
        Assert.DoesNotContain("DPAPI", PermissionsView.OutsideReadNote);
        Assert.DoesNotContain("permission.bash", PermissionsView.OutsideReadNote);
    }
}
