using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Cli;

/// <summary>Synthetic examples only, restricted to this phase's explicit isolated review profile.</summary>
internal static class ProfessionalReviewSeed
{
    public static async Task<object> RunAsync(TrexCore core, string codingProject)
    {
        var home = Path.GetFullPath(core.Platform.Paths.DataRoot);
        var phase = Directory.GetParent(home)?.FullName ?? throw new ArgumentException("Review profile required.");
        var trexReview = Path.GetFileName(phase).StartsWith("trex-control-review-", StringComparison.OrdinalIgnoreCase)
            && SessionStore.SamePath(Environment.GetEnvironmentVariable("TREX_HOME") ?? "", home);
        if (!Path.GetFileName(home).Equals("home", StringComparison.OrdinalIgnoreCase)
            || !(trexReview || Path.GetFileName(phase).Equals("tirex-professional-review", StringComparison.OrdinalIgnoreCase))
            || !SessionStore.SamePath(Environment.GetEnvironmentVariable("TIREX_HOME") ?? "", home)
            || !SessionStore.SamePath(codingProject, Path.Combine(phase, "projects", "coding")))
            throw new InvalidOperationException("Demo seeding requires explicit TIREX_HOME for tirex-professional-review/home and its synthetic coding project.");
        var marker = Path.Combine(home, "professional-review-fixtures.json");
        if (File.Exists(marker)) return new { demo = "Already seeded. Existing review choices are preserved." };
        var projects = new[] { codingProject, Path.Combine(phase, "projects", "design"), Path.Combine(phase, "projects", "research") };
        var teams = new[] { "software-builder", "ui-ux-design", "research-lab" };
        var workflows = new[] { "tirex-software-workflow", "tirex-design-workflow", "tirex-research-workflow", "tirex-security-workflow" };
        foreach (var id in workflows)
        {
            var manifest = core.Skills.ManifestOf(id) ?? throw new InvalidOperationException("No such tool: " + id);
            await core.Skills.InstallAsync(manifest, manifest.Permissions.ToDictionary(permission => permission, _ => PermissionChoice.AlwaysAllow), null, default);
        }
        core.Skills.SetEnabled("tirex-security-workflow", false);
        for (var index = 0; index < projects.Length; index++)
        {
            Directory.CreateDirectory(projects[index]);
            var readme = Path.Combine(projects[index], "README.md");
            if (!File.Exists(readme)) await File.WriteAllTextAsync(readme, $"# Synthetic {teams[index]} review project\n\nNo real provider task ran. All content in this project is a review fixture.\n");
            var profile = core.SettingsStore.LoadProject(projects[index]);
            profile.Name = "Demo · " + new[] { "Software Engineering", "UI/UX Design", "Research Lab" }[index];
            profile.Department = teams[index]; profile.MemoryEnabled = true; profile.MemoryReadImports = true;
            profile.MemoryShareWithCloud = false; profile.MemoryAllowAgentWrites = false;
            core.SettingsStore.SaveProject(profile);
            core.Settings.TeamSkills[teams[index]] = [workflows[index]];
            var grant = MemoryGrant.User(core.Memory.Project(projects[index]).Id);
            core.Memory.Record(grant, new() { Kind = MemoryKind.Decision, Content = new[] {
                "Demo decision: preserve source authority and project isolation during certificate changes.",
                "Demo design decision: show one primary action and retain keyboard focus after closing dialogs.",
                "Demo research decision: prefer primary evidence and record contradictory source findings." }[index],
                Source = new("user", "synthetic-fixture", "Synthetic review example; not real project knowledge") });
        }
        var projectId = core.Memory.Project(codingProject).Id;
        var user = MemoryGrant.User(projectId);
        var export = Path.Combine(codingProject, "synthetic-chatgpt-export.json");
        if (!File.Exists(export)) await File.WriteAllTextAsync(export, """[{"id":"professional-synthetic-import","title":"Demo imported history · synthetic","current_node":"m","mapping":{"m":{"parent":null,"message":{"id":"m","author":{"role":"assistant"},"content":{"parts":["Decision: inspect the current certificate source before changing historical behavior."]}}}}}]""");
        var preview = await MemoryImportReview.PreviewAsync(export, core.Memory);
        await MemoryImportReview.ImportAsync(preview, core.Memory, user, false);
        new MemorySourceRegistry(core.Memory).Register(user, "chatgpt", "Demo selected export · synthetic", export, "Synthetic JSON export; no live cloud-history access. Manual sync only.");
        var capture = new MemorySnapshotCapture(core.Memory);
        var snapshot = capture.Parse("""{"schemaVersion":1,"projectReference":"Synthetic coding project","goals":["Review professional workflows"],"completed":[],"decisions":["Keep all generated summaries unverified until current evidence is checked."],"files":["README.md"],"bugs":[],"tasks":["Human review of the isolated build"],"constraints":["No production or global configuration changes"],"preferences":[],"status":"Synthetic agent-provided summary fixture. No AI generation or historical synchronization occurred."}""",
            new(projectId, "Demo agent (synthetic; not authenticated)", SnapshotContextMode.UserAssistedExternal, ["synthetic-fixture"], "Synthetic example only; no external conversation was accessed."));
        capture.Save(user, snapshot);
        var session = new Session { Id = "professional-native-demo", Project = codingProject, Team = "software-builder", Title = "Demo native session and handoff · no AI ran",
            Request = "Inspect current source, preserve project boundaries, and hand off remaining review.", Status = SessionStatus.Unverified,
            Agents = ["Synthetic example (not run)"], Leader = "Synthetic example (not run)",
            Messages = [new() { From = "Trex", Type = MessageType.Result, Text = "Decision: preserve source-first authority.\nRemaining: human review and real provider verification.\nSynthetic example: no AI ran and no tests were executed." }],
            Outcome = new() { Headline = "Synthetic native-session example", Reason = "No AI call or code change occurred.", Verification = "Not run; fixture only." } };
        NativeSessionRecorder.Capture(core.Memory, user with { ReadGlobal = false, ReadImports = false }, session);
        session.MemoryUses = [new("Synthetic example (not run)", "No provider", "Prepared local handoff", await new MemoryContextEngine(core.Memory).BuildAsync(user, "source boundaries review", codingProject))];
        core.Sessions.Save(session);
        await File.WriteAllTextAsync(Path.Combine(codingProject, "synthetic-handoff.md"), "# Synthetic professional handoff\n\nNo AI ran.\n\n" + await new MemoryContextEngine(core.Memory).HandoffAsync(user, session.Request, codingProject,
            new("Inspect source and preserve boundaries", ["Synthetic project and evidence prepared"], ["Human UX review", "Explicit real-provider checks"], ["All model output remains unverified"])));
        var cli = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "trex");
        var local = core.Skills.AddMcpServer("Demo project memory · local read-only", cli, ["memory", "mcp", "--project", codingProject], new Dictionary<string, string>(),
            "professional-demo-memory", "Synthetic project only. Server handshake can be checked without AI or external quota. Agent usage is not tested.");
        core.Skills.AddMcpServer("Demo tool needing setup · disabled", cli, ["memory", "mcp", "--project", codingProject], new Dictionary<string, string>(),
            "professional-demo-disabled", "Synthetic disabled connection to inspect setup repair. No external service.");
        core.Skills.SetEnabled("professional-demo-disabled", false);
        var probe = await core.McpProbe.TestAsync(core.Skills.SpecFor(local)!, default, TimeSpan.FromSeconds(10));
        if (!probe.Ok) throw new InvalidOperationException("Synthetic local server handshake failed: " + probe.Message);
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        core.Settings.LastProject = codingProject; core.Settings.RecentProjects = projects.ToList(); core.Settings.ActiveJobTeam = "software-builder";
        core.SettingsStore.Save(core.Settings);
        if (trexReview) await TrexRuntimeReviewSeed.SeedAsync(core, projects);
        await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { synthetic = true, version = 1, projects, localHandshake = new { probe.Ok, probe.ServerName, probe.Tools, probe.Message },
            readinessExamples = new[] { "Ready: all required/recommended capabilities satisfied (simulation)", "Partially ready: recommended skill missing (simulation)", "Needs setup: required AI unavailable (simulation)" },
            limitations = "Synthetic fixtures; no AI, paid APIs, external history or package installation." }, new JsonSerializerOptions { WriteIndented = true }));
        return new { demo = "Professional review seeded; synthetic content only.", projects, localServerHandshake = probe.Ok };
    }
}
