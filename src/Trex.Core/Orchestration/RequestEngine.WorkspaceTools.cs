using System.Security.Cryptography;
using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Memory;
using Trex.Core.Projects;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    // An Auto team is a keyword suggestion (item 76), so only a hand-picked team nominates required programs; the request's own words still do.
    private bool NeedsBlender => Intent.Kind == RequestKind.Build && ProductionTools.RequiredFor(_options.AutoTeams is null ? _options.Department : null, _options.Request)
        .Any(tool => tool.Id == "blender");
    private bool BlenderWorkspaceRoute => NeedsBlender && _leader.Adapter is AntigravityAdapter
        && AntigravityAdapter.CommandAutoUnsupportedOnWindows;
    private bool WorkspaceMcpRequested => _options.ContinueWorkspaceMcp || ExplicitWorkspaceMcp(_options.Request) || BlenderWorkspaceRoute;

    internal static bool ExplicitWorkspaceMcp(string request) => request.Contains("T-Rex workspace MCP", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A refusal with two audiences: the agent gets a stable code and the next step it can take, and the person reading the activity
    /// detail gets a sentence about the work. One place builds both, so a change cannot leave one of them saying the old thing.
    /// </summary>
    private sealed class WorkspaceRefusal(string code, string next, string person)
        : UnauthorizedAccessException(code + ": " + next)
    {
        public string Person { get; } = person;
    }

    private async Task<string> BlenderWorkspaceProblemAsync(CancellationToken cancellationToken)
    {
        if (!_options.Permissions.ReadFiles) return "T-Rex file reads are disabled.";
        if (!_options.Permissions.McpTools) return "T-Rex MCP tools are disabled.";
        if (!MayWriteProject()) return "T-Rex may not write files in this project.";
        if (!_options.AllowCommands) return "T-Rex local command execution is disabled for Blender.";
        var binding = WorkspaceMcpTransport.CheckAntigravityBinding(_options.Project);
        if (binding == AntigravityWorkspaceBinding.StaleRelay)
        {
            // A failed repair is not fatal here: the next Antigravity start reports the binding problem itself.
            try { await WorkspaceMcpTransport.ConfigureAntigravityAsync(_options.Project, cancellationToken, true).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log?.Error("antigravity_binding_repair_failed", ex); }
        }
        return "";
    }

    /// <summary>Guidance only: it never states a limit the agent does not have.</summary>
    internal const string WorkspaceMcpGuidance = " T-Rex workspace MCP (trex_workspace) is connected in addition to your own tools. " +
        "For a Blender artifact, write a script that builds the scene and explicitly calls bpy.ops.wm.save_as_mainfile(filepath=...) for the declared .blend path, then call execute_blender with both paths: " +
        "its result is what verifies the artifact. Never claim a tool ran without its result.";

    private async Task<AgentRunResult> RunWorkspaceMcpAsync(TeamMember member, AgentDetection detection,
        AgentInvocation invocation, string taskId, bool allowWrites, CancellationToken token)
    {
        if (!CanRead() || !member.CanReadFiles || _options.Projectless)
            return ModelSelection.ConfigurationError("T-Rex workspace MCP requires an open workspace, project read access and MCP permission.");
        if (!CapabilityRouting.CanConnectWorkspaceMcp(member.Adapter))
            return ModelSelection.ConfigurationError("This agent cannot use T-Rex's own file tools. Choose Codex, or set up Antigravity's connection.");

        var root = Path.GetFullPath(_options.Project);
        MemorySelectedFiles.DemandRegular(root);
        var task = Tasks().FirstOrDefault(item => item.Id == taskId);
        var canWrite = allowWrites && task is { NeedsWrite: true } && MayWriteProject();
        var canRun = await VerifiedProgramAsync("blender", ".blend").ConfigureAwait(false) is not null;
        var ffmpeg = await VerifiedProgramAsync("ffmpeg", ".flac").ConfigureAwait(false);
        var scriptRuntimes = await ScriptRuntimesAsync().ConfigureAwait(false);
        var filePath = new { type = "string", description = "Relative path inside the active workspace" };
        var text = new { type = "string" };
        var expected = new { type = "string", description = "SHA-256 returned by inspect_file or read_text" };
        var tools = new List<object>
        {
            Tool("list_entries", "List immediate project entries. Use . for the workspace root.", new { path = filePath }, "path"),
            Tool("inspect_file", "Check existence, type, size, last write time and SHA-256 for regular files up to 32 MiB.", new { path = filePath }, "path"),
            Tool("read_text", "Read a UTF-8 project file of at most 16 KiB.", new { path = filePath }, "path"),
            Tool("read_chunk", "Read up to 32768 bytes at a byte offset. Returns Base64, next offset, total length, and a version for subsequent reads.",
                new { path = filePath, offset = new { type = "integer", minimum = 0 }, count = new { type = "integer", minimum = 1, maximum = WorkspaceMcpFiles.MaxChunk }, expected_version = text },
                "path", "offset", "count"),
            Tool("hash_file", "Stream SHA-256 within the workspace I/O budget.", new { path = filePath }, "path"),
            Tool("search_files", "Find project files by name or bounded UTF-8 content. Use . for the workspace root.",
                new { path = filePath, query = text, contents = new { type = "boolean" } }, "path", "query", "contents"),
        };
        if (canWrite)
        {
            tools.Add(Tool("create_text", "Atomically create a new UTF-8 task output. Existing files are preserved.",
                new { path = filePath, content = text }, "path", "content"));
            var edit = new { type = "object", properties = new { old_text = text, new_text = text }, required = new[] { "old_text", "new_text" }, additionalProperties = false };
            tools.Add(Tool("patch_text", "Apply ordered, exact text edits to one task-declared file. Refuse a stale SHA-256 or an ambiguous edit.",
                new { path = filePath, expected_sha256 = expected, edits = new { type = "array", items = edit, minItems = 1, maxItems = 20 } },
                "path", "expected_sha256", "edits"));
            tools.Add(Tool("copy_file", "Copy a versioned regular file into a new task-declared path. Existing files are preserved.",
                new { path = filePath, destination = filePath, expected_sha256 = expected }, "path", "destination", "expected_sha256"));
            tools.Add(Tool("move_file", "Rename or move a versioned regular file. Declare both paths in the task. Existing destinations are preserved.",
                new { path = filePath, destination = filePath, expected_sha256 = expected }, "path", "destination", "expected_sha256"));
            tools.Add(Tool("create_directory", "Create a single directory for a declared output. Parent directory must already exist.",
                new { path = filePath }, "path"));
            if (_options.Permissions.DestructiveActions)
                tools.Add(Tool("quarantine_file", "After explicit approval, move one versioned task file to the workspace recovery folder.",
                    new { path = filePath, expected_sha256 = expected }, "path", "expected_sha256"));
        }
        if (canRun) tools.Add(Tool("execute_blender", "Request approval to run an existing project Python script in Blender. The script must call bpy.ops.wm.save_as_mainfile(filepath=...) for the declared .blend output. This tool verifies the saved file.",
            new { script = filePath, output = filePath }, "script", "output"));
        if (ffmpeg is not null) tools.Add(Tool("convert_audio", "Convert a local WAV file to a new task-declared FLAC file with installed FFmpeg.",
            new { input = filePath, output = filePath }, "input", "output"));
        if (scriptRuntimes.Count > 0)
            tools.Add(Tool("run_script", "Request approval for one reviewed project script, exact SHA-256, literal arguments, and explicit working directory. The approved process runs with the current OS identity.",
                new { runtime = new { type = "string", @enum = scriptRuntimes.Keys }, path = filePath, cwd = filePath,
                    expected_sha256 = expected, arguments = new { type = "array", items = text, maxItems = 16 } },
                "runtime", "path", "cwd", "expected_sha256", "arguments"));
        var used = false;
        var effects = false;
        var ranScript = false;
        var verifiedBlender = false;
        string? nativeMcpDenial = null;
        await using var transport = new WorkspaceMcpTransport(tools, CallAsync, token);
        if (member.Adapter is AntigravityAdapter && !transport.HasAntigravityBinding(root))
            return ModelSelection.ConfigurationError("Antigravity requires the T-Rex workspace custom agent and stdio MCP configuration. Configure them with Antigravity's native permission rules, or select Codex.");
        var workspaceInvocation = invocation with
        {
            // The workspace MCP is an extra: the agent keeps its own file tools, shell, network, skills, attachments and memory.
            McpServers = [.. invocation.McpServers, transport.Spec], WorkspaceMcpOnly = true,
            NativeConversationId = null,
            OnActivity = activity =>
            {
                if (member.Adapter is AntigravityAdapter && activity.EventKind == RuntimeEventKind.McpCall
                    && activity.ExecutionPrevented && !string.IsNullOrWhiteSpace(activity.Detail))
                    nativeMcpDenial = activity.Detail.Trim();
                invocation.OnActivity?.Invoke(activity);
            },
            Prompt = invocation.Prompt + WorkspaceMcpGuidance,
        };
        // Through the capability gateway like every other route: connected servers get the same exact-call approval and ValidateMcpCall
        // checks, and only T-Rex's own workspace server is always handed to the agent natively.
        var result = _options.McpProbe is { } probe
            ? await new AgentCapabilityGateway(probe, _options.ComputerControl).RunAsync(member.Adapter, detection, workspaceInvocation, token, hostedServer: transport.Spec).ConfigureAwait(false)
            : await member.Adapter.RunAsync(detection, workspaceInvocation, token).ConfigureAwait(false);
        await transport.DisposeAsync().ConfigureAwait(false);
        // The agent may also write with its own tools, so only a declared .blend output still needs the MCP's verified Blender run.
        var missingWrite = task is not null && canWrite && canRun
            && task.AffectedFiles.Any(path => Path.GetExtension(path).Equals(".blend", StringComparison.OrdinalIgnoreCase)) && !verifiedBlender;
        if (result.Success && missingWrite)
            result = result with { Outcome = RunOutcome.Failed, Reason = "The agent did not finish the file step through T-Rex's tools. Check its tool permissions and the tool history in Activity.", FallbackEligible = false };
        if (result.Outcome == RunOutcome.Failed && nativeMcpDenial is not null)
            result = result with
            {
                Failure = new(AgentAvailabilityState.PermissionBlocked, "native_mcp_permission_denied"),
                Reason = "Antigravity denied a workspace MCP tool. " + nativeMcpDenial[..Math.Min(nativeMcpDenial.Length, 500)],
                FallbackEligible = false,
            };
        if (used)
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "File tools checked for this call")
            { Source = RuntimeEventSource.Trex, NativeType = "workspace_mcp_verified", State = "Completed" });
        return result with { SideEffectsPossible = result.SideEffectsPossible || effects };

        async Task<object?> CallAsync(string name, JsonElement args, CancellationToken ct)
        {
            var id = Guid.NewGuid().ToString("N");
            var target = "";
            var state = "Denied";
            var failure = "";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var eventKind = name is "list_entries" or "inspect_file" or "read_text" or "search_files" or "read_chunk" or "hash_file"
                ? RuntimeEventKind.FileRead : RuntimeEventKind.McpCall;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!CanRead()) throw new UnauthorizedAccessException("Workspace read permission is unavailable.");
                target = Resolve(name is "execute_blender" or "convert_audio" ? "output" : "path", name is "list_entries" or "search_files");
                state = "Failed";
                invocation.OnActivity?.Invoke(Activity(ActivityKind.ToolStarted, "Running"));
                object value = name switch
                {
                    "list_entries" => Directory.EnumerateFileSystemEntries(target).Where(Visible)
                        .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0).Take(100)
                        .Select(path => new { name = Path.GetFileName(path), directory = Directory.Exists(path) }).ToArray(),
                    "inspect_file" => await WorkspaceMcpFiles.InspectAsync(target, ct).ConfigureAwait(false),
                    "read_text" => await WorkspaceMcpFiles.ReadAsync(target, ct).ConfigureAwait(false),
                    "read_chunk" => await WorkspaceMcpFiles.ReadChunkAsync(target, args.GetProperty("offset").GetInt64(), args.GetProperty("count").GetInt32(),
                        args.TryGetProperty("expected_version", out var version) ? version.GetString() : null, ct).ConfigureAwait(false),
                    "hash_file" => new { sha256 = await WorkspaceMcpFiles.HashAsync(target, ct, _options.WorkspaceIoLimitBytes,
                        bytes => TransferProgress(name, target, bytes)).ConfigureAwait(false) },
                    "search_files" => await WorkspaceMcpFiles.SearchAsync(root, target, args.GetProperty("query").GetString() ?? "",
                        args.GetProperty("contents").GetBoolean(), Visible, ct).ConfigureAwait(false),
                    "create_text" or "patch_text" or "copy_file" or "move_file" or "create_directory" or "quarantine_file" when canWrite
                        => await MutateAsync(name, target, args, Resolve, ct).ConfigureAwait(false),
                    "execute_blender" when canRun => await ExecuteAsync(Resolve("script"), target, ct).ConfigureAwait(false),
                    "convert_audio" when ffmpeg is not null => await ConvertAudioAsync(Resolve("input"), target, ct).ConfigureAwait(false),
                    "run_script" when scriptRuntimes.Count > 0 => await RunScriptAsync(args, target, Resolve("cwd", true), ct).ConfigureAwait(false),
                    _ => throw new WorkspaceRefusal("tool_out_of_scope", "use a tool this request allows, or ask for this one to be added.",
                        "This tool is not part of what this request may use."),
                };
                used = true;
                state = "Completed";
                return value;
            }
            catch (UnauthorizedAccessException ex) { state = "Denied"; failure = ex is WorkspaceRefusal refusal ? refusal.Person : ex.Message; throw; }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
            { failure = Runtime.Redactor.Redact(ex.Message); throw; }
            finally { invocation.OnActivity?.Invoke(Activity(ActivityKind.ToolFinished, state)); }

            AgentActivity Activity(ActivityKind kind, string status) => new(kind, "T-Rex workspace MCP · " + name)
            {
                Id = id, NativeType = name, Path = target, State = status, Source = RuntimeEventSource.Trex, EventKind = eventKind,
                Seconds = kind == ActivityKind.ToolFinished ? clock.Elapsed.TotalSeconds : null,
                Detail = failure.Length == 0 ? "Scope: active workspace and declared task outputs." : failure,
            };
            string Resolve(string field, bool directory = false)
                => ResolveWorkspaceMcpPath(root, args.GetProperty(field).GetString() ?? "", directory,
                    // Quarantined files can be listed, read and copied back out; nothing else may write into the recovery folder.
                    recovery: field == "path" && name is "list_entries" or "inspect_file" or "read_text" or "read_chunk" or "hash_file" or "copy_file");
        }

        bool CanRead() => _options.Permissions.McpTools && _options.Permissions.ReadFiles && _options.CanUseWorkspaceMcp?.Invoke() != false;
        bool CanExecute() => AllowsTaskCommands(task) && _options.Permissions.RunCommands && _options.CanRunWorkspaceCommands?.Invoke() != false;
        void TransferProgress(string name, string path, long bytes) =>
            invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, $"{name} · {bytes / (1024 * 1024)} MiB")
            { Path = path, NativeType = name, Source = RuntimeEventSource.Trex, State = "Running" });

        async Task<Dictionary<string, string>> ScriptRuntimesAsync()
        {
            if (!canWrite || !CanExecute() || !_options.Request.Contains("run_script", StringComparison.OrdinalIgnoreCase)
                || _options.WorkspacePlatform is not { } platform || _options.ProductionRunner is not { } runner)
                return [];
            var candidates = new[] { "powershell", "node", "python" };
            var checks = await Task.WhenAll(candidates.Select(async name =>
            {
                var path = WorkspaceMcpScripts.Find(platform, name);
                if (path is null || ProjectScanner.IsInside(root, path)) return (name, path: (string?)null);
                var probe = await runner.RunAsync(new Runtime.ProcessRequest
                {
                    FileName = path, WorkingDirectory = root, Environment = WorkspaceMcpScripts.EnvironmentFor(platform),
                    Arguments = name == "powershell" ? ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "$PSVersionTable.PSVersion.ToString()"] : ["--version"],
                    Timeout = TimeSpan.FromSeconds(5), MaxCaptureChars = 1024, Label = "Verify workspace script runtime",
                }, token).ConfigureAwait(false);
                return (name, path: probe.Succeeded && probe.Stdout.Any(char.IsDigit) ? path : null);
            })).ConfigureAwait(false);
            return checks.Where(check => check.path is not null).ToDictionary(check => check.name, check => check.path!, StringComparer.Ordinal);
        }

        async Task<object> RunScriptAsync(JsonElement args, string script, string cwd, CancellationToken ct)
        {
            var runtime = args.GetProperty("runtime").GetString() ?? "";
            if (ranScript || !CanRead() || !MayWriteProject() || !CanExecute() || !Directory.Exists(cwd)
                || !scriptRuntimes.TryGetValue(runtime, out var executable))
                throw new WorkspaceRefusal("script_not_allowed", "run the work without a script, or start a new request for it.",
                    "This task may not run a script, or it already ran its one script.");
            var input = args.GetProperty("arguments");
            if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() > 16) throw new ArgumentException("Supply at most 16 arguments.");
            var literalArgs = input.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
            if (literalArgs.Any(argument => argument.Length > 512 || argument.Contains('\0')))
                throw new ArgumentException("Arguments must contain at most 512 characters and no nulls.");
            var arguments = WorkspaceMcpScripts.Arguments(runtime, script, literalArgs);
            using var reviewed = File.OpenRead(script);
            if (reviewed.Length > 1024 * 1024) throw new IOException("Reviewable scripts must be at most 1 MiB.");
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(reviewed, ct).ConfigureAwait(false));
            if (!sha.Equals(args.GetProperty("expected_sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("version_conflict: inspect the current script before requesting approval.");
            var request = ScriptApproval(executable, script, sha, cwd, literalArgs, arguments, member.Name, member.Id, taskId);
            var approvalClock = System.Diagnostics.Stopwatch.StartNew();
            Emit(new() { Kind = RuntimeEventKind.ApprovalRequired, NativeId = request.DecisionId, NativeType = "workspace_mcp_script_approval",
                TaskId = taskId, Agent = member.Name, Title = request.Title, Path = script, State = "Waiting", Detail = request.Detail });
            ApprovalDecision? decision = null;
            try { decision = await AwaitInvocationApprovalAsync(request, ct).ConfigureAwait(false); }
            finally
            {
                Emit(new() { Kind = RuntimeEventKind.ApprovalUsed, NativeId = request.DecisionId, NativeType = "workspace_mcp_script_approval",
                    TaskId = taskId, Agent = member.Name, Title = request.Title, Path = script, Seconds = approvalClock.Elapsed.TotalSeconds,
                    State = decision is { } answer ? (ApprovalCoordinator.Allows(answer) ? "Allowed" : "Denied") : "Unresolved" });
            }
            if (decision is not { } granted || !ApprovalCoordinator.Allows(granted) || !CanRead() || !MayWriteProject() || !CanExecute())
                throw new UnauthorizedAccessException("Script was denied or its scope was revoked.");
            _ = ResolveWorkspaceMcpPath(root, Path.GetRelativePath(root, script));
            _ = ResolveWorkspaceMcpPath(root, Path.GetRelativePath(root, cwd), true);
            if (WorkspaceMcpScripts.Find(_options.WorkspacePlatform!, runtime) != executable
                || !sha.Equals(await WorkspaceMcpFiles.HashAsync(script, ct, 1024 * 1024).ConfigureAwait(false), StringComparison.Ordinal))
                throw new IOException("The executable or approved script changed before launch.");
            ranScript = true;
            var callId = Guid.NewGuid().ToString("N");
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var lines = 0;
            var result = await _options.ProductionRunner!.RunAsync(new Runtime.ProcessRequest
            {
                FileName = executable, Arguments = arguments, WorkingDirectory = cwd,
                Environment = WorkspaceMcpScripts.EnvironmentFor(_options.WorkspacePlatform!),
                HideCommandArguments = true, Label = "Workspace MCP script", MaxCaptureChars = 8192,
                Timeout = _options.ToolTimeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(120)
                    : TimeSpan.FromSeconds(Math.Min(120, _options.ToolTimeout.TotalSeconds)),
                OnStarted = _ =>
                {
                    effects = true;
                    Emit(new() { Kind = RuntimeEventKind.CommandStarted, NativeId = callId, Agent = member.Name, TaskId = taskId,
                        Title = runtime + " · " + Path.GetFileName(script), Path = script, WorkingDirectory = cwd });
                },
                OnStdoutLine = line => Output(line, false), OnStderrLine = line => Output(line, true),
            }, ct).ConfigureAwait(false);
            var exitCode = result.Outcome is Runtime.ProcessOutcome.Ok or Runtime.ProcessOutcome.ExitNonZero
                ? result.ExitCode : null;
            Emit(new() { Kind = RuntimeEventKind.CommandCompleted, NativeId = callId, Agent = member.Name, TaskId = taskId,
                Title = "Workspace script finished", State = result.Outcome.ToString(), ExitCode = exitCode,
                Path = script, WorkingDirectory = cwd, Seconds = result.Duration.TotalSeconds, Detail = result.ErrorMessage });
            return new { launched = result.Pid > 0, succeeded = result.Succeeded, outcome = result.Outcome.ToString(),
                exitCode, stdout = Runtime.Redactor.Redact(result.Stdout), stderr = Runtime.Redactor.Redact(result.Stderr),
                error = Runtime.Redactor.Redact(result.ErrorMessage) };

            void Output(string line, bool stderr)
            {
                var index = Interlocked.Increment(ref lines);
                if (index > 80) return;
                var safe = Runtime.Redactor.Redact(Truncate(line, 500));
                Emit(new() { Kind = RuntimeEventKind.CommandOutput, NativeId = callId, Agent = member.Name, TaskId = taskId,
                    Title = stderr ? "Workspace script stderr" : "Workspace script stdout",
                    Seconds = index == 1 ? timer.Elapsed.TotalSeconds : null, Stdout = stderr ? null : safe, Stderr = stderr ? safe : null });
            }
        }

        async Task<string?> VerifiedProgramAsync(string id, string extension)
        {
            if (!canWrite || !CanExecute() || _options.ProductionRegistry is not { } registry || _options.ProductionRunner is null
                || !task!.AffectedFiles.Any(path => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))) return null;
            var access = registry.Resolve(ProductionTools.FindDefinition(id)!, _options.ProductionProfile,
                _options.Permissions, _options.Members, _options.ProductionSafeMode, _options.AllowCommands, FullAccessGranted);
            return access.Authorized && access.Compatible && await registry.ProbeAsync(access.Installation, token).ConfigureAwait(false)
                ? access.Installation.Executable : null;
        }

        async Task<object> ConvertAudioAsync(string input, string output, CancellationToken ct)
        {
            DemandOutput(output);
            if (!CanExecute() || !Path.GetExtension(input).Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || !Path.GetExtension(output).Equals(".flac", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Conversion requires current command access, a WAV input and a declared FLAC output.");
            var authorizedProgram = await VerifiedProgramAsync("ffmpeg", ".flac").ConfigureAwait(false);
            if (authorizedProgram != ffmpeg) throw new UnauthorizedAccessException("The FFmpeg grant or executable changed.");
            if (new FileInfo(input).Length > 64 * 1024 * 1024) throw new IOException("WAV exceeds the 64 MiB conversion limit.");
            var temporary = Path.Combine(Path.GetDirectoryName(output)!, ".trex-audio-" + Guid.NewGuid().ToString("N") + ".flac");
            var callId = Guid.NewGuid().ToString("N");
            try
            {
                DemandOutput(output);
                if (!CanExecute()) throw new UnauthorizedAccessException("Command permission changed before conversion.");
                var result = await _options.ProductionRunner!.RunAsync(new Runtime.ProcessRequest
                {
                    FileName = authorizedProgram!, WorkingDirectory = root,
                    Arguments = ["-nostdin", "-n", "-hide_banner", "-loglevel", "info", "-protocol_whitelist", "file",
                        "-f", "wav", "-i", input, "-map", "0:a:0", "-map_metadata", "-1", "-threads", "2", "-c:a", "flac", "-f", "flac", temporary],
                    Timeout = TimeSpan.FromSeconds(Math.Min(_options.ToolTimeout == Timeout.InfiniteTimeSpan ? 60 : _options.ToolTimeout.TotalSeconds, 60)),
                    MaxCaptureChars = 8192, Label = "Workspace MCP FFmpeg conversion",
                    OnStarted = _ => Emit(new() { Kind = RuntimeEventKind.CommandStarted, NativeId = callId, Agent = member.Name,
                        TaskId = taskId, Title = "FFmpeg · WAV to FLAC", Path = output }),
                    OnStdoutLine = line => RecordLine(line, false),
                    OnStderrLine = line => RecordLine(line, true),
                }, ct).ConfigureAwait(false);
                Emit(new() { Kind = RuntimeEventKind.CommandCompleted, NativeId = callId, Agent = member.Name,
                    TaskId = taskId, Title = "FFmpeg finished", Path = output, State = result.Outcome.ToString(),
                    ExitCode = result.ExitCode, Seconds = result.Duration.TotalSeconds });
                if (!result.Succeeded) throw new IOException("FFmpeg conversion failed. Exit code: " + result.ExitCode + ". " + Runtime.Redactor.Redact(result.Stderr));
                using (var stream = File.OpenRead(temporary))
                {
                    var signature = new byte[4];
                    await stream.ReadExactlyAsync(signature, ct).ConfigureAwait(false);
                    if (!signature.AsSpan().SequenceEqual("fLaC"u8)) throw new IOException("FFmpeg output has no FLAC header.");
                }
                ct.ThrowIfCancellationRequested();
                DemandOutput(output);
                if (!CanExecute()) throw new UnauthorizedAccessException("Command permission changed before publishing the conversion.");
                _ = ResolveWorkspaceMcpPath(root, Path.GetRelativePath(root, output));
                File.Move(temporary, output, overwrite: false);
                effects = true;
                return new { path = Path.GetRelativePath(root, output), exitCode = result.ExitCode, verified = true };
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }

            void RecordLine(string line, bool stderr)
            {
                var safe = Runtime.Redactor.Redact(Truncate(line, 500));
                Emit(new() { Kind = RuntimeEventKind.CommandOutput, NativeId = callId, Agent = member.Name,
                    TaskId = taskId, Title = stderr ? "FFmpeg stderr" : "FFmpeg stdout", Stdout = stderr ? null : safe, Stderr = stderr ? safe : null });
            }
        }

        void DemandOutput(string path)
        {
            if (!CanRead() || !MayWriteProject() || task is null || !task.AffectedFiles.Any(output =>
                SessionStore.SamePath(Path.Combine(root, output), path)))
                throw new WorkspaceRefusal("output_not_declared", "write only to files the task declared.",
                    "T-Rex may not write this file: it is not one of the files this task declared.");
        }
        async Task<object> MutateAsync(string name, string path, JsonElement args, Func<string, bool, string> resolve, CancellationToken ct)
        {
            var destination = name is "copy_file" or "move_file" ? resolve("destination", false) : path;
            var expectedSha = args.TryGetProperty("expected_sha256", out var value) ? value.GetString() ?? "" : "";
            var relative = Path.GetRelativePath(root, path);
            var quarantined = name == "quarantine_file";
            if (quarantined)
            {
                DemandOutput(path);
                if (!_options.Permissions.DestructiveActions) throw new WorkspaceRefusal("destructive_actions_disabled", "ask the person to allow deleting and moving files, or do not delete.",
                    "Deleting and moving files is turned off in Permissions.");
                var request = new ApprovalRequest("Move this file to recovery?", relative + " · SHA-256 " + expectedSha, [member.Name])
                { Risk = ApprovalRisk.Destructive, Target = path, ToolId = name, Provider = member.Id, TaskId = taskId };
                if (!ApprovalCoordinator.Allows(await AwaitInvocationApprovalAsync(request, ct).ConfigureAwait(false)))
                    throw new UnauthorizedAccessException("File removal was denied.");
            }
            var gate = WorkspaceMcpFiles.Gate(root);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                Authorize();
                string? sha;
                string? recovery = null;
                if (name == "create_directory")
                {
                    Directory.CreateDirectory(path);
                    sha = null;
                }
                else if (quarantined)
                {
                    var folder = Path.Combine(root, RecoveryFolderName);
                    MemorySelectedFiles.DemandRegular(root);
                    if (new DirectoryInfo(folder).LinkTarget is not null) throw new UnauthorizedAccessException("Recovery folder is linked.");
                    Directory.CreateDirectory(folder);
                    MemorySelectedFiles.DemandRegular(folder);
                    recovery = Path.Combine(folder, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(path));
                    sha = await WorkspaceMcpFiles.MoveAsync(path, recovery, expectedSha, Authorize, ct, _options.WorkspaceIoLimitBytes).ConfigureAwait(false);
                }
                else
                    sha = name switch
                    {
                        "create_text" => await WorkspaceMcpFiles.CreateAsync(path, args.GetProperty("content").GetString() ?? "", Authorize, ct).ConfigureAwait(false),
                        "patch_text" => await WorkspaceMcpFiles.PatchAsync(path, expectedSha, args.GetProperty("edits"), Authorize, ct).ConfigureAwait(false),
                        "copy_file" => await WorkspaceMcpFiles.CopyAsync(path, destination, expectedSha, Authorize, ct, _options.WorkspaceIoLimitBytes,
                            bytes => TransferProgress(name, path, bytes)).ConfigureAwait(false),
                        _ => await WorkspaceMcpFiles.MoveAsync(path, destination, expectedSha, Authorize, ct, _options.WorkspaceIoLimitBytes).ConfigureAwait(false),
                    };
                effects = true;
                if (name is "move_file" or "quarantine_file")
                    Emit(new() { Kind = RuntimeEventKind.FileChanged, NativeType = "workspace_mcp_removed", TaskId = taskId,
                        Agent = member.Name, Path = path, State = "Completed", Title = quarantined ? "File moved to recovery" : "File moved",
                        Detail = Path.GetRelativePath(root, recovery ?? destination) });
                if (!quarantined)
                    Emit(new() { Kind = RuntimeEventKind.FileChanged, NativeType = "workspace_mcp_written", TaskId = taskId,
                        Agent = member.Name, Path = destination, State = "Completed", Title = "File written" });
                return new { path = relative, destination = Path.GetRelativePath(root, destination), sha256 = sha,
                    recoveryPath = recovery is null ? null : Path.GetRelativePath(root, recovery) };
            }
            finally { gate.Release(); }

            void Authorize()
            {
                _ = resolve("path", false);
                if (name == "create_directory" && (task is null || !task.AffectedFiles.Any(output =>
                        ProjectScanner.IsInside(path, Path.GetFullPath(Path.Combine(root, output))))))
                    throw new UnauthorizedAccessException("Create directories only as parents of declared task files.");
                if (name == "create_directory")
                {
                    if (!CanRead() || !MayWriteProject()) throw new WorkspaceRefusal("project_write_not_allowed", "ask the person to allow writes in this project.",
                        "T-Rex may not write files in this project.");
                    return;
                }
                if (name is "copy_file" or "move_file") _ = resolve("destination", false);
                DemandOutput(destination);
                if (name == "move_file") DemandOutput(path);
                if (quarantined && !_options.Permissions.DestructiveActions)
                    throw new WorkspaceRefusal("destructive_actions_disabled", "ask the person to allow deleting and moving files, or do not delete.",
                        "Deleting and moving files is turned off in Permissions.");
            }
        }
        async Task<object> ExecuteAsync(string script, string output, CancellationToken ct)
        {
            DemandOutput(output);
            if (!CanExecute()
                || !Path.GetExtension(script).Equals(".py", StringComparison.OrdinalIgnoreCase)
                || !Path.GetExtension(output).Equals(".blend", StringComparison.OrdinalIgnoreCase))
                throw new WorkspaceRefusal("blender_needs_permission_or_paths", "use a .py script and a .blend output, with permission to run programs.",
                    "Blender needs a .py script and a .blend output, and permission to run programs.");
            using var file = File.OpenRead(script);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
            var approval = new ApprovalRequest("Run this Blender script?", $"{Path.GetRelativePath(root, script)} · SHA-256 {hash}. Review the script before allowing Blender to run it with your OS permissions. Output: {Path.GetRelativePath(root, output)}.", [member.Name])
            {
                Risk = ApprovalRisk.Sensitive, Target = script, ToolId = "execute_blender", Provider = member.Id, TaskId = taskId,
            };
            const string approvalReason = "Blender itself is allowed. This script is new, so it needs its own approval.";
            Emit(new() { Kind = RuntimeEventKind.ApprovalRequired, NativeId = approval.DecisionId, NativeType = "workspace_mcp_approval",
                TaskId = taskId, Agent = member.Name, Title = approval.Title, Path = script, State = "Waiting",
                Detail = approvalReason + " " + approval.Detail });
            ApprovalDecision? decision = null;
            try { decision = await AwaitInvocationApprovalAsync(approval, ct).ConfigureAwait(false); }
            finally
            {
                Emit(new() { Kind = RuntimeEventKind.ApprovalUsed, NativeId = approval.DecisionId, NativeType = "workspace_mcp_approval",
                    TaskId = taskId, Agent = member.Name, Title = approval.Title, Path = script,
                    State = decision is { } answer ? (ApprovalCoordinator.Allows(answer) ? "Allowed" : "Denied") : "Unresolved", Detail = approvalReason });
            }
            if (decision is not { } granted || !ApprovalCoordinator.Allows(granted))
                throw new UnauthorizedAccessException("The script was not authorized.");
            DemandOutput(output);
            if (!CanExecute())
                throw new UnauthorizedAccessException("Command permission changed before Blender dispatch.");
            effects = true;
            var run = await RunWorkspaceBlenderStepAsync((taskId, script, output), task!, hash, ct).ConfigureAwait(false);
            if (!run.Success) throw new IOException(run.Reason);
            verifiedBlender = true;
            return new { path = Path.GetRelativePath(root, output), verified = true };
        }
    }

    private static object Tool(string name, string description, object properties, params string[] required)
        => new { name, description, inputSchema = new { type = "object", properties, required, additionalProperties = false } };

    private const string RecoveryFolderName = ".trex-mcp-recovery";

    /// <param name="recovery">Allows the recovery folder as the first segment, for tools that only read from it.</param>
    internal static string ResolveWorkspaceMcpPath(string root, string relative, bool directory = false, bool recovery = false)
    {
        if (relative == "." && directory)
        {
            MemorySelectedFiles.DemandRegular(root);
            return root;
        }
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains(':')
            || relative.Split('/', '\\').Where((part, index) => !(recovery && index == 0 && part == RecoveryFolderName))
                .Any(part => !Visible(part) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new UnauthorizedAccessException("Only regular paths inside the active workspace are allowed.");
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!ProjectScanner.IsInside(root, full)) throw new UnauthorizedAccessException("Path is outside the workspace.");
        MemorySelectedFiles.DemandRegular(File.Exists(full) || Directory.Exists(full) ? full : Path.GetDirectoryName(full)!);
        // A dangling link has no existing target, but still has a link entry.
        if (new FileInfo(full).LinkTarget is not null) throw new UnauthorizedAccessException("Linked workspace paths are unavailable.");
        return full;
    }

    private static readonly JsonSerializerOptions LiteralJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The approval for one run_script call. The arguments are shown in full: only recognised secret tokens are masked, each with a visible
    /// marker (<see cref="Runtime.Redactor.MaskForApproval"/>), so text such as KEY=value stays readable. The exact command line is the
    /// payload, and the SHA-256 of the literal arguments binds the approval to exactly the arguments that run.
    /// </summary>
    internal static ApprovalRequest ScriptApproval(string executable, string script, string scriptSha, string cwd, IReadOnlyList<string> literalArgs,
        IReadOnlyList<string> commandLine, string memberName, string memberId, string taskId)
    {
        var literal = JsonSerializer.Serialize(literalArgs, LiteralJson);
        var shown = Runtime.Redactor.MaskForApproval(literal, out var masked);
        var argumentsSha = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(literal)));
        return new ApprovalRequest("Run this project script?",
            $"Runtime: {executable}\nScript: {script}\nSHA-256: {scriptSha}\nWorking directory: {cwd}\n"
            + $"Arguments, shown in full{(masked > 0 ? $" ({masked} secret value(s) masked, marked [secret …])" : "")}: {shown}\nArguments SHA-256: {argumentsSha}\n"
            + "Review the script before approval. The process uses your OS permissions and may access files and services outside this workspace.",
            [memberName])
        {
            Risk = ApprovalRisk.Sensitive, Target = script, ToolId = "run_script", Provider = memberId, TaskId = taskId,
            Summary = $"{memberName} runs {Path.GetFileName(script)}",
            Payload = Runtime.Redactor.MaskForApproval(JsonSerializer.Serialize(commandLine.Prepend(executable), LiteralJson), out _),
        };
    }

    internal static bool Visible(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length > 0 && !name.StartsWith('.') && !name.EndsWith(' ') && !name.EndsWith('.')
            && (!OperatingSystem.IsWindows() || !IsWindowsDeviceName(name))
            && !name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
            && !name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
            && !name.EndsWith(".key", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWindowsDeviceName(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "0123456789¹²³".Contains(stem[3]);
    }

}
