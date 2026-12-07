using System.Text.Json;
using Trex.Core.Sessions;

namespace Trex.Tests;

// Work order item 117: a choice without an id made Normalize reject the whole clarification card.
public sealed class QuestionOptionIdTests
{
    [Fact]
    public void Choices_with_labels_and_no_ids_become_a_card_with_working_choices()
    {
        using var json = JsonDocument.Parse("""
            {"questions":[{"prompt":"Which colour?","options":[{"label":"Red"},{"id":"option-1","label":"Blue"},{"label":"Green"}]}]}
            """);

        var question = Assert.Single(InteractiveQuestions.Parse(json.RootElement));

        Assert.Equal(["Red", "Blue", "Green"], question.Options.Select(option => option.Label));
        Assert.Equal(3, question.Options.Select(option => option.Id).Distinct().Count());
        Assert.All(question.Options, option => Assert.False(string.IsNullOrWhiteSpace(option.Id)));
        Assert.Equal("option-1", question.Options[1].Id);
        question.Selected.Add(question.Options[2].Id);
        Assert.Equal("", InteractiveQuestions.Validate(question));
    }
}
