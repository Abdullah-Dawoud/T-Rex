using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>A message sent while the agent works stands where it was sent, and an earlier message changes in the chat it is in.</summary>
public sealed class LiveMessageAndEditTests
{
    private static readonly string? Frames = Environment.GetEnvironmentVariable("TREX_RUNNING_FRAMES_OUT") is { Length: > 0 } folder ? folder : null;

    [AvaloniaFact]
    public async Task A_message_sent_now_stands_in_its_place_and_everything_after_it_goes_below()
    {
        var (workspace, main, agent) = Open();
        try
        {
            Assert.True(await workspace.StartAsync("Set up the speech model", agentIds: [agent.Id], mode: ChatMode.Ask));
            await Until(main, () => agent.Calls.Count == 1);
            Write(workspace, "Before the message. ");
            Step(agent, "read", "First.cs");
            await Settle(main);
            Assert.Equal(Trex.Core.Orchestration.SteerKind.Correction, workspace.Steer("Use the small voice")!.Kind);
            await Settle(main);
            Assert.Contains("reads this at its next step", Words(main));

            Assert.Contains("Use the small voice", agent.Calls[0].Live!.Take());
            Assert.Equal("", agent.Calls[0].Live!.Take());
            Write(workspace, "Before the message. After the message.");
            Step(agent, "later", "Second.cs");
            await Settle(main);
            var words = Words(main);
            Picture(main, "message-in-place");
            var (before, message, after) = (words.IndexOf("Before the message.", StringComparison.Ordinal), words.IndexOf("Use the small voice", StringComparison.Ordinal), words.IndexOf("After the message.", StringComparison.Ordinal));
            Assert.True(before >= 0 && before < message && message < after, words);
            Assert.DoesNotContain("reads this at its next step", words);
            agent.Finish();
            await Until(main, () => !workspace.IsRunning);
            await Settle(main);
            // It was read, so it does not go out a second time.
            Assert.Single(agent.Calls);
            Assert.Contains("Use the small voice", Words(main));
        }
        finally { agent.Finish(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task A_message_nobody_read_goes_out_as_the_next_one()
    {
        var (workspace, main, agent) = Open();
        try
        {
            Assert.True(await workspace.StartAsync("First question", agentIds: [agent.Id], mode: ChatMode.Ask));
            await Until(main, () => agent.Calls.Count == 1);
            workspace.Steer("And the second thing");
            agent.Finish();
            await Until(main, () => agent.Calls.Count == 2);
            Assert.Contains("And the second thing", agent.Calls[1].Prompt);
            await Until(main, () => !workspace.IsRunning);
            Assert.Equal(["First question", "And the second thing"], workspace.ConversationTurns().Select(turn => turn.Request));
        }
        finally { agent.Finish(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task An_edited_message_takes_the_same_chat_back_to_that_point_and_goes_on()
    {
        var (workspace, main, agent) = Open();
        try
        {
            agent.Finish();
            foreach (var (text, count) in new[] { ("One", 1), ("Two", 2), ("Three", 3) })
            {
                Assert.True(await workspace.StartAsync(text, continueFrom: workspace.Session, agentIds: [agent.Id], mode: ChatMode.Ask));
                await Until(main, () => agent.Calls.Count == count && !workspace.IsRunning);
            }
            var first = workspace.ConversationTurns()[0];
            await Settle(main);
            main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Edit: Two").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(main);
            var box = main.GetVisualDescendants().OfType<TextBox>().Single(item => AutomationProperties.GetName(item) == "Edit your message");
            Assert.Equal("Two", box.Text);
            Assert.Contains("The 1 message after it goes away.", Words(main));
            Picture(main, "edit-in-place");
            box.Text = "Two, changed";
            box.Focus();
            main.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await Until(main, () => agent.Calls.Count == 4 && !workspace.IsRunning);
            await Settle(main);
            var turns = workspace.ConversationTurns();
            Assert.Equal(["One", "Two, changed"], turns.Select(turn => turn.Request));
            Assert.Equal(first.Id, turns[0].Id);
            // The agent is told what is left of the chat and nothing of what went away.
            Assert.DoesNotContain("Three", agent.Calls[3].Prompt);
            Assert.Equal(2, workspace.Core.Sessions.List().Count);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task The_first_message_changes_while_the_agent_works_and_the_chat_keeps_its_name_and_agents()
    {
        var (workspace, main, agent) = Open();
        try
        {
            Assert.True(await workspace.StartAsync("Wrong words", agentIds: [agent.Id], mode: ChatMode.Ask));
            await Until(main, () => agent.Calls.Count == 1);
            workspace.Session!.Title = "My speech chat";
            workspace.Session.AgentIds = [agent.Id];
            var turn = workspace.ConversationTurns()[0];
            Assert.Contains("stops first", HomePage.EditNote(0, running: true));
            Assert.True(await workspace.EditMessageAsync(turn, "Right words"));
            await Until(main, () => agent.Calls.Count == 2);
            agent.Finish();
            await Until(main, () => !workspace.IsRunning);
            var only = Assert.Single(workspace.ConversationTurns());
            Assert.Equal("Right words", only.Request);
            Assert.Equal("My speech chat", only.Title);
            Assert.Equal([agent.Id], only.AgentIds);
            Assert.Null(workspace.Core.Sessions.Load(turn.Id));
        }
        finally { agent.Finish(); main.Close(); workspace.Shutdown(); }
    }

    private static (Workspace, MainWindow, WaitingAgent) Open()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-live-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.ActiveJobTeam = "";
        core.Settings.EnabledAgents = ["waiting-fixture"];
        var agent = new WaitingAgent(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters; adapters.Clear(); adapters.Add(agent);
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1100, Height = 800 };
        main.Navigate("home"); main.Show();
        return (workspace, main, agent);
    }

    private static void Write(Workspace workspace, string text) { lock (workspace.Session!) workspace.Session!.PartialResponse = text; }

    private static void Step(WaitingAgent agent, string id, string file) => agent.Calls[^1].OnActivity!(new AgentActivity(ActivityKind.Status, "Inspect file")
        { EventKind = RuntimeEventKind.FileRead, Path = "src/" + file, Id = id, Source = RuntimeEventSource.Synthetic });

    private static string Words(Window window) => string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
        .OrderBy(text => text.TranslatePoint(default, window)?.Y ?? 0).Select(text => text.Inlines is { Count: > 0 } inlines ? inlines.Text : text.Text));

    private static async Task Until(Window window, Func<bool> done)
    {
        for (var index = 0; index < 1000 && !done(); index++) await Settle(window, 1);
        Assert.True(done(), "The expected state did not come.");
    }

    private static async Task Settle(Window window, int rounds = 10)
    {
        for (var index = 0; index < rounds; index++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
    }

    private static void Picture(Window window, string name)
    {
        if (Frames is null) return;
        Directory.CreateDirectory(Frames);
        using (window.CaptureRenderedFrame()) { }
        window.InvalidateVisual(); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(Frames, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private sealed class WaitingAgent(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<AgentInvocation> Calls { get; } = [];
        public override string Id => "waiting-fixture";
        public override string Name => "Local assistant";
        public override string Provider => "Local fixture";
        public override string Description => "Answers when the test says so. No provider and no process.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "in-process-fixture", Version = "1.0.0" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(detection);
        public void Finish() => _finish.TrySetResult();
        public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            Calls.Add(invocation);
            var number = Calls.Count;
            await _finish.Task.WaitAsync(cancellationToken);
            return new() { Outcome = RunOutcome.Ok, Text = "Answer number " + number + ".", ExitCode = 0 };
        }
    }
}
