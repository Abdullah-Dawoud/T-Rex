using Trex.Core.Sessions;
using Xunit.Abstractions;

namespace Trex.Tests;

/// <summary>A request that ended without an answer tells the next agent what it had done, so a question about it needs no new search and no new start.</summary>
public sealed class WorkRecordTests(ITestOutputHelper output)
{
    private static Session Stopped()
    {
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        var turn = new Session { Mode = "ask", Request = "Download it", Project = @"C:\work\chat", Status = SessionStatus.Cancelled, CreatedAt = at, CompletedAt = at.AddMinutes(36),
            InstalledFolders = ["speech-env"], Outcome = new() { Headline = "Request cancelled.", Reason = "No agent could give the answer. Provider execution cancelled.", Seconds = 2168 } };
        void Add(RuntimeEventKind kind, string id, double minutes, string title = "", string detail = "", string command = "", int? exit = null) => RuntimeEvents.Append(turn,
            new() { Kind = kind, Source = RuntimeEventSource.Provider, Agent = "Claude Code", RunId = "r", NativeId = id, At = at.AddMinutes(minutes), Title = title, Detail = detail, Command = command, ExitCode = exit });
        Add(RuntimeEventKind.ToolStarted, "w", 0, "WebFetch: https://example.org/model", "https://example.org/model");
        Add(RuntimeEventKind.CommandStarted, "a", 1, "PowerShell: pip", command: @"& ""C:\work\chat\speech-env\Scripts\python.exe"" -m pip install torch");
        Add(RuntimeEventKind.CommandOutput, "a", 9, detail: "Downloading\nSuccessfully installed torch-2.6.0\n");
        Add(RuntimeEventKind.CommandCompleted, "a", 11, exit: 0);
        Add(RuntimeEventKind.CommandStarted, "b", 20, "PowerShell: pip", command: "pip install speech-model");
        return turn;
    }

    [Fact]
    public void The_next_agent_learns_what_was_done_where_it_stopped_and_why()
    {
        var text = ConversationHistory.Build([Stopped()]);
        output.WriteLine(text);
        Assert.Contains("The person stopped it after 36 min, 2 h 24 min ago", text);
        Assert.Contains(@"& "".\speech-env\Scripts\python.exe"" -m pip install torch: reported back after 10 min; last line: Successfully installed torch-2.6.0", text);
        Assert.Contains("pip install speech-model: had not finished when the request ended", text);
        Assert.Contains("Pages it read: https://example.org/model", text);
        Assert.Contains("Libraries were installed in: speech-env", text);
        Assert.DoesNotContain("No agent could give", text);
        Assert.True(text.Length < 1_200, text.Length.ToString());
    }

    [Fact]
    public void A_finished_answer_speaks_for_itself()
    {
        var turn = Stopped();
        turn.Status = SessionStatus.Complete;
        turn.Outcome = new() { Headline = "Done", Reason = "The model is installed." };
        var text = ConversationHistory.Build([turn]);
        Assert.Contains("The model is installed.", text);
        Assert.DoesNotContain("Commands it ran", text);
    }

    [Fact]
    public void Many_commands_stay_short_and_the_latest_ones_are_kept()
    {
        var turn = Stopped();
        for (var index = 0; index < 60; index++)
            RuntimeEvents.Append(turn, new() { Kind = RuntimeEventKind.CommandStarted, RunId = "r", NativeId = "n" + index, Title = "Bash: x", Command = $"step-{index} " + new string('x', 400) });
        var text = ConversationHistory.Build([turn]);
        Assert.Contains("step-59", text);
        Assert.DoesNotContain("step-40 ", text);
        Assert.True(text.Length < 5_000, text.Length.ToString());
    }

    /// <summary>Prints what an agent is told about a saved chat, from a copy: set TREX_HISTORY_OF to the copied file.</summary>
    [Fact]
    public void A_saved_chat_can_be_looked_at_as_an_agent_gets_it()
    {
        if (Environment.GetEnvironmentVariable("TREX_HISTORY_OF") is not { Length: > 0 } files) return;
        var folder = Path.GetDirectoryName(files.Split(';')[0])!;
        output.WriteLine(ConversationHistory.Build(files.Split(';').Select(file => new SessionStore(folder).Load(Path.GetFileNameWithoutExtension(file))!)));
    }
}
