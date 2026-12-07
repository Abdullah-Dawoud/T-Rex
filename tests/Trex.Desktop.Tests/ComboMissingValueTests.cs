using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Tests;

// Work order item 152: a stored value no longer offered was shown as the first option.
public sealed class ComboMissingValueTests
{
    [AvaloniaFact]
    public void A_deleted_team_stays_visible_as_no_longer_available_and_choosing_it_changes_nothing()
    {
        var changes = new List<string>();
        var combo = Kit.Combo([("team-a", "Team A"), ("team-b", "Team B")], "deleted-team", changes.Add);

        Assert.Equal(Kit.MissingChoiceLabel("deleted-team"), combo.SelectedItem);
        Assert.Equal(3, combo.ItemCount);

        combo.SelectedIndex = 1;
        Assert.Equal(["team-b"], changes);
        combo.SelectedIndex = 2;
        Assert.Equal(["team-b"], changes);
    }

    [AvaloniaFact]
    public void An_offered_value_and_an_empty_default_behave_as_before()
    {
        Assert.Equal("Team B", Kit.Combo([("team-a", "Team A"), ("team-b", "Team B")], "team-b", _ => { }).SelectedItem);
        var none = Kit.Combo([("team-a", "Team A")], "", _ => { });
        Assert.Equal("Team A", none.SelectedItem);
        Assert.Equal(1, none.ItemCount);
    }
}
