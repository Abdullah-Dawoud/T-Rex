using System.Text.Json;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>An agent starts knowing nothing: what it was told of the conversation is what it remembers.</summary>
public sealed class ConversationMemoryTests
{
    private static Session Turn(string request, string answer, string mode = "ask") =>
        new() { Request = request, Mode = mode, Status = SessionStatus.Complete, Outcome = new Outcome { Reason = answer } };

    private static readonly string Options = "## Options\n1. First tool\n" + string.Join("\n", Enumerable.Range(0, 60).Select(i => $"- detail {i} about one of the tools")) + "\n### My recommendation\nTool Alpha. Shall I set it up?";

    [Fact]
    public async Task The_agent_that_does_the_whole_request_is_told_the_earlier_conversation()
    {
        using var sandbox = new Sandbox("remember");
        var prompts = Path.Combine(sandbox.Root, "prompts");
        Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", prompts);
        try
        {
            var core = sandbox.Core();
            core.Settings.Leader = "codex";
            var profile = core.SettingsStore.LoadProject(sandbox.Project);
            var engine = core.CreateRequest(sandbox.Project, "Create notes.txt for the option you recommend", new ScriptedHost(), core.BuildMembers(profile, agentIds: ["codex"]),
                profile, [], [], previousContext: ConversationHistory.Build([Turn("Which tools are there?", Options)]), mode: ChatMode.Build, startInOneSession: true);
            await engine.RunAsync(CancellationToken.None);
            var sent = Directory.GetFiles(prompts, "*.txt").Select(File.ReadAllText).ToList();
            Assert.NotEmpty(sent);
            Assert.All(sent, prompt => Assert.Contains("Tool Alpha", prompt));
            Assert.All(sent, prompt => Assert.Contains("Which tools are there?", prompt));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_PROMPT_DIR", null); }
    }

    [Fact]
    public void The_last_answer_goes_along_whole_with_its_files_and_without_button_code()
    {
        var last = Turn("Make a sound file", "Done.\n```trex-action {\"kind\":\"open_page\",\"label\":\"Open\",\"target\":\"home\"}```\nIt is ready.", "build");
        last.Changes.Add(new FileChange { Path = "hello.mp3", Kind = "added" });
        last.Answers.Add("For social media");
        var text = ConversationHistory.Build([Turn("Which tools are there?", Options), last]);
        Assert.Contains("hello.mp3", text);
        Assert.Contains("For social media", text);
        Assert.DoesNotContain("trex-action", text);
        Assert.Contains("Tool Alpha", ConversationHistory.Build([Turn("Which tools are there?", Options)]));
    }

    [Fact]
    public void A_long_conversation_stays_bounded_and_keeps_its_start_and_its_last_answer()
    {
        var turns = Enumerable.Range(0, 60).Select(i => Turn($"request {i} " + new string('r', 3000), $"answer {i} " + new string('a', 20_000))).ToList();
        var text = ConversationHistory.Build(turns);
        Assert.InRange(text.Length, 1000, ConversationHistory.Limit + 4000);
        Assert.Contains("request 0 ", text);
        Assert.Contains("answer 59 ", text);
        // Compacting a conversation never takes away the answer the next message replies to.
        turns[^1].CompactedSummary = "- Asked: many things";
        Assert.Contains("answer 59 ", ConversationHistory.Build(turns));
        Assert.Contains("many things", ConversationHistory.Build(turns));
    }

    [Theory]
    [InlineData("yes", RequestKind.Build)]
    [InlineData("ok", RequestKind.Build)]
    [InlineData("أيوه", RequestKind.Build)]
    [InlineData("تمام يلا", RequestKind.Build)]
    [InlineData("التاني", RequestKind.Build)]
    [InlineData("لا شكرا", RequestKind.Chat)]
    [InlineData("no", RequestKind.Chat)]
    [InlineData("ليه؟", RequestKind.Question)]
    public void A_short_reply_is_read_with_the_offer_it_answers(string reply, RequestKind expected)
    {
        var intent = RequestClassifier.Classify(reply, earlier: "Three options.\nDo you want me to set one up?");
        Assert.Equal(expected, intent.Kind);
        if (expected == RequestKind.Build) Assert.True(intent.Has(NeededCapability.EditProject));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("شكرا")]
    [InlineData("السلام عليكم")]
    [InlineData("تمام")]
    public void The_same_words_alone_stay_small_talk(string text) => Assert.Equal(RequestKind.Chat, RequestClassifier.Classify(text).Kind);

    [Theory]
    [InlineData("بالنسبة للخيار اللي بترشحه، فهمني كل حاجة قبل ما تعمل أي حاجة، محتاج مساحة كام؟ وهل في أصوات جاهزة نستخدمها ولا لأ؟ ما تنفذش أي حاجة حاليا.", RequestKind.Question)]
    [InlineData("عاوز أعمل موقع لمحلي، قولي رأيك الأول وما تنفذش حاجة دلوقتي", RequestKind.Question)]
    [InlineData("I want to build a shop. Tell me the steps and don't do anything yet", RequestKind.Question)]
    [InlineData("اعمل لي صفحة للمحل وما تغيرش الألوان", RequestKind.Build)]
    [InlineData("صلح الصفحة وما تعملش أي حاجة غلط", RequestKind.Build)]
    [InlineData("Fix the login page but don't change anything else", RequestKind.Build)]
    [InlineData("اعمل لي ملف صوت بالعربي", RequestKind.Build)]
    public void Asking_for_nothing_to_be_done_yet_is_a_question(string text, RequestKind expected) => Assert.Equal(expected, RequestClassifier.Classify(text).Kind);

    [Fact]
    public void Earlier_turns_are_found_through_the_chat_latest_first()
    {
        SessionSummary Item(string id, string from) => new() { Id = id, ContinuedFrom = from };
        Assert.Equal(["b", "a"], ConversationHistory.Earlier("c", [Item("a", ""), Item("b", "a"), Item("c", "b"), Item("x", "")]));
        Assert.Empty(ConversationHistory.Earlier("a", [Item("a", "a")]));
    }
}
