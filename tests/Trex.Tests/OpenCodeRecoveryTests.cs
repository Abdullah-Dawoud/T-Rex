using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Installs;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// The OpenCode recovery rules: the backup model takes over after any failure of the main model (with or without file changes),
/// a lost connection waits and resumes the same OpenCode session, a run that printed its final step is ended after a short grace period
/// with its answer kept, and no failure locks the conversation.
/// </summary>
public class OpenCodeRecoveryTests
{
    private const string OpenCodeTask = """
        {"goal_status":"CONTINUE","reason":"One file.","tasks":[
          {"id":"a","title":"Write A","objective":"Create a.txt","executor":"OpenCode","dependencies":[],"affected_files":["a.txt"]}]}
        """;
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""";

    private static async Task<Session> Run(Sandbox sandbox, Action<TrexCore>? configure = null)
    {
        var core = sandbox.Core();
        core.Settings.Approvals.AskBeforeWrites = false;
        core.Settings.Leader = "codex";
        core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main", BackupModel = "fixture/backup" };
        configure?.Invoke(core);
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex", "opencode"]);
        return await core.CreateRequest(sandbox.Project, "Create a.txt", new ScriptedHost(), members, profile, [], []).RunAsync(CancellationToken.None);
    }

    private static string Trace(Session session) => string.Join("\n", session.Timeline.Select(entry => entry.Text)
        .Concat(session.Runs.Select(run => $"RUN {run.AgentId} {run.Outcome} {run.Reason} {run.CommandLine}"))
        .Concat(session.Tasks.Select(task => $"TASK {task.Id} {task.Agent} {task.State} {task.Error}")));

    [Theory]
    [InlineData("main-edit-fail")]
    [InlineData("main-timeout")]
    [InlineData("main-empty")]
    [InlineData("main-reject")]
    public async Task A_failed_main_model_hands_the_task_to_the_backup_model_with_no_lock(string mode)
    {
        using var sandbox = new Sandbox("backup-" + mode);
        sandbox.Mode("opencode", mode);
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var silence = OpenCodeAdapter.SilenceLimit;
        if (mode == "main-timeout") OpenCodeAdapter.SilenceLimit = TimeSpan.FromSeconds(3);
        Session session;
        try { session = await Run(sandbox); }
        finally { OpenCodeAdapter.SilenceLimit = silence; }
        var trace = Trace(session);
        // A visible line names the failed model and the model that took over.
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("backup model", StringComparison.OrdinalIgnoreCase) && entry.Text.Contains("fixture/backup"));
        if (mode != "main-reject") Assert.Contains(session.Timeline, entry => entry.Text.StartsWith("Switched to backup model:", StringComparison.Ordinal));
        if (mode == "main-edit-fail")
        {
            // The main model changed a file; the backup still takes over, in the same folder, told to check the current files first.
            Assert.True(File.Exists(Path.Combine(sandbox.Project, "partial-from-main.txt")));
            Assert.Contains(session.Timeline, entry => entry.Text.Contains("checks the current files first"));
        }
        Assert.True(session.Runs.Any(run => run.AgentId == "opencode" && run.CommandLine.Contains("fixture/backup") && run.Outcome == nameof(RunOutcome.Ok)), trace);
        var task = Assert.Single(session.Tasks);
        Assert.True(task.State == TaskState.Done, trace);
        Assert.Equal("opencode", task.Agent);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.BlocksWrites);
        Assert.NotEqual(SessionStatus.Failed, session.Status);
    }

    [Fact]
    public async Task A_lost_connection_waits_and_resumes_the_same_OpenCode_session()
    {
        using var sandbox = new Sandbox("offline-resume");
        sandbox.Mode("opencode", "offline-once");
        Environment.SetEnvironmentVariable("FAKE_OPENCODE_MARKER", Path.Combine(sandbox.Root, "offline-marker"));
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var waited = 0;
        var session = await Run(sandbox, core =>
        {
            core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main" };
            core.WaitForConnection = _ => { waited++; return Task.FromResult(true); };
        });
        var trace = Trace(session);
        Assert.Equal(1, waited);
        Assert.Contains(session.Timeline, entry => entry.Text.StartsWith("Offline, waiting for connection", StringComparison.Ordinal));
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("resumes the same session (ses_offline1)"));
        // The resumed OpenCode run carries the saved session id.
        Assert.True(session.Runs.Any(run => run.AgentId == "opencode" && run.CommandLine.Contains("--session ses_offline1") && run.Outcome == nameof(RunOutcome.Ok)), trace + "\n" + string.Join("\n", sandbox.FakeLog()));
        Assert.True(Assert.Single(session.Tasks).State == TaskState.Done, trace);
        Assert.DoesNotContain(session.RecoveryCheckpoints, checkpoint => checkpoint.BlocksWrites);
    }

    [Fact]
    public void A_saved_session_id_is_passed_to_opencode_run_and_anything_else_is_ignored()
    {
        var args = OpenCodeAdapter.BuildArguments(new AgentInvocation { Prompt = "p", WorkingDirectory = ".", ResumeSessionId = "ses_offline1" });
        Assert.Equal("ses_offline1", args[args.IndexOf("--session") + 1]);
        Assert.DoesNotContain("--session", OpenCodeAdapter.BuildArguments(new AgentInvocation { Prompt = "p", WorkingDirectory = ".", ResumeSessionId = "--dangerous" }));
    }

    [Fact]
    public void The_captured_offline_output_is_a_connection_loss()
    {
        // Real OpenCode 2.0.10 output with the network unreachable (exit code 1).
        Assert.True(OpenCodeAdapter.IsConnectionLoss("unknown", "Transport"));
        Assert.True(OpenCodeAdapter.IsConnectionLoss("unknown", "Unable to connect. Is the computer able to access the url?"));
        Assert.True(ProviderConnectionStatus.IsTransportInterruption("connection_lost"));
        // Unknown errors are not guessed to be a network problem.
        Assert.False(OpenCodeAdapter.IsConnectionLoss("unknown", "Something else went wrong"));
    }

    [Fact]
    public async Task A_run_that_printed_its_final_step_and_hangs_is_ended_and_its_answer_kept()
    {
        using var sandbox = new Sandbox("stop-then-hang");
        sandbox.Mode("opencode", "stop-then-hang");
        sandbox.LeaderPlans(OpenCodeTask, Done);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var session = await Run(sandbox, core => core.Settings.AgentOptions["opencode"] = new AgentOptions { Model = "fixture/main" });
        clock.Stop();
        // The fake process sleeps for two minutes after its final step; T-Rex ends it after the grace period.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(90), clock.Elapsed.ToString());
        var run = Assert.Single(session.Runs, item => item.AgentId == "opencode");
        Assert.Equal(nameof(RunOutcome.Ok), run.Outcome);
        Assert.Equal("protocol_shutdown_grace", run.HostTermination);
        Assert.Equal(TaskState.Done, Assert.Single(session.Tasks).State);
    }

    // ------------------------------------------------------------------ B1: no decision from words

    [Theory]
    [InlineData("3D")]
    [InlineData("video")]
    [InlineData("ad")]
    [InlineData("download")]
    [InlineData("install")]
    [InlineData("script")]
    [InlineData("browser")]
    [InlineData("ثلاثي الأبعاد")]
    public void A_word_in_the_request_changes_nothing_T_Rex_decides(string word)
    {
        var without = RequestClassifier.Classify("Make something for the launch");
        var with = RequestClassifier.Classify($"Make something for the launch {word}");
        Assert.Equal(without.Kind, with.Kind);
        Assert.Equal(without.Needs, with.Needs);
        Assert.Equal(without.Prefers, with.Prefers);
        Assert.False(CreativeProduction.IsProduction($"Make a {word}", null));
        Assert.Empty(Trex.Core.Connections.ProductionTools.RequiredFor(null, $"Make a {word}"));
    }

    [Fact]
    public void Structure_is_still_read_from_the_request()
    {
        // URLs and paths are data, not words: they still decide what the request touches.
        Assert.True(RequestClassifier.Classify("Check https://example.com").Needs.HasFlag(NeededCapability.ExternalNetwork));
        Assert.True(RequestClassifier.Classify("Read C:\\elsewhere\\notes.txt", project: "C:\\project").Needs.HasFlag(NeededCapability.OutsideFiles));
    }

    // ------------------------------------------------------------------ B3/B4: one question before the first download

    private sealed class Store
    {
        public TrexSettings Settings { get; } = new();
        public int Saves;
        public DownloadConsent Consent() => new(() => Settings, _ => Saves++);
    }

    [Fact]
    public async Task Not_decided_asks_once_and_stores_the_answer()
    {
        var store = new Store();
        var consent = store.Consent();
        Assert.Equal(AutoDownloadSetting.NotDecided, consent.State);
        var asked = 0;
        Task<bool?> Ask(DownloadItem item, CancellationToken _) { asked++; Assert.Contains("Blender", DownloadConsent.Describe(item)); return Task.FromResult<bool?>(true); }
        Assert.True(await consent.EnsureAllowedAsync(new("Blender", "https://download.blender.org", 300L * 1024 * 1024), Ask, default));
        Assert.True(await consent.EnsureAllowedAsync(new("FFmpeg"), Ask, default));
        Assert.Equal(1, asked);
        Assert.Equal(AutoDownloadSetting.Allowed, store.Settings.AutoDownloads);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public async Task Continue_without_is_stored_and_no_question_follows()
    {
        var store = new Store();
        var consent = store.Consent();
        var asked = 0;
        Assert.False(await consent.EnsureAllowedAsync(new("Blender"), (_, _) => { asked++; return Task.FromResult<bool?>(false); }, default));
        Assert.False(await consent.EnsureAllowedAsync(new("Piper"), (_, _) => { asked++; return Task.FromResult<bool?>(true); }, default));
        Assert.Equal(1, asked);
        Assert.Equal(AutoDownloadSetting.NotAllowed, consent.State);
        Assert.Contains(DownloadConsent.SettingName, DownloadConsent.NotAllowedMessage("Piper"));
    }

    [Fact]
    public async Task The_settings_switch_applies_to_the_next_download_without_a_restart()
    {
        var store = new Store();
        var consent = store.Consent();
        consent.Set(AutoDownloadSetting.NotAllowed);
        Assert.False(await consent.EnsureAllowedAsync(new("Blender"), (_, _) => throw new InvalidOperationException("must not ask"), default));
        consent.Set(AutoDownloadSetting.Allowed);
        Assert.True(await consent.EnsureAllowedAsync(new("Blender"), (_, _) => throw new InvalidOperationException("must not ask"), default));
        // No answer (the question was dismissed) keeps the setting undecided.
        consent.Set(AutoDownloadSetting.NotDecided);
        Assert.False(await consent.EnsureAllowedAsync(new("Blender"), (_, _) => Task.FromResult<bool?>(null), default));
        Assert.Equal(AutoDownloadSetting.NotDecided, consent.State);
        Assert.Equal("Auto team may download programs and skills on its own", DownloadConsent.SettingName);
        Assert.Equal(AutoDownloadSetting.NotDecided, new TrexSettings().AutoDownloads);
    }

    [Fact]
    public async Task Full_Access_does_not_make_an_agent_install_happen_without_the_download_permission()
    {
        var directory = Path.Combine(Path.GetTempPath(), "trex-consent-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pipeline = new InstallPipeline(directory, new NoPrompt(), _ => true);
            var installs = 0;
            var actions = new InstallActions
            {
                PrepareAsync = (_, _) => Task.FromResult(new PreparedInstall("0123456789012345678901234567890123456789", "aa11", [])),
                InstallAsync = (request, _, _) => { installs++; return Task.FromResult(new InstalledContent("aa11", "local-" + request.Id)); },
                UninstallAsync = (_, _) => Task.CompletedTask,
            };
            var consentCalls = 0;
            pipeline.Consent = (_, _) => { consentCalls++; return Task.FromResult(false); };
            var byAgent = await pipeline.RunAsync(new(InstallKind.Integration, "tool", "Tool", "https://example.invalid/tool", "an agent"), actions, FullAccessPolicy.On, "p", default);
            Assert.Equal(InstallStatus.Declined, byAgent.Status);
            Assert.Equal(0, installs);
            // An install the user starts by hand is the user's own choice: the download permission is not asked.
            var byUser = await pipeline.RunAsync(new(InstallKind.Integration, "tool", "Tool", "https://example.invalid/tool", "you"), actions, FullAccessPolicy.On, "p", default);
            Assert.Equal(InstallStatus.Installed, byUser.Status);
            Assert.Equal(1, consentCalls);
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    private sealed class NoPrompt : IInstallPrompt
    {
        public Task<InstallChoice> AskAsync(InstallDialogModel model, CancellationToken cancellationToken) => Task.FromResult(InstallChoice.Deny);
    }
}
