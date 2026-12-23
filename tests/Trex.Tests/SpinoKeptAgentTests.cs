using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Agents Spino keeps running between requests, and what the person says while one of them works.</summary>
public sealed class SpinoKeptAgentTests
{
    private const string Rules = "You are Spino.";

    private static string Folder() => Path.Combine(Path.GetTempPath(), "spino-kept-" + Guid.NewGuid().ToString("N"));

    private static Dictionary<string, string?> Environment() =>
        System.Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value);

    private static ISpinoSession Session(string agent) => agent == "claude"
        ? new SpinoClaudeWarm(Sandbox.FakeAgentPath, _ => ["kept-claude"], Environment(), Folder(), null)
        : agent == "codex" ? new SpinoCodexWarm(Sandbox.FakeAgentPath, [], Environment(), Folder(), null)
        : new SpinoOpenCodeWarm(Sandbox.FakeAgentPath, Folder(), "opencode/some-model", new McpServerSpec("spino", "", [], new Dictionary<string, string>()) { Url = "http://127.0.0.1:1/mcp" });

    private static Task<string> Ask(ISpinoSession session, string said, IReadOnlyList<SpinoChatLine>? history = null, Action<string>? words = null, CancellationToken token = default) =>
        session.AskAsync(new SpinoAsk(Rules, history ?? [], said, words), token);

    [Theory]
    [InlineData("claude")]
    [InlineData("opencode")]
    [InlineData("codex")]
    public async Task One_process_answers_request_after_request_and_streams_its_words(string agent)
    {
        await using var session = Session(agent);
        var heard = "";
        var first = await Ask(session, "hello", words: part => heard += part);
        Assert.StartsWith("answer 1", first);
        Assert.Equal(first, heard);
        Assert.True(session.HasTools);
        // The second request goes on in the same process, which already knows the first.
        Assert.StartsWith("answer 2", await Ask(session, "and then", [new(true, "hello"), new(false, first)]));
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("opencode")]
    [InlineData("codex")]
    public async Task Stopping_a_request_leaves_the_agent_ready_for_the_next(string agent)
    {
        await using var session = Session(agent);
        var first = await Ask(session, "hello");
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(session, "wait for me", [new(true, "hello"), new(false, first)], token: stop.Token));
        using var limit = new CancellationTokenSource(10_000);
        var next = await Ask(session, "go on", [new(true, "hello"), new(false, first), new(true, "wait for me")], token: limit.Token);
        Assert.StartsWith("answer 3", next);
    }

    [Theory]
    [InlineData("claude", "limit reached")]
    [InlineData("opencode", "Free usage limit reached")]
    public async Task A_refusal_is_told_as_it_is(string agent, string why)
    {
        await using var session = Session(agent);
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(session, "refused"));
        Assert.Contains(why, failed.Message);
    }

    [Fact]
    public async Task A_busy_OpenCode_model_is_retried_as_in_T_Rex_instead_of_failing_at_once()
    {
        await using var session = Session("opencode");
        Assert.StartsWith("answer 1", await Ask(session, "busy now"));
    }

    [Fact]
    public async Task Another_chat_gets_a_clean_OpenCode_session()
    {
        await using var session = Session("opencode");
        Assert.Equal("answer 1 in 1", await Ask(session, "hello"));
        Assert.Equal("answer 2 in 2", await Ask(session, "something else", [new(true, "another chat"), new(false, "its answer")]));
    }

    [Fact]
    public void A_talk_is_known_by_its_last_request_and_answer_and_only_the_new_part_is_told()
    {
        var talk = new SpinoKnownTalk();
        Assert.Null(talk.New([]));
        var folder = new SpinoChatLine(false, "folder: one", Background: true);
        talk.Told([folder], "open the calculator", "It is open.");
        Assert.Empty(talk.New([folder, new(true, "open the calculator"), new(false, "Sure. It is open. [done: open_app]")])!);
        var changed = talk.New([new(false, "folder: two", Background: true), new(true, "open the calculator"), new(false, "It is open.")]);
        Assert.Equal("folder: two", Assert.Single(changed!).Text);
        // The same words at the start of another chat, answered differently.
        Assert.Null(talk.New([new(true, "open the calculator"), new(false, "I could not find it.")]));
        Assert.Null(talk.New([new(true, "something else")]));
    }

    [Fact]
    public void The_chats_folder_goes_whole_with_every_request_however_long_the_talk_is()
    {
        var folder = "FOLDER " + new string('f', 7000) + " END";
        List<SpinoChatLine> history = [new(false, folder, Background: true)];
        for (var i = 0; i < 30; i++) { history.Add(new(true, "asked " + i)); history.Add(new(false, "answered " + i)); }
        Assert.Contains(folder, SpinoToolThinker.Message(history, "now"));
        Assert.Contains(folder, SpinoOpenCodeThinker.Message(history, "now", ""));
        Assert.DoesNotContain(SpinoModel.Recent(history), line => line.Text.Contains("FOLDER", StringComparison.Ordinal));
        // A service that takes only short prompts gets as much of it as fits.
        var fitted = SpinoOpenCodeThinker.FitMessage(history, "now", "", 3000);
        Assert.Contains("FOLDER", fitted);
        Assert.True(fitted.Length <= 3000, fitted.Length.ToString());
    }

    [Fact]
    public void Words_said_while_it_works_reach_the_model_with_its_next_step()
    {
        var steering = new SpinoSteering();
        Assert.False(steering.Add("too early"));
        steering.Open();
        var arguments = JsonSerializer.SerializeToElement(new { name = "calculator" });
        Assert.Null(steering.Hold(arguments));
        Assert.True(steering.Add("no, notepad"));
        // The step decided before the person spoke isn't run; the model hears why.
        var held = steering.Hold(arguments)!.Value;
        Assert.True(held.GetProperty("not_run_yet").GetBoolean());
        Assert.Equal("no, notepad", held.GetProperty("person_just_said").GetString());
        // Said while a step ran: it comes with that step's own result.
        steering.Add("and write hello");
        var with = steering.With(JsonSerializer.SerializeToElement(new { ok = true, done = "opened" }));
        Assert.Equal("opened", with.GetProperty("done").GetString());
        Assert.Equal("and write hello", with.GetProperty("person_just_said").GetString());
        // A long step (a whole file) is run all the same: writing it again would cost more than it saves.
        steering.Add("one more");
        Assert.Null(steering.Hold(JsonSerializer.SerializeToElement(new { content = new string('x', 3000) })));
        Assert.Equal("one more", steering.TakeOrClose());
        Assert.Null(steering.TakeOrClose());
        Assert.False(steering.Add("too late"));
    }
}
