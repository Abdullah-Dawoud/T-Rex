using Trex.Core.Orchestration;

namespace Trex.Tests;

public class AutoFreedomTests
{
    [Theory]
    [InlineData("Should we add a login page to this project?")]
    [InlineData("Is it ok if you fix the typo in README.md?")]
    public void Auto_sends_a_question_that_names_a_change_to_the_team(string request) =>
        Assert.Equal(RequestKind.Build, RequestClassifier.Classify(request, ChatMode.Auto).Kind);

    [Theory]
    [InlineData("How does the login page work?")]
    [InlineData("Explain what the fix did")]
    [InlineData("What makes a good video ad?")]
    public void Auto_sends_an_explanatory_question_to_the_planner_which_may_answer_directly(string request) =>
        Assert.Equal(RequestKind.Build, RequestClassifier.Classify(request, ChatMode.Auto).Kind);

    [Fact]
    public void Ask_and_Plan_stay_read_only_even_when_the_text_asks_for_changes()
    {
        var ask = RequestClassifier.Classify("implement authentication", ChatMode.Ask);
        Assert.Equal(RequestKind.Question, ask.Kind);
        Assert.False(ask.Has(NeededCapability.EditProject));
        var plan = RequestClassifier.Classify("implement authentication", ChatMode.Plan);
        Assert.Equal(RequestKind.Plan, plan.Kind);
        Assert.False(plan.Has(NeededCapability.EditProject));
    }

    [Fact]
    public void A_very_long_message_never_crashes_the_classifier()
    {
        var text = string.Concat(Enumerable.Repeat("i want a short video about ", 4000));
        var intent = RequestClassifier.Classify(text, ChatMode.Auto);
        Assert.NotNull(intent);
    }
}
