using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;

namespace Trex.Cli;

internal static class MemoryCommand
{
    private static string? Option(string[] args, string name)
    { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    public static async Task<int> RunAsync(string[] args)
    {
        var operation = args.FirstOrDefault() ?? "help";
        var projectPath = Option(args, "--project");
        if (operation == "help" || projectPath is null)
        {
            Console.Error.WriteLine("trex memory <search|context|handoff|import|export|backup|restore|relocate|rebuild|semantic-index|code-index|code|candidates|extract|accept|reject|mcp> --project <folder> [--query <text>] [--as-of <ISO-8601 timestamp with timezone>] [--file <path>] [--provider trex|chatgpt|opencode|codex] [--bundle <local-directory>] [--mode lexical|semantic|hybrid]");
            Console.Error.WriteLine("MCP is read-only for this project by default. Explicit flags: --write --global-read --global-write --imports. --cloud permits exposing this context to a cloud client. No agent configuration is changed.");
            return operation == "help" ? 0 : 2;
        }
        projectPath = Path.GetFullPath(projectPath);
        if (!Directory.Exists(projectPath)) throw new ArgumentException("Project folder does not exist.");
        var platform = PlatformFactory.Create();
        var store = new MemoryStore(Path.Combine(platform.Paths.DataRoot, "memory", "memory.db"));
        if (Option(args, "--bundle") is { } bundle) store.ConfigureEmbeddingBundle(bundle);
        if (operation == "relocate")
        {
            var existingId = Option(args, "--id") ?? throw new ArgumentException("Use --id <existing-memory-project-id> for explicit relocation.");
            store.RelocateProject(existingId, projectPath);
            Console.WriteLine(JsonSerializer.Serialize(new { relocated = existingId }, Json.Options));
            return 0;
        }
        var project = store.Project(projectPath);
        var user = MemoryGrant.User(project.Id);
        var query = Option(args, "--query") ?? "";
        var file = Option(args, "--file");
        if (operation == "mcp")
        {
            var grant = new MemoryGrant(project.Id, true, args.Contains("--write"), args.Contains("--global-read"),
                args.Contains("--global-write"), args.Contains("--imports"), args.Contains("--cloud"), args.Contains("--code-read"));
            await MemoryMcpServer.RunAsync(Console.In, Console.Out, new(store, grant, projectPath), default);
            return 0;
        }
        object result;
        switch (operation)
        {
            case "experience-demo":
                result = await ExperienceReviewSeed.RunAsync(new TrexCore(platform), projectPath);
                break;
            case "intelligence-demo":
            case "capabilities-demo":
                result = await IntelligenceReviewSeed.RunAsync(new TrexCore(platform), projectPath);
                break;
            case "professional-demo":
                result = await ProfessionalReviewSeed.RunAsync(new TrexCore(platform), projectPath);
                break;
            case "demo":
                if (args.Contains("--review-tools"))
                {
                    var reviewCore = new TrexCore(platform);
                    var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "trex.exe" : "agex");
                    reviewCore.Skills.AddMcpServer("T-Rex demo knowledge", executable, ["memory", "mcp", "--project", projectPath], new Dictionary<string, string>(),
                        "tirex-demo-knowledge", "Local review fixture: read-only memory for the synthetic demo project. No external API, package download or agent call is needed for a server handshake.");
                    reviewCore.Skills.AddMcpServer("T-Rex demo code", executable, ["memory", "mcp", "--project", projectPath, "--code-read"], new Dictionary<string, string>(),
                        "tirex-demo-code", "Local review fixture: read-only C# syntax index for the synthetic demo project. No source editing or external service.");
                }
                foreach (var text in new[] { "Payment certificates require an idempotency key to prevent duplicate treasury entries.", "المستخلص يحتاج مفتاح منع التكرار قبل إنشاء حركة الخزينة.", "Current source and tests outrank historical AI claims." })
                    store.Record(user, new() { Content = text, Kind = MemoryKind.Decision, Source = new("user", "phase2-demo", "Synthetic review fixture") });
                store.Record(user, new() { Content = "Prefer small reversible changes with focused tests.", Scope = MemoryScope.Global, Kind = MemoryKind.DeveloperPreference, Source = new("user", "phase2-demo-global", "Explicit synthetic reusable preference") });
                new MemoryIngestion(store).Import(user, new("agex", "phase2-demo-source", "Synthetic candidate review", DateTimeOffset.UnixEpoch,
                    [new("demo-message", "user", "Decision: preserve project isolation before ranking.\nLesson: stale code summaries require current-source inspection.", null)]));
                if (args.Contains("--review-tools"))
                {
                    var reviewCore = new TrexCore(platform);
                    var context = await new MemoryContextEngine(store).BuildAsync(user, "payment certificate", projectPath);
                    reviewCore.Sessions.Save(new Trex.Core.Sessions.Session
                    {
                        Id = "tirex-review-demo", Project = projectPath, Title = "Demo: inspect previous project work (no AI ran)",
                        Request = "Review current payment source before continuing.", Status = Trex.Core.Sessions.SessionStatus.Unverified,
                        Messages = [new() { From = "Trex", Type = Trex.Core.Sessions.MessageType.System, Text = "Synthetic review fixture. No AI task ran and no files were changed. Open Memory Used to inspect prepared context." }],
                        MemoryUses = [new("Demo agent (not run)", "No provider", "Synthetic context preview", context)]
                    });
                }
                result = new { demo = "Synthetic project/global/source data added. Use Memory > Overview to index code or select an optional local model." }; break;
            case "search":
                var memory = new MemoryTools(store, user, projectPath);
                result = Option(args, "--as-of") is { } at
                    ? await memory.CallAsync("memory.search_as_of", JsonSerializer.SerializeToElement(new { query, as_of = at }), default)
                    : await memory.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { query, mode = Option(args, "--mode") ?? "hybrid" }), default);
                break;
            case "semantic-index": result = await store.RebuildSemanticAsync(user); break;
            case "code-index": result = await new MemoryCodeIndex(store).IndexAsync(user, projectPath); break;
            case "code": result = await new MemoryCodeIndex(store).SearchAsync(user, projectPath, query); break;
            case "candidates": result = new MemoryIntelligence(store).Candidates(user); break;
            case "extract": result = new MemoryIntelligence(store).Extract(user, Option(args, "--id") ?? throw new ArgumentException("Use --id <source-id>.")); break;
            case "accept": case "reject": result = (object?)new MemoryIntelligence(store).Review(user, Option(args, "--id") ?? throw new ArgumentException("Use --id <candidate-id>."), operation == "accept") ?? new { rejected = true }; break;
            case "context": result = await new MemoryContextEngine(store).BuildAsync(user, query, projectPath); break;
            case "handoff": Console.WriteLine(await new MemoryContextEngine(store).HandoffAsync(user, query, projectPath)); return 0;
            case "export":
                RequireNewFile(file); await File.WriteAllTextAsync(file!, store.Export(user)); result = new { exported = file }; break;
            case "backup":
                RequireNewFile(file); store.Backup(file!); result = new { backed_up = file }; break;
            case "restore":
                if (file is null || !args.Contains("--confirm")) throw new ArgumentException("Restore replaces all memory. Supply --file <backup> --confirm. A safety backup is created first.");
                result = new { safety_backup = store.Restore(file) }; break;
            case "rebuild": store.RebuildIndexes(); result = new { rebuilt = true }; break;
            case "import":
                if (file is null || new FileInfo(file).Length > 32 * 1024 * 1024) throw new ArgumentException("Choose an export up to 32 MiB.");
                var provider = Option(args, "--provider") ?? "agex";
                var importer = MemoryIngestion.Importers.FirstOrDefault(i => i.Provider == provider) ?? throw new ArgumentException("Unsupported provider. Supported: trex, chatgpt, opencode, codex.");
                result = new { completed = await new MemoryIngestion(store).ImportFileAsync(user, provider, file, projectPath) }; break;
            default: throw new ArgumentException("Unknown memory command.");
        }
        Console.WriteLine(JsonSerializer.Serialize(result, Json.Options));
        return 0;
    }
    private static bool SessionPath(string? a, string b) => a is not null && Trex.Core.Sessions.SessionStore.SamePath(a, b);
    private static void RequireNewFile(string? path)
    { if (path is null || File.Exists(path)) throw new ArgumentException("Use --file with a new output path."); }
}
