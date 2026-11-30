using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Core.Memory;

namespace Trex.Cli;

internal static class TrexRuntimeReviewSeed
{
    public static async Task SeedAsync(TrexCore core, string[] projects)
    {
        foreach (var project in projects)
        {
            var profile = core.SettingsStore.LoadProject(project);
            var session = new Session
            {
                Id = "trex-runtime-" + Path.GetFileName(project), Project = project, Team = profile.Department,
                Title = "T-Rex control center · synthetic review", Status = SessionStatus.Unverified,
                Request = "Synthetic review: inspect source, plan bounded work, run checks, review findings, and hand off. مراجعة المشروع مع أسماء طويلة ومسارات مختلطة / src/Observability/ProviderSessionCoordinator.cs",
                Agents = ["Codex · synthetic", "Claude · synthetic", "Gemini · synthetic"], Leader = "Codex · synthetic",
                Outcome = new() { Headline = "Synthetic review scenario", Reason = "No AI call, command, test or code change occurred. These examples demonstrate the review UI.", Verification = "Not run; synthetic fixtures only." },
            };
            void Add(RuntimeEventKind kind, string title, string detail = "", string agent = "Codex · synthetic", string run = "demo-main", string parent = "demo-main", UsageReport? usage = null, string path = "", int? exit = null, string native = "")
                => RuntimeEvents.Append(session, new() { Kind = kind, Source = RuntimeEventSource.Synthetic, Title = title, Detail = detail, Agent = agent, Provider = agent.Split(' ')[0], Model = "Synthetic long model name / demonstration only", RunId = run, ParentId = parent, NativeId = native, Usage = usage, Path = path, ExitCode = exit, State = "Simulated", Seconds = 1.25 });
            Add(RuntimeEventKind.RequestStarted, "Synthetic task received", session.Request, parent: "");
            Add(RuntimeEventKind.TeamSelected, profile.Department, "Synthetic department demonstration", parent: "");
            Add(RuntimeEventKind.PlanCreated, "Plan · source, implementation, verification, review", "Independent reads may run in parallel. Conflicting writes serialize. Sensitive work requires approval. Quality gates below are synthetic examples.");
            Add(RuntimeEventKind.AgentStarted, "Main implementation agent · simulated", AgentNativeCapabilities.For(core.Registry.Get("codex")!).Summary, parent: "");
            var grant = MemoryGrant.User(core.Memory.Project(project).Id) with { ReadGlobal = false };
            var context = await new MemoryContextEngine(core.Memory).BuildAsync(grant, "source decision review", project);
            session.MemoryUses.Add(new("Synthetic main agent", "Synthetic local review", "demo", context));
            Add(RuntimeEventKind.MemoryRead, "T-Rex Memory · prepared local context", "Synthetic retrieval preview. Context was not submitted to any provider.\n" + context.Text);
            Add(RuntimeEventKind.SkillUsed, "Using software workflow · simulated", "Selected workflow does not prove an external tool ran.");
            Add(RuntimeEventKind.SkillUsed, "Review guidance supplied", "Synthetic context supply, not proof that a reviewer followed this guidance.");
            Add(RuntimeEventKind.SkillUsed, "Verification guidance supplied", "Synthetic context supply only.");
            Add(RuntimeEventKind.McpCall, "Context7 · simulated documentation call", "Fixture only; no MCP tool call occurred.");
            Add(RuntimeEventKind.FileRead, "Inspecting ProviderSessionCoordinator.cs · simulated", path: "src/Observability/ProviderSessionCoordinator.cs");
            foreach (var file in new[] { "src/Runtime/ActivityProjection.cs", "src/Runtime/RuntimeGraph.cs", "tests/ActivityGroupingTests.cs", "docs/قرارات-المشروع/Architecture.md", "src/ProviderAdapters/LongProviderAndModelNames/ConnectionPermissions.cs" })
                Add(RuntimeEventKind.FileRead, "Inspecting " + Path.GetFileName(file), "Synthetic inspection; no source access occurred.", path: file);
            Add(RuntimeEventKind.SubAgentStarted, "Reviewer · simulated child started", "Task: review isolation and nullable usage", "Reviewer · synthetic", parent: "demo-main");
            Add(RuntimeEventKind.CommandStarted, "dotnet test --filter RuntimeTests · simulated", "Working directory: synthetic project. No command ran.", path: project, native: "demo-command");
            Add(RuntimeEventKind.CommandOutput, "Terminal output · simulated", "Example output: 128 passed. This text is synthetic; it is not evidence of executed tests.", native: "demo-command");
            Add(RuntimeEventKind.CommandCompleted, "Command complete · simulated exit 0", "Fixture-only result", exit: 0, native: "demo-command");
            Add(RuntimeEventKind.TestCompleted, "Tests · simulated 128 passed", "No tests ran. Demonstration of provider-reported events only.");
            Add(RuntimeEventKind.FileChanged, "3 files modified · simulated", "src/Observability/ProviderSessionCoordinator.cs\ntests/RuntimeTests.cs\ndocs/ARCHITECTURE.md", path: "src/Observability/ProviderSessionCoordinator.cs");
            Add(RuntimeEventKind.ReviewStarted, "Review · simulated isolation check");
            Add(RuntimeEventKind.ReviewFinding, "Review finding · simulated stale callback", "Example: an old session callback must not populate a newly selected project.", "Reviewer · synthetic");
            Add(RuntimeEventKind.SubAgentCompleted, "Reviewer · simulated completion", "Synthetic result only; no actual review ran.", "Reviewer · synthetic");
            Add(RuntimeEventKind.ApprovalRequired, "Approval example · simulated migration", "Scope: synthetic project. Schema-changing command would need approval. This event is display-only; it grants no permissions.");
            Add(RuntimeEventKind.Error, "Gemini · simulated authentication expiry", "No real provider failure. Reconnect provider before retrying authorized work.", "Gemini · synthetic");
            Add(RuntimeEventKind.Retry, "Retry example · simulated backoff", "No retry scheduled. Provider changes need explicit user selection.");
            Add(RuntimeEventKind.UsageUpdated, "Known usage · synthetic", agent: "Codex · synthetic", usage: new() { InputTokens = 18400, OutputTokens = 4200, CachedInputTokens = 12100, Source = "Synthetic fixture" });
            Add(RuntimeEventKind.AgentStarted, "Review agent · simulated", agent: "Claude · synthetic", run: "demo-review", parent: "");
            Add(RuntimeEventKind.UsageUpdated, "Partial usage · synthetic", agent: "Claude · synthetic", run: "demo-review", parent: "demo-review", usage: new() { InputTokens = 9300, Source = "Synthetic fixture" });
            Add(RuntimeEventKind.UsageUpdated, "Not reported by provider · synthetic", agent: "Gemini · synthetic", run: "demo-unknown", parent: "");
            Add(RuntimeEventKind.TaskCompleted, "Working handoff · synthetic", "Completed: synthetic examples prepared. Remaining: human review, real authorized provider journeys. Decision: current source/tests remain authoritative. Known issue: no real provider compatibility certification. Next: review this profile and run permitted tasks.");
            session.Messages.Add(new() { From = "Trex", Type = MessageType.Result, Text = session.Outcome.Reason });
            core.Sessions.Save(session);
            profile.LastSessionId = session.Id; core.SettingsStore.SaveProject(profile);
        }
    }
}
