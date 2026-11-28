using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Sessions;

namespace Trex.Cli;

/// <summary>Display fixtures restricted to one isolated review profile. No provider task is executed.</summary>
internal static class ExperienceReviewSeed
{
    public static async Task<object> RunAsync(TrexCore core, string project)
    {
        var home = Path.GetFullPath(core.Platform.Paths.DataRoot);
        var phase = Directory.GetParent(home)?.FullName ?? "";
        if (!Path.GetFileName(phase).Equals("trex-control-review-20261027-experience-v1", StringComparison.OrdinalIgnoreCase)
            || !SessionStore.SamePath(Environment.GetEnvironmentVariable("TREX_HOME") ?? "", home)
            || !SessionStore.SamePath(Environment.GetEnvironmentVariable("TIREX_HOME") ?? "", home)
            || !SessionStore.SamePath(project, Path.Combine(phase, "projects", "coding")))
            throw new InvalidOperationException("Experience fixtures require the exact isolated review home and its synthetic coding project.");
        var marker = Path.Combine(home, "experience-review-fixtures.json");
        if (File.Exists(marker)) return new { synthetic = true, message = "Already seeded; review choices preserved." };
        await IntelligenceReviewSeed.RunAsync(core, project);
        var artifacts = Path.Combine(project, "review-artifacts");
        await File.WriteAllTextAsync(Path.Combine(artifacts, "EXPERIENCE-REVIEW.md"), """
            # Product experience review — synthetic fixtures

            No model, native sub-agent, test command, provider fallback or external account ran while creating these display fixtures.
            The inherited local memory MCP handshake is real local protocol evidence. All session activity and usage values below are simulated.

            Home: inspect the task story, optional agent breakdown and final result. Usage: compare two synthetic exact model identities and one native agent with no telemetry.
            Graph: inspect parallel tasks, explicit dependencies, failed and fallback stages. Activity: inspect synthetic provenance and mixed Arabic/English text.
            Tools: search for "Synthetic broken local tool" and run the local diagnostic to reproduce the actual missing executable, then inspect the repair action.
            Files: open the existing Office/PDF subsets, images, code and Arabic/English text. Terminal and Browser are separate real native acceptance checks.

            Opening a saved fixture is not a live streaming test. Use the automated live append tests and bounded native interaction checks for auto-follow acceptance.
            """.Replace("\r\n", "\n"));
        await File.WriteAllTextAsync(Path.Combine(artifacts, "mixed-language.md"), "# مراجعة تجربة T-Rex / Product experience\n\nتحقق من المصدر الحالي قبل المتابعة.\nKeep code identifiers unchanged: TaskItem.State, RuntimeEvent.RunId.\n");

        var session = new Session { Id = "trex-experience-parallel", Project = project, Team = "software-builder",
            Title = "Synthetic · parallel work and model contribution", Request = "Synthetic demonstration: inspect sources, compare layouts, review verification and preserve a safe fallback handoff.",
            Status = SessionStatus.Unverified, Agents = ["Inspector · synthetic", "Designer · synthetic", "Native reviewer · synthetic"], Leader = "Inspector · synthetic",
            Outcome = new() { Headline = "Synthetic review result · no AI ran", Reason = "Display fixtures only. Inspect model attribution, workflow relationships and missing telemetry.", Verification = "No test or real task executed while seeding." },
            Messages = [new() { From = "Trex", Type = MessageType.Result, Text = "Synthetic review example. Source inspection and design tasks ran only in this saved demonstration. No real provider or test ran.\n\nInspect Usage for distinct models and unknown telemetry. Inspect Graph for explicit parallel tasks and fallback stages." }] };
        var started = DateTimeOffset.UtcNow.AddMinutes(-4);
        var tasks = new[] { ("inspect", "Inspect current sources", "Inspector · synthetic", Array.Empty<string>()),
            ("design", "Compare compact workspace layouts", "Designer · synthetic", Array.Empty<string>()),
            ("review", "Review implementation evidence", "Native reviewer · synthetic", new[] { "inspect", "design" }),
            ("limited", "Original provider reaches a limit", "Inspector · synthetic", new[] { "inspect" }),
            ("continue", "Continue through approved destination", "Designer · synthetic", new[] { "limited" }) };
        foreach (var (id, title, agent, dependencies) in tasks)
            session.Tasks.Add(new() { Id = id, Title = title, Agent = agent, Dependencies = dependencies.ToList(), State = id == "limited" ? TaskState.Failed : TaskState.Done,
                Result = "Synthetic task result; no actual task execution.", Verification = "Not run; simulation.", Started = started, Ended = started.AddSeconds(40) });
        void Event(RuntimeEventKind kind, string agent, string run, string task, string title, string model = "", string parent = "", UsageReport? usage = null, string state = "Simulated", int? exit = null) => RuntimeEvents.Append(session,
            new() { Kind = kind, Source = RuntimeEventSource.Synthetic, At = started.AddSeconds(session.Events.Count * 2), Agent = agent, Provider = "Synthetic local fixture", Model = model,
                RunId = run, TaskId = task, ParentId = parent, NativeId = kind is RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted ? "synthetic-child-1" : "", Title = title, Detail = "Simulated display evidence; no real operation ran.", State = state, Usage = usage, ExitCode = exit });
        void Run(string agent, string agentId, string model, string runId, string task, double seconds, UsageReport? usage)
        {
            session.Runs.Add(new() { RunId = runId, Agent = agent, AgentId = agentId, Provider = "Synthetic local fixture", Model = model, ModelReported = model.Length > 0,
                TaskId = task, Purpose = "Synthetic display operation", Seconds = seconds, Usage = usage, Outcome = "Synthetic completion", At = started });
            Event(RuntimeEventKind.AgentStarted, agent, runId, task, "Synthetic invocation starts", model);
            Event(RuntimeEventKind.ToolStarted, agent, runId, task, "Synthetic read-only inspection", model);
            Event(RuntimeEventKind.ToolCompleted, agent, runId, task, "Synthetic read completes", model);
            Event(RuntimeEventKind.UsageUpdated, agent, runId, task, "Synthetic usage envelope; not real provider telemetry", model, usage: usage);
            Event(RuntimeEventKind.AgentCompleted, agent, runId, task, "Synthetic invocation ends", model, parent: runId, state: "Simulated complete");
        }
        Run("Inspector · synthetic", "fixture-inspector", "fixture-source-model-1", "fixture-inspect", "inspect", 19.5,
            new() { InputTokens = 1200, OutputTokens = 260, CachedInputTokens = 200, ReasoningTokens = 60, Source = "Synthetic fixture; not provider telemetry" });
        Run("Designer · synthetic", "fixture-designer", "fixture-design-model-2", "fixture-design", "design", 31,
            new() { InputTokens = 800, OutputTokens = 410, Source = "Synthetic fixture; not provider telemetry" });
        Run("Native reviewer · synthetic", "fixture-native", "", "fixture-native", "review", 12, null);
        Event(RuntimeEventKind.SubAgentStarted, "Native child · synthetic", "fixture-native", "review", "Synthetic native sub-agent", parent: "fixture-native");
        Event(RuntimeEventKind.SubAgentCompleted, "Native child · synthetic", "fixture-native", "review", "Synthetic child completes; no separate token telemetry", parent: "fixture-native");
        Event(RuntimeEventKind.Error, "Inspector · synthetic", "fixture-inspect", "limited", "Rate limit · synthetic", "fixture-source-model-1", state: "Simulated rate limit");
        Event(RuntimeEventKind.Retry, "Designer · synthetic", "fixture-design", "continue", "Safe checkpoint handoff · synthetic", "fixture-design-model-2");
        session.RecoveryCheckpoints.Add(new() { TaskId = "limited", Objective = "Synthetic safe continuation", FailedAgent = "Inspector · synthetic", NextAgent = "Designer · synthetic",
            State = "Continued · simulation", Availability = "RateLimited · simulation", CompletedTasks = ["Synthetic source inspection"], RemainingTasks = ["Actual verification remains"], NextAction = "Review evidence; no real fallback occurred." });
        foreach (var file in Directory.GetFiles(artifacts)) session.Artifacts.Add(new() { Kind = ArtifactKind.File, Name = Path.GetFileName(file), Path = file, Detail = "Synthetic local review artifact" });
        core.Sessions.Save(session);

        var stress = new Session { Id = "trex-experience-long-workflow", Project = project, Team = "software-builder", Title = "Synthetic · long workflow and activity", Status = SessionStatus.Unverified,
            Request = "Synthetic 20-stage workflow and 160 operation display fixture. No live streaming or AI execution occurred.", Agents = ["Synthetic workflow agent"], Leader = "Synthetic workflow agent" };
        for (var index = 0; index < 20; index++)
        {
            var id = "stage-" + (index + 1);
            stress.Tasks.Add(new() { Id = id, Title = $"Synthetic stage {index + 1}: inspect and verify", Agent = "Synthetic workflow agent", State = index == 19 ? TaskState.Waiting : TaskState.Done,
                Dependencies = index == 0 ? [] : ["stage-" + index], Result = "Synthetic fixture; not executed." });
            for (var operation = 0; operation < 8; operation++) RuntimeEvents.Append(stress, new() { Source = RuntimeEventSource.Synthetic,
                Kind = operation % 2 == 0 ? RuntimeEventKind.ToolStarted : RuntimeEventKind.ToolCompleted, Agent = "Synthetic workflow agent", TaskId = id, RunId = "stress-" + index,
                Title = $"Synthetic operation {operation + 1} · stage {index + 1}", Detail = "Display stress fixture only. العربية / English content remains selectable.", State = "Simulated" });
        }
        core.Sessions.Save(stress);
        var broken = core.Skills.AddMcpServer("Synthetic broken local tool", Path.Combine(project, "missing-runtime.exe"), [], new Dictionary<string, string>(),
            "experience-broken-local-tool", "Synthetic failure fixture. The executable intentionally does not exist. A user-requested local diagnostic can reproduce and explain the real missing path without AI.");
        core.ConnectionChecks.RecordDiagnostic(new() { SkillId = broken.Id, Agent = "Synthetic fixture; not run", Ok = false, Scope = "Simulated failure; server not launched", Configuration = ConnectionTester.Configuration(broken, core.Skills.SpecFor(broken)),
            Message = "Synthetic missing-runtime example. No diagnostic ran during seeding.", NextAction = "Run the local diagnostic to inspect the actual missing command path." });
        var profile = core.SettingsStore.LoadProject(project); profile.LastSessionId = session.Id; core.SettingsStore.SaveProject(profile);
        core.Settings.Notifications.Enabled = false; core.Settings.WorkspacePanelOpen = false;
        core.Settings.AdditionalData ??= new(); core.Settings.AdditionalData["workspace_utility"] = JsonSerializer.SerializeToElement("Activity");
        core.SettingsStore.Save(core.Settings);
        await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { synthetic = true, version = 1, sessions = new[] { session.Id, stress.Id }, profile = home,
            note = "No AI, paid providers, external accounts, native input, tests or real fallback. Existing review profiles preserved." }, new JsonSerializerOptions { WriteIndented = true }));
        return new { synthetic = true, session = session.Id, stress = stress.Id, profile = home };
    }
}
