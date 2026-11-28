using Xunit;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

public sealed class LiveControlUiTests
{
    private static readonly SlashEntry Skill = new("/frontend-design", "Design pages", "skill", "frontend-design");

    [Fact]
    public void Typing_a_slash_lists_every_built_in_command_and_loaded_skills()
    {
        var all = SlashCommands.Match("/", [Skill]).Select(entry => entry.Command).ToList();
        foreach (var command in new[] { "/compact", "/context", "/clear", "/plan", "/status", "/frontend-design" }) Assert.Contains(command, all);
    }

    [Fact]
    public void The_menu_filters_by_prefix_and_closes_once_a_space_is_typed()
    {
        Assert.Equal(["/compact", "/context"], SlashCommands.Match("/co", []).Select(entry => entry.Command));
        Assert.Empty(SlashCommands.Match("/plan build", []));
        Assert.Empty(SlashCommands.Match("hello /plan", []));
        Assert.False(SlashCommands.IsOpen("/plan x"));
    }

    [Fact]
    public void A_command_with_text_is_split_into_command_and_arguments()
    {
        var parsed = SlashCommands.Parse("/plan  build a site", []);
        Assert.Equal("/plan", parsed!.Value.Entry.Command);
        Assert.Equal("build a site", parsed.Value.Arguments);
        Assert.Null(SlashCommands.Parse("/unknown", []));
        Assert.Equal("/frontend-design", SlashCommands.SkillCommand("Frontend Design"));
    }

    [Fact]
    public void The_plan_bar_counts_and_names_status_words()
    {
        var tasks = new List<TaskItem>
        {
            new() { Id = "t1", Title = "One", State = TaskState.Done },
            new() { Id = "t2", Title = "Two", State = TaskState.Running, Started = DateTimeOffset.UtcNow },
            new() { Id = "t3", Title = "Three", State = TaskState.Queued },
        };
        var plan = PlanSnapshot.Build("goal", tasks, []);
        Assert.Equal("Plan · 1 of 3 done · 2 left", LivePlanBar.SummaryLine(plan));
        Assert.Equal("t2", LivePlanBar.ActiveTask(plan)!.Task.Id);
        Assert.Equal("In Progress", LivePlanBar.StatusWord(PlanStatus.Running));
        Assert.Equal("Pending", LivePlanBar.StatusWord(PlanStatus.Pending));
        Assert.Equal("Completed", LivePlanBar.StatusWord(PlanStatus.Completed));
    }

    [Fact]
    public void A_compacted_conversation_sends_its_summary_instead_of_older_turns()
    {
        var old = new Session { Request = "very old request", Outcome = new() { Reason = "old result" } };
        var compacted = new Session { Request = "middle", Outcome = new() { Reason = "mid result" }, CompactedSummary = "- Asked: very old request" };
        var latest = new Session { Request = "newest", Outcome = new() { Reason = "new result" } };
        var context = Workspace.ConversationContext([old, compacted, latest]);
        Assert.Contains("CONVERSATION SUMMARY", context);
        Assert.Contains("very old request", context);
        Assert.Contains("newest", context);
        Assert.DoesNotContain("old result", context);
        Assert.DoesNotContain("mid result", context);
    }

    [Fact]
    public void Wheel_up_scrolls_a_sideways_only_region_right_and_wheel_down_scrolls_it_left()
    {
        var extent = new Avalonia.Size(1000, 40); var viewport = new Avalonia.Size(300, 40);
        Assert.True(Trex.Desktop.Ui.WheelScroll.NextOffset(extent, viewport, new(100, 0), new(0, 1)) > 100);
        Assert.True(Trex.Desktop.Ui.WheelScroll.NextOffset(extent, viewport, new(100, 0), new(0, -1)) < 100);
        Assert.Equal(0, Trex.Desktop.Ui.WheelScroll.NextOffset(extent, viewport, new(10, 0), new(0, -5)));
        Assert.Equal(700, Trex.Desktop.Ui.WheelScroll.NextOffset(extent, viewport, new(690, 0), new(0, 5)));
        // A region that also scrolls vertically, or has nothing to scroll sideways, keeps the normal wheel.
        Assert.Null(Trex.Desktop.Ui.WheelScroll.NextOffset(new(1000, 900), new(300, 400), new(0, 0), new(0, 1)));
        Assert.Null(Trex.Desktop.Ui.WheelScroll.NextOffset(new(300, 40), new(300, 40), new(0, 0), new(0, 1)));
    }

    [Fact]
    public void The_terminal_theme_matches_the_surface_so_erased_cells_never_show_as_black_blocks()
    {
        var theme = Trex.Desktop.Pages.NativeTerminalPane.SafeOptions().Theme;
        Assert.Equal("#111720", theme.Background);
        Assert.False(string.IsNullOrEmpty(theme.Foreground));
    }
}
