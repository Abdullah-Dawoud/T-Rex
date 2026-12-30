using System.Diagnostics;
using System.Text;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Skills;

namespace Trex.Cli;

/// <summary>
/// The trex command. With no arguments it opens the desktop app; everything
/// else works in a terminal and uses the same engine and data as the app.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        if (args.FirstOrDefault() == Trex.Core.Connections.TrexControlBridge.RelayFlag)
            return Trex.Core.Connections.TrexControlBridge.RelayAsync(args).GetAwaiter().GetResult();
        if (args.FirstOrDefault() == Trex.Core.Connections.WorkspaceMcpTransport.RelayFlag)
            return await Trex.Core.Connections.WorkspaceMcpTransport.RelayAsync(args);
        var command = args.Length == 0 ? "open" : args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();
        try
        {
            return command switch
            {
                "open" => OpenDesktop(rest),
                "--safe-mode" => OpenDesktop(["--safe-mode"]),
                "run" => await RunAsync(rest),
                "--cli" or "cli" or "chat" => await InteractiveAsync(rest),
                "doctor" => await DoctorAsync(),
                "spino-check" => await SpinoCheckAsync(rest),
                "agents" => await AgentsAsync(),
                "models" => await ModelsAsync(rest),
                "project" => Project(rest),
                "sessions" => Sessions(rest),
                "memory" => await MemoryCommand.RunAsync(rest),
                "skills" => await SkillsAsync(rest),
                "production-tools" => await ProductionToolsAsync(rest),
                "workspace-mcp" => await WorkspaceMcpAsync(rest),
                "update" => await UpdateAsync(rest),
                "repair" => Repair(),
                "settings" => SettingsCommand(rest),
                "backup" => Backup(),
                "uninstall" => Uninstall(rest),
                "version" or "--version" or "-v" => Print($"T-Rex {TrexInfo.Version} ({Trex.Core.Platform.PlatformFactory.Create().RuntimeId})"),
                "help" or "--help" or "-h" or "/?" => Help(),
                _ => Unknown(command),
            };
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled."); return 130; }
        catch (Exception ex) when (ex is InvalidOperationException or SkillException or IOException or UnauthorizedAccessException or Trex.Core.Connections.InstallFailedException)
        {
            Console.Error.WriteLine("trex: " + ex.Message);
            return 1;
        }
        finally
        {
            // A command that started the core stops it: the programs it started end and the log records the stop.
            _core?.Stop();
        }
    }

    private static async Task<int> WorkspaceMcpAsync(string[] args)
    {
        if (args is not ["configure-antigravity", "--project", var project] || !Directory.Exists(project))
            return Print("Usage: trex workspace-mcp configure-antigravity --project <existing-directory>");
        var adapter = Core().Registry.Detect("antigravity");
        if (adapter.Path is null) throw new InvalidOperationException("Install or connect Antigravity before configuring the workspace.");
        await Trex.Core.Connections.WorkspaceMcpTransport.ConfigureAntigravityAsync(project, default);
        return Print("Workspace binding configured. Antigravity native permissions still apply. Run a read-only workspace MCP request to verify access.");
    }

    private static TrexCore? _core;
    private static TrexCore Core()
    {
        if (_core is not null) return _core;
        _core = new TrexCore();
        _core.Start();
        foreach (var notice in _core.StartupNotices) Console.Error.WriteLine("note: " + notice);
        return _core;
    }

    private static int Print(string text) { Console.WriteLine(text); return 0; }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"trex: unknown command '{command}'. Run 'trex help'.");
        return 2;
    }

    private static int Help() => Print($"""
        T-Rex {TrexInfo.Version} - AI workspace

        Usage:
          trex                         Open the desktop app
          trex --safe-mode             Open the desktop app without skills
          trex run "<request>"         Run one request in this terminal
               [--project <folder>] [--team <id>] [--agents codex,antigravity] [--mode auto|ask|plan|build] [--attach <file>]... [--yes]
               --yes answers routine approval prompts for this run only. It does not grant Full Access.
               [--full-access]      Ask for Full Access for this run only: the grant is printed, confirmed once, recorded in access-grants.jsonl and never saved.
                                    [--accept-full-access] is the second opt-in a run without a terminal needs (or set TREX_FULL_ACCESS_ACCEPT=1).
          trex --cli                   Type requests one after another in this terminal
          trex doctor                  Check T-Rex, agents, skills and storage
          trex agents                  List agents (install and sign-in state) and other tools
          trex models [<agent>] [--refresh]   Models each agent reports (uses no model quota)
          trex project [<folder>]      Show or change the current project
          trex sessions [list|show <id>|search <text>|export <id> <file>|continue <id>|delete <id>]
          trex memory <search|context|handoff|import|export|backup|restore|relocate|rebuild|mcp> --project <folder>
               mcp: [--write] [--global-read] [--global-write] [--imports] [--cloud]
          trex skills [list|catalog|install <id>|remove <id>|enable <id>|disable <id>|update]
          trex production-tools [list|install <id> [--archive <verified zip>]]
          trex update [--check]        Check for and install T-Rex updates
          trex repair                  Fix T-Rex's own files and settings
          trex settings export <file> | import <file>
          trex backup                  Back up settings, projects and the skill list
          trex uninstall               Remove T-Rex (keeps agents and your projects)
          trex version
        """);

    private static async Task<int> ProductionToolsAsync(string[] args)
    {
        var core = new TrexCore();
        if (args is [] or ["list"])
            return Print(string.Join("\n", Trex.Core.Connections.ProductionTools.Catalog.Select(core.ProductionTools.Inspect)
                .Select(status => $"{status.Tool.Id}: {status.Executable ?? "not detected"}")));
        if (args is ["install", var id, ..] && (args.Length == 2 || args is [_, _, "--archive", _])
            && Trex.Core.Connections.ProductionTools.FindDefinition(id) is not null)
        {
            if (args.Length == 2 && !core.Settings.Permissions.Network)
                throw new InvalidOperationException("Enable network permission or supply the pinned release archive.");
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
            Console.CancelKeyPress += cancel;
            try { return Print(await core.ProductionTools.InstallAsync(id, cancellation.Token, args.Length == 4 ? args[3] : null)); }
            finally { Console.CancelKeyPress -= cancel; }
        }
        return Unknown("production-tools");
    }

    // --------------------------------------------------------- desktop

    private static int OpenDesktop(string[] args)
    {
        // Beside this command first; otherwise the installers' own folder (identified by install.json), for a trex that was copied elsewhere.
        var windows = OperatingSystem.IsWindows();
        var path = Trex.Core.Updates.CommandPath.FindDesktop(AppContext.BaseDirectory, windows, Trex.Core.Updates.CommandPath.DefaultInstallFolders());
        if (path is null)
        {
            Console.Error.WriteLine(Trex.Core.Updates.CommandPath.FixHint(windows));
            return 1;
        }
        var psi = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        return 0;
    }

    // ------------------------------------------------------------ run

    private sealed class ConsoleHost(bool assumeYes, bool fullAccess) : IEngineHost
    {
        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken)
        {
            // A run that is being stopped has not been answered. Deny would read as a refusal the person never gave.
            if (cancellationToken.IsCancellationRequested) return Task.FromResult(ApprovalDecision.Stopped);
            Console.WriteLine();
            Console.WriteLine($"? {request.Title} {request.Detail}");
            // The same rule the app's host applies: a run with Full Access allows routine work (reads and project writes) without asking.
            if (fullAccess && Trex.Core.Orchestration.FullAccessPolicy.On.AutoApproves(request)) { Console.WriteLine("  Full Access: allowed."); return Task.FromResult(ApprovalDecision.Allow); }
            if (assumeYes && request.CoveredByBlanketAllowance) { Console.WriteLine("  --yes given: allowed."); return Task.FromResult(ApprovalDecision.Allow); }
            // --yes answers routine prompts only. A sensitive, destructive, financial or external-write action is outside what it answers, and
            // a run that already has Full Access does not say otherwise.
            if (assumeYes && !fullAccess) Console.WriteLine($"  --yes does not cover {request.Risk.ToString().ToLowerInvariant()} actions: they are outside what --yes answers, so this one needs its own answer.");
            if (Console.IsInputRedirected) { Console.WriteLine(assumeYes ? "  No terminal to ask; not allowed." : "  No terminal to ask; not allowed. Use --yes to allow."); return Task.FromResult(ApprovalDecision.Deny); }
            Console.Write("  Allow? [y/N] ");
            var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            return Task.FromResult(answer is "y" or "yes" ? ApprovalDecision.Allow : ApprovalDecision.Deny);
        }

        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken)
        {
            Console.WriteLine();
            if (Console.IsInputRedirected) return Task.FromResult<string?>(null);
            InteractiveQuestions.Normalize(question);
            while (!question.Completed && !cancellationToken.IsCancellationRequested)
            {
                var step = question.Questions[question.CurrentIndex];
                Console.WriteLine($"? {question.From} · {question.CurrentIndex + 1}/{question.Questions.Count}: {step.Prompt}");
                foreach (var option in step.Options) Console.WriteLine($"  {option.Id}: {option.Label}");
                Console.WriteLine("  Other — Write my own answer. Type back for the previous question; empty input pauses.");
                if (step.Optional) Console.WriteLine("  Type skip to skip this optional question.");
                Console.Write("  Answer: ");
                var answer = Console.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(answer)) return Task.FromResult<string?>(null);
                if (answer == "back") { InteractiveQuestions.MoveBack(question); continue; }
                step.Skipped = answer == "skip" && step.Optional;
                var selected = answer.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var known = selected.All(id => step.Options.Any(option => option.Id == id));
                step.Selected = known ? selected.ToList() : [];
                step.Other = !known && !step.Skipped;
                step.CustomAnswer = step.Other ? answer : "";
                if (!InteractiveQuestions.MoveNext(question, out var error)) Console.WriteLine("  " + error);
            }
            return Task.FromResult<string?>(question.Completed ? InteractiveQuestions.Responses(question) : null);
        }
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.FindIndex(args, arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>The options that take the next token as their value. A token they consume is never a flag.</summary>
    private static readonly string[] ValueOptions = ["--project", "--team", "--agents", "--mode", "--attach"];

    /// <summary>
    /// True when one of <paramref name="names"/> is a flag of its own: a token no value-taking option consumed. A value such as
    /// <c>--team -y</c> therefore never turns <c>-y</c> into a flag.
    /// </summary>
    private static bool Flag(string[] args, params string[] names)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (ValueOptions.Contains(args[index], StringComparer.OrdinalIgnoreCase)) { index++; continue; }
            if (names.Contains(args[index], StringComparer.Ordinal)) return true;
        }
        return false;
    }

    private static IEnumerable<string> CapabilityNotes(TrexCore core, IReadOnlyList<Trex.Core.Orchestration.TeamMember> members, Trex.Core.Orchestration.RequestIntent intent) =>
        Trex.Core.Orchestration.CapabilityRouting.Plan(intent, members, core.Settings.Permissions, core.ToolServers(), OperatingSystem.IsWindows()).Missing
            .Select(item => $"{item.Title}. {item.Detail} ({item.FixLabel})");

    private static async Task<int> RunAsync(string[] args)
    {
        var flags = ValueOptions;
        var words = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            if (flags.Contains(args[index], StringComparer.OrdinalIgnoreCase)) { index++; continue; }
            if (args[index] is "--yes" or "-y" or FullAccessRequest.Flag or FullAccessRequest.AcceptFlag) continue;
            words.Add(args[index]);
        }
        var request = string.Join(' ', words).Trim();
        if (request.Length == 0 && Console.IsInputRedirected) request = (await Console.In.ReadToEndAsync()).Trim();
        if (request.Length == 0) { Console.Error.WriteLine("trex run: give the request in quotes, for example: trex run \"add a README\""); return 2; }
        var mode = Trex.Core.Orchestration.ChatMode.Auto;
        if (Option(args, "--mode") is { } text && !Enum.TryParse(text, true, out mode)) { Console.Error.WriteLine("trex run: --mode is auto, ask, plan or build."); return 2; }
        var attach = new List<string>();
        for (var index = 0; index < args.Length; index++)
            if (args[index].Equals("--attach", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length) { Console.Error.WriteLine("trex run: --attach needs a file path."); return 2; }
                attach.Add(Path.GetFullPath(args[++index]));
            }
        var missing = attach.FirstOrDefault(path => !File.Exists(path));
        if (missing is not null) { Console.Error.WriteLine($"trex run: attachment not found: {missing}"); return 2; }
        // Full Access is its own request with its own consent; --yes answers routine prompts and grants nothing.
        return await ExecuteAsync(request, Option(args, "--project"), Option(args, "--team"), Option(args, "--agents"),
            Flag(args, "--yes", "-y"), mode, attach, Flag(args, FullAccessRequest.Flag),
            Flag(args, FullAccessRequest.AcceptFlag) || FullAccessRequest.AcceptedByEnvironment(Environment.GetEnvironmentVariable(FullAccessRequest.AcceptVariable)));
    }

    private static async Task<int> ExecuteAsync(string request, string? projectOption, string? team, string? agents, bool yes,
        Trex.Core.Orchestration.ChatMode mode = Trex.Core.Orchestration.ChatMode.Auto, IReadOnlyList<string>? attachPaths = null,
        bool fullAccess = false, bool acceptFullAccess = false, Session? resumeSession = null)
    {
        var core = Core();
        var projectPath = Path.GetFullPath(resumeSession is { Project.Length: > 0 } continuing ? continuing.Project
            : projectOption ?? (core.Settings.LastProject.Length > 0 ? core.Settings.LastProject : Directory.GetCurrentDirectory()));
        if (!Directory.Exists(projectPath)) { Console.Error.WriteLine($"Project folder not found: {projectPath}"); return 1; }
        var profile = core.SettingsStore.LoadProject(projectPath);
        // Full Access: printed, confirmed once and recorded before any agent starts, and never inferred from --yes.
        var jobTeam = team is null ? null : Trex.Core.Teams.JobTeamCatalog.Get(team);
        var productionTools = fullAccess ? Trex.Core.Connections.ProductionTools.RequiredFor(jobTeam, request).Select(tool => tool.Id).ToArray() : [];
        var blocked = Trex.Core.Orchestration.FullAccessPolicy.BlockedReason(core.Settings, core.SafeMode, profile);
        var interactive = !Console.IsInputRedirected;
        var grant = FullAccessRequest.Decide(fullAccess, acceptFullAccess, blocked, interactive, answer: null);
        if (grant.Outcome is FullAccessOutcome.Confirmed or FullAccessOutcome.NeedsConfirmation)
        {
            Console.WriteLine(Trex.Core.Orchestration.FullAccessPolicy.GrantText(productionTools));
            if (grant.Outcome == FullAccessOutcome.NeedsConfirmation)
            {
                Console.Write(FullAccessRequest.ConfirmationPrompt);
                grant = FullAccessRequest.Decide(fullAccess, acceptFullAccess, blocked, interactive, Console.ReadLine());
            }
        }
        if (grant.Outcome is not (FullAccessOutcome.NotRequested or FullAccessOutcome.Confirmed))
        {
            Console.Error.WriteLine("trex run: " + grant.Message);
            return 1;
        }
        if (grant.Granted)
        {
            Console.WriteLine(Trex.Core.Orchestration.FullAccessPolicy.GrantBanner);
            // The production tools this request needs are granted for this run only: they are added in memory and never written to the project.
            foreach (var tool in productionTools)
                if (!profile.ProductionToolGrants.Contains(tool)) profile.ProductionToolGrants.Add(tool);
        }
        var members = core.BuildMembers(profile, team, agents?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (members.Count == 0) { Console.Error.WriteLine("No agent is ready. Run 'trex agents' to see what T-Rex found."); return 1; }
        if (grant.Granted)
            foreach (var record in FullAccessRequest.LedgerEvents(members.Select(member => member.Adapter.Id), DateTimeOffset.UtcNow))
                core.AccessLedger.Record(record);
        var active = core.Skills.ForRequest(profile.Skills);
        // Pages in the project are served on 127.0.0.1 for the length of the request when it needs a browser.
        var intent = Trex.Core.Orchestration.RequestClassifier.Classify(request, mode, projectPath, attachPaths is { Count: > 0 });
        // The same builder the window uses, so the terminal names the hosted search provider too.
        var destinations = TrexCore.CloudDestinations(members, intent, core.Settings.Permissions);
        if (destinations.Count > 0) Console.WriteLine($"Note: your request and the files agents read go to {string.Join(", ", destinations)}.");
        IReadOnlyList<Trex.Core.Attachments.Attachment> attachments = [];
        if (attachPaths is { Count: > 0 })
        {
            if (!core.Settings.Permissions.ReadFiles) { Console.Error.WriteLine("trex run: file-read permission is off, so attachments cannot be supplied."); return 1; }
            var folder = Path.Combine(core.Platform.Paths.DataRoot, "attachments", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
            var (prepared, refused) = await core.Attachments.PrepareAsync(folder, attachPaths, false, CancellationToken.None);
            foreach (var line in refused) Console.WriteLine("Not attached: " + line);
            attachments = prepared;
            if (prepared.Any(item => item.Kind == Trex.Core.Attachments.AttachmentKind.Image))
                intent = intent with { Needs = intent.Needs | Trex.Core.Orchestration.NeededCapability.ImageInput, RequiresVisualInput = true };
            foreach (var delivery in Trex.Core.Attachments.AttachmentService.Plan(prepared, members.Select(member => (member.Adapter, member.Model, member.VisionModel))))
                Console.WriteLine($"Attachments for {delivery.AgentName} ({delivery.Destination}): {string.Join("; ", delivery.Lines)}");
        }
        await using var web = intent.Kind != Trex.Core.Orchestration.RequestKind.Chat && intent.Wants(Trex.Core.Orchestration.NeededCapability.LocalWeb)
            && intent.Targets.All(target => target.Kind != Trex.Core.Orchestration.TargetKind.Loopback) && Trex.Core.Runtime.LocalWebServer.EntryPage(projectPath) is not null
            ? Trex.Core.Runtime.LocalWebServer.Start(projectPath) : null;
        var localUrl = web is null ? "" : web.UrlFor(Trex.Core.Runtime.LocalWebServer.EntryPage(projectPath)!).AbsoluteUri;
        var engine = core.CreateRequest(projectPath, request, new ConsoleHost(yes, grant.Granted), members, profile, active.Instructions, active.McpServers, attachments: attachments, mode: mode, localUrl: localUrl, intentOverride: attachPaths is { Count: > 0 } ? intent : null,
            nativeWorkspaceAutonomy: grant.Autonomy, resumeSession: resumeSession, startInOneSession: true);
        Console.WriteLine($"Mode: {Trex.Core.Orchestration.RequestIntent.KindLabel(engine.Intent.Kind)} ({engine.Intent.Why})");
        foreach (var missing in engine.Intent.Kind == Trex.Core.Orchestration.RequestKind.Build ? CapabilityNotes(core, members, engine.Intent) : []) Console.WriteLine("Note: " + missing);
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Console.WriteLine("\nCancelling (agents are being stopped)..."); cancel.Cancel(); };
        engine.TimelineAdded += entry => Console.WriteLine($"{entry.At.ToLocalTime():HH:mm:ss}  {Glyph(entry.Kind)} {entry.Text}");
        engine.MessageAdded += message =>
        {
            if (message.Type is MessageType.Question && message.To != "User") Console.WriteLine($"          {message.From} asks {message.To}: {Short(message.Text)}");
        };
        Console.WriteLine($"T-Rex {TrexInfo.Version}: {members.Count} agent(s) in {profile.Name}. Leader: {engine.Session.Leader}. Ctrl+C cancels.");
        var session = await engine.RunAsync(cancel.Token);
        Console.WriteLine();
        foreach (var line in SessionStatusText.ResultLines(session.Status, session.Outcome)) Console.WriteLine(line);
        foreach (var change in session.Changes.Take(30)) Console.WriteLine($"  {change.Kind,-8} {change.Path}");
        Console.WriteLine($"Session {session.Id} saved. Open the desktop app to see the Agent Room.");
        return SessionStatusText.ExitCode(session.Status);
    }

    private static string Glyph(TimelineKind kind) => kind switch
    {
        TimelineKind.Done => "[ok]",
        TimelineKind.Failed => "[x] ",
        TimelineKind.Fallback or TimelineKind.Warning => "[!] ",
        TimelineKind.Input => "[?] ",
        TimelineKind.Approval => "[?] ",
        TimelineKind.Start => "[>] ",
        _ => "    ",
    };

    private static string Short(string text) { var line = text.ReplaceLineEndings(" "); return line.Length > 160 ? line[..157] + "..." : line; }

    private static async Task<int> InteractiveAsync(string[] args)
    {
        var core = Core();
        Console.WriteLine($"T-Rex {TrexInfo.Version} terminal mode. Type a request and press Enter. Commands: :project <folder>, :agents, :quit");
        while (true)
        {
            var project = core.Settings.LastProject.Length > 0 ? Path.GetFileName(core.Settings.LastProject.TrimEnd('/', '\\')) : "(no project)";
            Console.Write($"{project}> ");
            var line = Console.ReadLine();
            if (line is null || line.Trim() is ":quit" or ":q" or "exit") return 0;
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith(":project", StringComparison.Ordinal)) { Project(line.Split(' ', 2).Skip(1).ToArray()); continue; }
            if (line == ":agents") { await AgentsAsync(); continue; }
            if (line.StartsWith(':')) { Console.WriteLine("Commands: :project <folder>, :agents, :quit"); continue; }
            await ExecuteAsync(line, null, null, null, yes: false);
        }
    }

    // ----------------------------------------------------- inspection

    private static async Task<DiscoveryResult> ScanAsync()
    {
        var core = Core();
        Console.Error.WriteLine("Scanning (known locations only; agents get a short version check)...");
        return await core.Discovery.FullScanAsync(null, CancellationToken.None);
    }

    private static async Task<int> AgentsAsync()
    {
        var scan = await ScanAsync();
        var core = Core();
        foreach (var group in scan.Items.GroupBy(item => item.Kind switch { DiscoveredKind.Agent or DiscoveredKind.LocalRuntime => "Agents", DiscoveredKind.Ide => "Editors", _ => "Tools and integrations" }))
        {
            Console.WriteLine(group.Key);
            foreach (var item in group.OrderByDescending(item => item.HasAdapter))
            {
                if (item.HasAdapter && core.Registry.Get(item.Id) is { } adapter)
                {
                    // Sign-in checks that could open a browser (Antigravity) are skipped here.
                    var auth = item.Status is AgentStatus.Supported or AgentStatus.Available && adapter.PassiveAuthCheck
                        ? await adapter.CheckAuthAsync(core.Registry.DetectionForRun(adapter.Id), CancellationToken.None) : null;
                    var readiness = AgentReadinessText.From(item.Status, auth);
                    var action = readiness switch
                    {
                        AgentReadiness.NotInstalled => adapter.Setup.CanInstall ? $"install: npm install -g {adapter.Setup.NpmPackage}" : "install: " + adapter.Setup.OfficialUrl,
                        AgentReadiness.InstalledAuthRequired when adapter.Setup.CanSignIn => "sign in: " + adapter.Setup.LoginInstructions,
                        AgentReadiness.InstalledUnverified when auth is { State: AuthState.SignedIn, Confirmed: false } => "sign-in found; confirmed after the first successful request",
                        _ => Short(auth?.Identity is { Length: > 0 } who ? who : item.Detail),
                    };
                    Console.WriteLine($"  {item.Name,-24} {AgentReadinessText.Code(readiness),-24} {item.Version,-14} {action}");
                }
                else Console.WriteLine($"  {item.Name,-24} {AgentStatusText.Code(item.Status),-24} {item.Version,-14} {Short(item.Detail)}");
            }
        }
        return 0;
    }

    /// <summary>trex models [agent] [--refresh]: the models each agent reports (no model quota used).</summary>
    private static async Task<int> ModelsAsync(string[] args)
    {
        var core = Core();
        var refresh = args.Contains("--refresh");
        var wanted = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
        IReadOnlyList<IAgentAdapter> adapters = wanted is null ? core.Registry.Adapters : core.Registry.Get(wanted) is { } one ? [one] : [];
        if (adapters.Count == 0) { Console.Error.WriteLine($"Unknown agent '{wanted}'. Agents: {string.Join(", ", core.Registry.Adapters.Select(adapter => adapter.Id))}"); return 2; }
        foreach (var adapter in adapters)
        {
            // Antigravity's list needs a signed-in account; ask only when it is named or refreshed explicitly.
            if (!adapter.PassiveAuthCheck && wanted is null && !refresh && core.Models.Cached(adapter.Id) is null) { Console.WriteLine($"{adapter.Name}: run 'trex models {adapter.Id}' to load its models."); continue; }
            var discovery = await core.Models.RefreshAsync(adapter.Id, refresh, CancellationToken.None, maxAge: wanted is null ? null : ModelCatalog.OpenAge);
            var options = core.Settings.AgentOptions.GetValueOrDefault(adapter.Id);
            var selected = options?.Model is { Length: > 0 } model ? model : "Auto";
            Console.WriteLine($"{adapter.Name} ({discovery.Status.ToString().ToUpperInvariant()}{(discovery.Source.Length > 0 ? ", from " + discovery.Source : "")}) - selected: {selected}");
            if (discovery.Message.Length > 0) Console.WriteLine("  " + discovery.Message);
            if (discovery.Notice.Length > 0) Console.WriteLine("  " + discovery.Notice);
            foreach (var info in discovery.Models)
                Console.WriteLine($"{(info.IsNew ? "*" : " ")} {info.Id,-34} {info.DisplayName,-34} {(info.Location == PrivacyKind.Local ? "local" : "cloud"),-6} {(info.ContextWindow is { } context ? context + " tokens" : "")}");
            if (discovery.Models.Any(info => info.IsNew)) Console.WriteLine("  * new in the last few days");
        }
        return 0;
    }

    /// <summary>
    /// Checks everything Spino needs to control the computer, step by step, and saves the report beside T-Rex's other files.
    /// --relay names the program agents are started with to reach Spino's tools (the T-Rex app itself); without it, this program.
    /// </summary>
    private static async Task<int> SpinoCheckAsync(string[] args)
    {
        var core = Core();
        var relay = args.Length >= 2 && args[0] == "--relay" ? args[1] : null;
        var report = new StringWriter();
        var both = new TeeWriter(Console.Out, report);
        var ok = await Trex.Core.Spino.SpinoDoctor.RunAsync(core, both, relay, default);
        var file = Path.Combine(core.Platform.Paths.DataRoot, "spino-check.txt");
        try { File.WriteAllText(file, report.ToString()); Console.WriteLine("Saved: " + file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("Couldn't save the report: " + ex.Message); }
        return ok ? 0 : 1;
    }

    private sealed class TeeWriter(TextWriter first, TextWriter second) : TextWriter
    {
        public override Encoding Encoding => first.Encoding;
        public override void Write(char value) { first.Write(value); second.Write(value); }
        public override void Write(string? value) { first.Write(value); second.Write(value); }
        public override void WriteLine(string? value) { first.WriteLine(value); second.WriteLine(value); }
        public override void Flush() { first.Flush(); second.Flush(); }
    }

    private static async Task<int> DoctorAsync()
    {
        var core = Core();
        var scan = await ScanAsync();
        Console.WriteLine(core.DiagnosticsReport(scan));
        var ready = scan.Items.Count(item => item.HasAdapter && item.Status == AgentStatus.Supported);
        Console.WriteLine(ready > 0 ? $"OK: {ready} agent(s) ready." : "PROBLEM: no agent is ready. Install and sign in to Codex, Antigravity, Claude Code, Gemini CLI or start Ollama.");
        return ready > 0 ? 0 : 1;
    }

    private static int Project(string[] args)
    {
        var core = Core();
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
            return Print(core.Settings.LastProject.Length > 0 ? core.Settings.LastProject : "No project selected. Use: trex project <folder>");
        var path = Path.GetFullPath(args[0].Trim('"'));
        if (!Directory.Exists(path)) { Console.Error.WriteLine($"Folder not found: {path}"); return 1; }
        var profile = core.SettingsStore.LoadProject(path);
        profile.LastOpened = DateTimeOffset.UtcNow;
        core.SettingsStore.SaveProject(profile);
        core.SettingsStore.AddRecentProject(core.Settings, path);
        core.SaveSettings(core.Settings);
        var state = core.SettingsStore.LoadState();
        state.Project = path;
        core.SettingsStore.SaveState(state);
        return Print($"Project: {path}");
    }

    private static int Sessions(string[] args)
    {
        var core = Core();
        var action = args.FirstOrDefault()?.ToLowerInvariant() ?? "list";
        switch (action)
        {
            case "list":
                foreach (var session in core.Sessions.List().Take(50))
                    Console.WriteLine($"{session.Id}  {SessionStatusText.Code(session.Status),-22} {session.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {Short(session.Title)}");
                return 0;
            case "show" when args.Length > 1:
                var shown = core.Sessions.Load(args[1]);
                if (shown is null) { Console.Error.WriteLine("Session not found."); return 1; }
                Console.WriteLine(SessionStore.ExportMarkdown(shown));
                // A saved session that still has safe work left says so here, with the command to type. The window shows a button for the
                // same state; a terminal that printed nothing would leave the person to guess that the command exists.
                if (RequestEngine.CanContinue(shown)) Console.WriteLine($"\nNext: Continue unfinished work - run: trex sessions continue {shown.Id}");
                return 0;
            case "search" when args.Length > 1:
                foreach (var hit in core.Sessions.Search(string.Join(' ', args.Skip(1))))
                    Console.WriteLine($"{hit.SessionId}  {hit.Where}: {hit.Snippet}");
                return 0;
            case "export" when args.Length > 2:
                var exported = core.Sessions.Load(args[1]);
                if (exported is null) { Console.Error.WriteLine("Session not found."); return 1; }
                File.WriteAllText(args[2], SessionStore.ExportMarkdown(exported), new UTF8Encoding(false));
                return Print($"Exported to {args[2]}");
            case "delete" when args.Length > 1:
                return core.Sessions.Delete(args[1]) ? Print("Deleted.") : Print("Session not found.");
            case "continue" when args.Length > 1:
                return ContinueSessionAsync(args[1]).GetAwaiter().GetResult();
            default:
                Console.Error.WriteLine("Usage: trex sessions [list|show <id>|search <text>|export <id> <file>|continue <id>|delete <id>]");
                return 2;
        }
    }

    /// <summary>
    /// Picks up a saved request that still has work left, the same way the desktop's "Continue unfinished work" does. The decision is the
    /// engine's (RequestEngine.CanContinue), so the terminal cannot offer a continue the window would refuse, or the other way round.
    /// </summary>
    private static async Task<int> ContinueSessionAsync(string id)
    {
        var core = Core();
        if (core.Sessions.Load(id) is not { } session) { Console.Error.WriteLine("Session not found."); return 1; }
        if (!RequestEngine.CanContinue(session))
        {
            Console.Error.WriteLine($"trex sessions continue: this session has nothing safe to continue ({SessionStatusText.Code(session.Status)}).");
            if (RequestEngine.RequiresWriteInspection(session))
                Console.Error.WriteLine("Files were changed by a run nobody has inspected. Look at them first; continuing would write over work no one has read.");
            Console.Error.WriteLine($"Nothing was started. See what it needs: trex sessions show {id}");
            return 2;
        }
        Console.WriteLine($"Continuing {id} ({SessionStatusText.Code(session.Status)}). Finished work is not replayed; tasks that never ran are picked up.");
        return await ExecuteAsync(session.Request, null, null, null, yes: false, Trex.Core.Orchestration.ChatMode.Build, null, resumeSession: session);
    }

    private static async Task<int> SkillsAsync(string[] args)
    {
        var core = Core();
        var action = args.FirstOrDefault()?.ToLowerInvariant() ?? "list";
        switch (action)
        {
            case "list":
                var installed = core.Skills.Installed();
                if (installed.Count == 0) return Print("No skills installed. See 'trex skills catalog'.");
                foreach (var skill in installed)
                    Console.WriteLine($"{skill.Id,-30} {(skill.Enabled ? "on " : "off")} {skill.Manifest.Version,-10} {SkillText.Trust(skill.Manifest.Trust)} {skill.DisabledReason}");
                return 0;
            case "catalog":
                foreach (var skill in core.Skills.Catalog().Skills)
                    Console.WriteLine($"{skill.Id,-30} {(skill.Recommended ? "*" : " ")} {skill.Name} - {skill.Author} ({skill.License})");
                return Print("* = recommended. Install with: trex skills install <id>");
            case "install" when args.Length > 1:
            case "update":
                // The app shows a skill's permissions and trust and asks before a skill is enabled. A terminal cannot show that review, so the command
                // refuses instead of installing or updating something the user never saw.
                Console.Error.WriteLine("Installing and updating skills happens in the T-Rex app, where you see a skill's permissions and trust before it is enabled."
                    + " The terminal cannot show that review, so nothing was installed or updated.");
                return 1;
            case "remove" when args.Length > 1: core.Skills.Remove(args[1]); return Print("Removed.");
            case "enable" when args.Length > 1: core.Skills.SetEnabled(args[1], true); return Print("Enabled.");
            case "disable" when args.Length > 1: core.Skills.SetEnabled(args[1], false); return Print("Disabled.");
            default:
                Console.Error.WriteLine("Usage: trex skills [list|catalog|remove <id>|enable <id>|disable <id>]");
                return 2;
        }
    }

    // ------------------------------------------------------ maintenance

    private static async Task<int> UpdateAsync(string[] args)
    {
        var core = Core();
        var info = await core.Updates.CheckAsync(CancellationToken.None);
        Console.WriteLine(info.Message);
        if (!info.Available || args.Contains("--check")) return 0;
        Console.Write($"Download and install T-Rex {info.LatestVersion}? [y/N] ");
        if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes")) return 0;
        var downloaded = await core.Updates.DownloadAsync(info, null, CancellationToken.None);
        Console.WriteLine("Signature and checksum verified.");
        try
        {
            var launch = core.Updates.StartInstaller(downloaded);
            return Print($"The installer is running. T-Rex {downloaded.Version} starts when it finishes. Log: {launch.LogPath}");
        }
        catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static int Repair()
    {
        foreach (var action in Core().Repair()) Console.WriteLine($"[{action.Status,-6}] {action.Area}: {action.Detail}");
        return 0;
    }

    private static int SettingsCommand(string[] args)
    {
        var core = Core();
        if (args.Length == 2 && args[0] == "export")
        {
            core.SettingsStore.ExportTo(args[1], includeProjects: true, core.Skills.Installed().Select(skill => skill.Id));
            return Print($"Exported to {args[1]} (no secrets included).");
        }
        if (args.Length >= 2 && args[0] == "import")
        {
            // Nothing is applied until the changes are named and the user says yes: an import replaces permission and grant settings too.
            var preview = core.SettingsStore.PreviewImport(args[1], includeProjects: true);
            if (preview.Changes.Count == 0) return Print("Nothing would change, so nothing was imported.");
            Console.WriteLine("This import changes:");
            foreach (var change in preview.Changes) Console.WriteLine("  " + change);
            var confirmed = args.Contains("--confirm");
            if (!confirmed)
            {
                if (Console.IsInputRedirected)
                {
                    Console.Error.WriteLine("Nothing was imported. Re-run with --confirm after reading the changes above. --yes does not answer this one: "
                        + "an import replaces permission and grant settings.");
                    return 1;
                }
                Console.Write("Apply these settings? [y/N] ");
                confirmed = Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
            }
            if (!confirmed) return Print("Nothing was imported.");
            var skills = core.SettingsStore.ApplyImport(preview);
            Console.WriteLine("Imported. Your previous settings were backed up first.");
            if (skills.Count > 0) Console.WriteLine("Skills listed in the export: " + string.Join(", ", skills) + " (install them in the app).");
            return 0;
        }
        Console.Error.WriteLine("Usage: trex settings export <file> | import <file> [--confirm]");
        return 2;
    }

    private static int Backup()
    {
        var folder = Core().SettingsStore.Backup("manual");
        return folder is null ? Print("Backup failed; see 'trex doctor'.") : Print($"Backup saved to {folder}");
    }

    private static int Uninstall(string[] args)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "install", OperatingSystem.IsWindows() ? "trex-install.ps1" : "trex-install.sh");
        if (!File.Exists(script)) { Console.Error.WriteLine("This copy of T-Rex was not installed by the T-Rex installer (running from source?). Delete its folder to remove it."); return 1; }
        if (!args.Contains("--yes"))
        {
            Console.Write("Remove T-Rex from this computer? Agents, projects and (unless you add --purge) your T-Rex data stay. [y/N] ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes")) return 0;
        }
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Uninstall" } }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { script, "--uninstall" } };
        if (args.Contains("--purge")) psi.ArgumentList.Add(OperatingSystem.IsWindows() ? "-Purge" : "--purge");
        psi.UseShellExecute = false;
        using var process = Process.Start(psi);
        return 0;
    }
}
