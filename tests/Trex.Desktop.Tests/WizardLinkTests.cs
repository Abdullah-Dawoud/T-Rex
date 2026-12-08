using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Trex.Core.Memory;
using Avalonia.Headless.XUnit;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Item 172: a non-https link made a wizard button do nothing, silently.</summary>
public sealed class WizardLinkTests
{
    [Theory]
    [InlineData("https://example.com/setup", true)]
    [InlineData("http://example.com/setup", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void Only_https_links_open(string url, bool opens) => Assert.Equal(opens, ConnectWizard.SafeLink(url) is not null);

    [Fact]
    public void The_refusal_says_why() => Assert.Contains("https", ConnectWizard.NotHttpsText);
}

/// <summary>Item 162: a failed step offers one primary action, the next thing to do, and the rest as secondary.</summary>
public sealed class ConnectWizardFailureActionTests
{
    [AvaloniaFact]
    public void A_failure_row_has_exactly_one_primary_action()
    {
        var retry = new Button(); retry.Classes.Add("subtle");
        var guide = new Button(); guide.Classes.Add("primary");
        var actions = ConnectWizard.FailureActions(retry, guide);
        Assert.Single(actions, action => action.Classes.Contains("primary"));
        Assert.True(actions[0].Classes.Contains("primary"), "The action the sentence names first is the primary one.");
        Assert.Contains("subtle", actions[1].Classes);
    }

    [AvaloniaFact]
    public void A_single_action_failure_is_still_a_primary()
    {
        var only = new Button(); only.Classes.Add("subtle");
        var actions = ConnectWizard.FailureActions(only);
        Assert.Single(actions);
        Assert.Contains("primary", actions[0].Classes);
    }
}

/// <summary>Item 198: a conflict is two records to read, and each button says what it does instead of quoting the record.</summary>
public sealed class ConflictCardTests
{
    private static MemorySource Source() => new("manual", "test", "Test");

    private static MemoryConflict Conflict() => new(
        new MemoryRecord { Source = Source(), Id = "a", Content = "Deploys go out on Fridays after the release review, never during it." },
        new MemoryRecord { Source = Source(), Id = "b", Content = "Deploys never go out on Fridays; they wait for Monday morning." },
        "Two saved statements about when a deploy may go out disagree.");

    [AvaloniaFact]
    public void The_buttons_say_what_they_do_and_the_records_are_readable()
    {
        var card = MemoryPage.ConflictCard(Conflict(), (_, _) => { });
        var window = new Window { Content = card };
        window.Show();
        try
        {
            var labels = window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToArray();
            Assert.Contains(labels, label => label == "Inspect the first record");
            Assert.Contains(labels, label => label == "Inspect the second record");
            Assert.Contains(labels, label => label.StartsWith("Deploys go out on Fridays", StringComparison.Ordinal));
            Assert.Contains(labels, label => label.StartsWith("Deploys never go out on Fridays", StringComparison.Ordinal));
            Assert.DoesNotContain(labels, label => label.StartsWith("Inspect the first record · ", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_long_record_is_cut_where_it_ends_and_says_so()
    {
        var longRecord = new MemoryConflict(
            new MemoryRecord { Source = Source(), Id = "a", Content = new string('a', 400) },
            new MemoryRecord { Source = Source(), Id = "b", Content = "short" },
            "reason");
        var window = new Window { Content = MemoryPage.ConflictCard(longRecord, (_, _) => { }) };
        window.Show();
        try
        {
            var excerpt = window.GetVisualDescendants().OfType<TextBlock>()
                .Select(text => text.Text ?? "").Single(text => text.StartsWith("aaa", StringComparison.Ordinal));
            Assert.EndsWith("\u2026", excerpt);
            Assert.True(excerpt.Length <= 241, "The excerpt is cut at the limit, not left whole in the card.");
        }
        finally { window.Close(); }
    }
}
