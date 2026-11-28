using Trex.Core.Orchestration;

namespace Trex.Tests;

public class SkillMatchingTests
{
    private static bool Relevant(string skill, string request, ChatMode mode = ChatMode.Auto) =>
        SkillRelevance.IsRelevant(skill, RequestClassifier.Classify(request, mode), request);

    [Theory]
    [InlineData("custom-blender-export")]
    [InlineData("custom-blender-modeling")]
    [InlineData("custom-blender-cameras")]
    [InlineData("custom-remotion-render")]
    [InlineData("pdf-documents")]
    [InlineData("some-unknown-specialist-skill")]
    public void A_general_question_matches_no_specialist_skill(string skill)
    {
        Assert.False(Relevant(skill, "what can u do for me ?"));
        Assert.False(Relevant(skill, "hi"));
    }

    [Theory]
    [InlineData("custom-blender-export", "Export the Blender scene as glb")]
    [InlineData("custom-remotion-render", "Make a 10 second reel with animated titles")]
    [InlineData("pdf-documents", "Merge these pdf files")]
    public void A_request_that_names_the_subject_still_matches(string skill, string request) =>
        Assert.True(Relevant(skill, request));

    [Fact]
    public void An_unknown_skill_matches_only_when_a_distinctive_word_of_its_name_is_in_the_request()
    {
        Assert.True(SkillRelevance.NamesSubject("acme-invoice-helper", "please create an invoice for March"));
        Assert.False(SkillRelevance.NamesSubject("acme-invoice-helper", "what can u do for me ?"));
        Assert.False(SkillRelevance.NamesSubject("custom-skill-workflow", "custom skill workflow best practices"));
    }
}
