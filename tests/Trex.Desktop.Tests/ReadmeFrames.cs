using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The pictures in the README (dark, and the blue-tinted dark), drawn from the app as it is now with made-up data, so they can be made again after any change to the
/// interface. Skipped unless TREX_README_FRAMES_OUT is set; docs/images/README.md says how to run it.
/// </summary>
public sealed class ReadmeFrames
{
    private const string ChatId = "20261219-120000-bbbb";

    [AvaloniaFact]
    public void Render_the_pictures_of_the_readme()
    {
        var output = Environment.GetEnvironmentVariable("TREX_README_FRAMES_OUT");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        var only = (Environment.GetEnvironmentVariable("TREX_README_FRAMES_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var root = Path.Combine(Path.GetTempPath(), "trex-readme-" + Guid.NewGuid().ToString("N")[..6]);
        var project = Path.Combine(root, "corner-cafe");
        Directory.CreateDirectory(project);
        foreach (var name in new[] { "index.html", "styles.css", "menu.json", "order.js", "order.test.js" }) File.WriteAllText(Path.Combine(project, name), "demo\n");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.SpinoEnabled = false;
        core.Settings.EnabledAgents = ["claude-code", "codex", "opencode"];
        core.Settings.SpinoBrain = "api:groq|openai/gpt-oss-120b";
        core.Settings.SpinoChat = ChatId;
        SpinoProviders.SaveKey(core.Platform, "groq", "gsk_demo");
        var data = Spino(root);
        var workspace = new Workspace(core, null);
        workspace.OpenProject(project);
        workspace.SetFolderTrust(true);
        foreach (var id in core.Settings.EnabledAgents) core.Registry.RegisterRunResult(id, new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Done." });
        foreach (var id in core.Settings.EnabledAgents)
            foreach (var model in new[] { "", "Auto" })
                ((ExecutionLedger)typeof(Workspace).GetProperty("Ledger", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace)!).Record(id, core.Registry.Get(id)?.Provider ?? "", model, true, true);
        foreach (var (title, hours) in new[] { ("Fix the slow search", 3), ("Weekly sales report", 26), ("Write the menu for spring", 30) })
            core.Sessions.Save(Past(project, title, hours));
        workspace.ShowSession(Team(project));
        var original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach (var background in new[] { BackgroundStyle.Black, BackgroundStyle.BlueTinted })
            foreach (var shot in new[] { "team", "team-graph", "team-usage", "agents", "skills", "tools", "spino", "spino-send", "spino-settings", "spino-window" })
            {
                if (only.Length > 0 && !only.Contains(shot)) continue;
                Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
                App.ApplyBackground(background);
                var file = Path.Combine(output, shot + (background == BackgroundStyle.Black ? "-dark.png" : "-blue.png"));
                if (shot == "spino-window") { if (background == BackgroundStyle.Black) Floating(file); continue; }
                var main = new MainWindow(workspace) { Width = 1440, Height = 900 };
                main.SetRenderScaling(2);
                var page = main.Page<SpinoPage>("spino");
                page.UseData(data);
                main.Show();
                switch (shot)
                {
                    case "team": main.Navigate("home"); main.SetPanelOpen(true); main.ShowSurface(WorkspaceSurface.Activity); break;
                    case "team-graph": main.Navigate("home"); main.SetPanelOpen(true); main.ShowSurface(WorkspaceSurface.Graph); break;
                    case "team-usage": main.Navigate("home"); main.SetPanelOpen(true); main.ShowSurface(WorkspaceSurface.Usage); break;
                    case "agents": main.Navigate("agents"); break;
                    case "skills": main.Navigate("skills"); break;
                    case "tools": main.Navigate("connections"); break;
                    default: main.ShowFace(true); break;
                }
                var ready = System.Diagnostics.Stopwatch.StartNew();
                while (ready.Elapsed < TimeSpan.FromSeconds(12) && core.Settings.EnabledAgents.Any(id => workspace.Readiness(id) != AgentReadiness.InstalledReady)) Settle(main);
                Settle(main);
                if (shot == "spino-settings") { page.ShowSection("Settings"); Settle(main); ShowText(main, "Speed and safety", "How Spino works"); }
                if (shot == "tools") { typeof(ConnectionsPage).GetMethod("SelectTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main.Page<ConnectionsPage>("connections"), ["Discover"]); }
                if (shot.StartsWith("team", StringComparison.Ordinal))
                    foreach (var scroll in main.GetVisualDescendants().OfType<ScrollViewer>().Where(item => item.IsEffectivelyVisible)) scroll.Offset = default;
                if (shot == "spino-send")
                    typeof(SpinoPage).GetMethod("ShowPending", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(page, [new SpinoPendingMessage("Sara", "Running 10 minutes late, order me a coffee please")]);
                Settle(main);
                using (main.CaptureRenderedFrame()) { }
                main.InvalidateVisual();
                Settle(main);
                using var bitmap = main.CaptureRenderedFrame();
                bitmap!.Save(file, PngBitmapEncoderOptions.Default);
                main.Close();
            }
        }
        finally
        {
            App.ApplyBackground(BackgroundStyle.Black);
            Application.Current.RequestedThemeVariant = original;
            workspace.Shutdown();
        }
    }

    /// <summary>Spino's small window, which floats over other programs, after a request.</summary>
    private static void Floating(string file)
    {
        var window = new SpinoWindow(null, "Ctrl+Alt+Space");
        window.Show();
        window.SetRenderScaling(2);
        window.Expand();
        var said = typeof(SpinoWindow).GetMethod("OnSaid", BindingFlags.Instance | BindingFlags.NonPublic)!;
        said.Invoke(window, [new SpinoHistoryEntry(DateTimeOffset.Now, true, "Turn this list into an Excel sheet")]);
        said.Invoke(window, [new SpinoHistoryEntry(DateTimeOffset.Now, false, "Done, it's open in Excel with the total at the bottom.", null, ["read_window", "run_command", "open_app"])]);
        Settle(window);
        using (window.CaptureRenderedFrame()) { }
        window.InvalidateVisual();
        Settle(window);
        using var bitmap = window.CaptureRenderedFrame();
        bitmap!.Save(file, PngBitmapEncoderOptions.Default);
        window.Close();
    }

    /// <summary>Scrolls so that the first of these lines that is on the page stands near the top.</summary>
    private static void ShowText(Window main, params string[] lines)
    {
        foreach (var line in lines)
        {
            if (main.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(item => item.Text == line && item.IsEffectivelyVisible) is not { } text) continue;
            if (text.FindAncestorOfType<ScrollViewer>() is { } scroll && text.TranslatePoint(default, scroll) is { } at) scroll.Offset = new Vector(0, scroll.Offset.Y + at.Y - 60);
            return;
        }
    }

    private static void Settle(Window main)
    {
        for (var i = 0; i < 8; i++) { Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(40); }
    }

    private static SpinoData Spino(string root)
    {
        var data = new SpinoData(Path.Combine(root, "spino"));
        data.SaveContact(new SpinoContact("", "Sara", [], [], ["+201001234567"], [], ""));
        var chats = new SpinoChats(data.Folder);
        void Said(SpinoHistory chat, string person, string answer, int ms, params string[] tools)
        {
            chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, true, person));
            chat.Add(new SpinoHistoryEntry(DateTimeOffset.Now, false, answer, new SpinoTimings(300, 420, 560, ms, "groq"), tools));
        }
        Said(chats.Open("20261218-090000-aaaa"), "Clean up my Downloads folder", "Done.", 2100, "run_command");
        Said(chats.Open("20261218-100000-cccc"), "Fill in the form from my CV", "Filled in. Look it over before you send it.", 4200, "fill_form");
        var chat = chats.Open(ChatId);
        Said(chat, "Open Paint and draw a house with a red roof", "Drawn: a house, a red roof, a door and two windows.", 2600, "open_app", "draw_strokes");
        Said(chat, "Play some calm music on YouTube and turn the volume down", "Playing on YouTube, volume at 30%.", 1900, "open_url", "click_control", "set_volume");
        Said(chat, "Put this month's receipts in one Excel sheet and add up the total", "The sheet is on your desktop: 14 receipts, 3,275 in total.", 6400, "project_read", "run_command", "open_app");
        File.SetLastWriteTimeUtc(chat.FilePath, DateTime.UtcNow);
        var folders = new SpinoProjects(data.Folder);
        folders.Create("Job applications");
        folders.Move("20261218-100000-cccc", "Job applications");
        return data;
    }

    private static Session Past(string project, string title, int hours) => new()
    {
        Id = "20261218-1" + hours.ToString("00000") + "-dem" + hours.ToString("000"), Title = title, Project = project, Request = title, Status = SessionStatus.Complete,
        Agents = ["Codex"], CreatedAt = DateTimeOffset.UtcNow.AddHours(-hours), UpdatedAt = DateTimeOffset.UtcNow.AddHours(-hours),
        CompletedAt = DateTimeOffset.UtcNow.AddHours(-hours), Outcome = new Outcome { Headline = "Request completed.", Reason = "Done." },
    };

    /// <summary>A finished piece of work by a team: three agents, five tasks, a review, and what it cost.</summary>
    private static Session Team(string project)
    {
        var started = DateTimeOffset.UtcNow.AddMinutes(-7);
        TaskItem Step(string id, string title, string agent, string phase, int from, int to, params string[] after) => new()
        {
            Id = id, Title = title, Agent = agent, Phase = phase, State = TaskState.Done, Dependencies = [.. after], Attempts = 1,
            Started = started.AddSeconds(from), Ended = started.AddSeconds(to), Result = "Done.",
        };
        var session = new Session
        {
            Title = "Online ordering for the café", Project = project, Status = SessionStatus.Complete,
            Request = "Add online ordering to the café site: a menu people can pick from, a total that is always right, and it must work on phones.",
            Team = "Software Engineering", Leader = "Claude Code", Agents = ["Claude Code", "Codex", "OpenCode"],
            CreatedAt = started, UpdatedAt = started.AddSeconds(372), CompletedAt = started.AddSeconds(372),
            Tasks =
            [
                Step("t1", "Plan the order page", "Claude Code", "Plan", 0, 41),
                Step("t2", "Build the menu and the basket", "Codex", "Build", 42, 210, "t1"),
                Step("t3", "Make it fit phones", "OpenCode", "Build", 42, 168, "t1"),
                Step("t4", "Test the total", "OpenCode", "Check", 211, 275, "t2"),
                Step("t5", "Review the changes", "Claude Code", "Review", 276, 372, "t2", "t3", "t4"),
            ],
            Changes =
            [
                new() { Path = "index.html", Kind = "modified", Added = 64, Removed = 9 },
                new() { Path = "order.js", Kind = "added", Added = 118, Removed = 0 },
                new() { Path = "order.test.js", Kind = "added", Added = 46, Removed = 0 },
                new() { Path = "styles.css", Kind = "modified", Added = 57, Removed = 12 },
            ],
            Outcome = new Outcome
            {
                Headline = "Request completed.", Tasks = 5, Done = 5, Seconds = 372, ReviewStatus = "Reviewed", ProductionReady = false,
                Reason = "People can order from the site now.\n\n- **Menu and basket**: pick a drink, change the amount, see the total at once.\n- **Phones**: one column and big buttons under 600 px.\n- **Tests**: 12 pass, with discounts and an empty basket among them.\n\nThe review found one rounding mistake in the total. It is fixed and has its own test.",
            },
        };
        UsageReport Used(long input, long output, long cached, decimal cost) => new() { InputTokens = input, OutputTokens = output, CachedInputTokens = cached, CostUsd = cost, RequestCount = 4, Source = "demo" };
        void Add(string agent, string task, RuntimeEventKind kind, string title, int at, string path = "", UsageReport? usage = null, double? seconds = null) =>
            RuntimeEvents.Append(session, new()
            {
                Kind = kind, Source = RuntimeEventSource.Provider, Agent = agent, Provider = agent, RunId = "run-" + task, TaskId = task, Title = title, Path = path,
                Model = agent switch { "Claude Code" => "Opus 5.6", "Codex" => "GPT-5.6", _ => "DeepSeek V4" }, Usage = usage, Seconds = seconds, At = started.AddSeconds(at),
            });
        Add("Claude Code", "t1", RuntimeEventKind.AgentStarted, "Claude Code started working", 0);
        Add("Claude Code", "t1", RuntimeEventKind.FileRead, "Read index.html", 8, "index.html");
        Add("Claude Code", "t1", RuntimeEventKind.PlanCreated, "Made a plan of five steps", 40);
        Add("Claude Code", "t1", RuntimeEventKind.UsageUpdated, "Reported usage", 41, usage: Used(21_400, 1_900, 12_000, 0.11m), seconds: 41);
        Add("Codex", "t2", RuntimeEventKind.AgentStarted, "Codex started working", 42);
        Add("OpenCode", "t3", RuntimeEventKind.AgentStarted, "OpenCode started working", 42);
        Add("Codex", "t2", RuntimeEventKind.FileChanged, "Wrote order.js", 120, "order.js");
        Add("OpenCode", "t3", RuntimeEventKind.FileChanged, "Changed styles.css", 160, "styles.css");
        Add("OpenCode", "t3", RuntimeEventKind.UsageUpdated, "Reported usage", 168, usage: Used(18_200, 2_600, 9_100, 0.01m), seconds: 126);
        Add("Codex", "t2", RuntimeEventKind.FileChanged, "Changed index.html", 190, "index.html");
        Add("Codex", "t2", RuntimeEventKind.UsageUpdated, "Reported usage", 210, usage: Used(46_800, 6_700, 31_500, 0.19m), seconds: 168);
        Add("OpenCode", "t4", RuntimeEventKind.FileChanged, "Wrote order.test.js", 230, "order.test.js");
        Add("OpenCode", "t4", RuntimeEventKind.TestCompleted, "12 tests passed", 270);
        Add("Claude Code", "t5", RuntimeEventKind.ReviewStarted, "Claude Code started the review", 276);
        Add("Claude Code", "t5", RuntimeEventKind.ReviewFinding, "The total loses a cent when a discount is rounded", 320, "order.js");
        Add("Claude Code", "t5", RuntimeEventKind.FileChanged, "Fixed order.js and checked it again", 371, "order.js");
        Add("Claude Code", "t5", RuntimeEventKind.UsageUpdated, "Reported usage", 372, usage: Used(33_100, 2_400, 24_000, 0.16m), seconds: 96);
        foreach (var task in session.Tasks)
            session.Runs.Add(new RunRecord
            {
                Usage = session.Events.FirstOrDefault(item => item.TaskId == task.Id && item.Usage is not null)?.Usage, Seconds = (task.Ended - task.Started)?.TotalSeconds ?? 0,
                RunId = "run-" + task.Id, TaskId = task.Id, Agent = task.Agent, Provider = task.Agent, ModelReported = true, Outcome = nameof(RunOutcome.Ok),
                Model = task.Agent switch { "Claude Code" => "Opus 5.6", "Codex" => "GPT-5.6", _ => "DeepSeek V4" },
            });
        return session;
    }
}
