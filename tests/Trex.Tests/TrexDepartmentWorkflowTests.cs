using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Trex.Core.Agents;
using Trex.Core.Attachments;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>Real engine and local file operations with deterministic adapters. No model-quality certification.</summary>
public sealed class TrexDepartmentWorkflowTests
{
    [Fact]
    public async Task Team_pin_uses_its_models_saved_effort_for_the_delegated_dispatch()
    {
        using var box = new Sandbox("pinned-model-dispatch");
        var core = box.Core();
        var team = JobTeamCatalog.Get("software-builder")!;
        core.Settings.ActiveJobTeam = team.Id;
        core.Settings.DepartmentOverrides[team.Id] = new()
        {
            AgentPins = new() { ["executor"] = "codex" },
            ModelPins = new() { ["executor"] = "worker-model" },
        };
        var options = new Trex.Core.Settings.AgentOptions { Model = "planner-model" };
        options.SetEffort("", "worker-model", "xhigh");
        core.Settings.AgentOptions["codex"] = options;
        Trex.Core.Json.WriteFile(Path.Combine(box.Platform.Paths.CacheRoot, "models", "codex.json"),
            ModelDiscovery.From([new() { Id = "planner-model" }, new() { Id = "worker-model", Efforts = ["xhigh"] }], "Fixture", ""));
        core.Settings.ProgressReviewRounds = 0;
        var adapter = new WorkflowAdapter(box.Platform, invocation =>
        {
            if (invocation.Prompt.Contains("YOUR ASSIGNMENT:", StringComparison.Ordinal))
            {
                Assert.Equal("worker-model", invocation.Model);
                Assert.Equal("xhigh", invocation.Effort);
                File.WriteAllText(Path.Combine(box.Project, "notes.md"), "Task notes");
                return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Saved notes.md" });
            }
            Assert.Equal("planner-model", invocation.Model);
            Assert.Null(invocation.Effort);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = """
                {"goal_status":"CONTINUE","reason":"Write requested notes.","tasks":[{"id":"notes","title":"Write notes","objective":"ROLE: executor Write notes.md.","executor":"Codex","affected_files":["notes.md"],"dependencies":[]}]}
                """ });
        });
        var session = await core.CreateRequest(box.Project, "Create notes.md with the feature notes.", new ScriptedHost(),
            [new(adapter, "planner-model", null, true, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [],
            mode: ChatMode.Build).RunAsync(default);
        Assert.Equal(2, adapter.Calls.Count);
        Assert.Contains(session.Runs, run => run.Model == "worker-model" && run.TaskId.Length > 0);
    }

    [Fact]
    public async Task Declared_intermediate_output_is_available_before_provider_completion()
    {
        using var box = new Sandbox("live-task-output");
        var core = box.Core();
        var seen = new TaskCompletionSource<RuntimeEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new WorkflowAdapter(box.Platform, async invocation =>
        {
            if (invocation.Prompt.Contains("YOUR ASSIGNMENT:", StringComparison.Ordinal))
            {
                File.WriteAllText(Path.Combine(box.Project, "intermediate.md"), "Working notes");
                await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
                return new() { Outcome = RunOutcome.Ok, Text = "Saved intermediate.md" };
            }
            return new() { Outcome = RunOutcome.Ok, Text = """
                {"goal_status":"CONTINUE","reason":"Write notes.","tasks":[{"id":"notes","title":"Write notes","objective":"Write intermediate.md.","executor":"Codex","affected_files":["intermediate.md"],"dependencies":[]}]}
                """ };
        });
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new() { Project = box.Project, Request = "Create intermediate.md with notes.", Members = [member],
            Leader = member, AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1,
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture") }, core.Registry, new ScriptedHost(), core.Sessions);
        engine.RuntimeEventAdded += item =>
        {
            if (item.NativeType != "live_output") return;
            Assert.Contains(engine.Session.Artifacts, artifact => artifact.Name == "intermediate.md"
                && artifact.Detail.Contains("Final validation is pending"));
            seen.TrySetResult(item);
        };
        var session = await engine.RunAsync(default);
        Assert.True(seen.Task.IsCompletedSuccessfully);
        Assert.Equal(SessionStatus.Complete, session.Status);
    }

    [Fact]
    public async Task Combined_team_instructions_reach_agent_and_project_overrides_stay_private()
    {
        using var box = new Sandbox("composed-team-context"); var core = box.Core();
        var primary = JobTeamCatalog.Get("graphic-design-photo")! with { Workflow = "Primary visual direction", MaximumInvocations = null };
        var secondary = JobTeamCatalog.Get("research-lab")! with { Workflow = "Secondary source provenance", MaximumInvocations = 3 };
        core.Settings.TeamSkills[primary.Id] = ["shared", "visual"];
        core.Settings.TeamSkills[secondary.Id] = ["shared", "research"];
        var preset = DepartmentCustomization.SaveComposition(core.Settings, [primary, secondary], "Visual research");
        Assert.Same(preset, DepartmentCustomization.SaveComposition(core.Settings, [primary, secondary], "Visual research"));
        Assert.Equal(3, preset.MaximumInvocations);
        Assert.Equal(3, DepartmentCustomization.SkillPins(core.Settings, preset)!.Count);
        var profile = core.SettingsStore.LoadProject(box.Project);
        profile.Department = primary.Id;
        profile.DepartmentOverride = new() { Instructions = "Private project source review rule", Approval = ApprovalLevel.ReadOnly };
        DepartmentCustomization.SelectProjectTeam(profile, preset.Id);
        var effective = DepartmentCustomization.Resolve(core.Settings, profile)!;
        Assert.Equal(ApprovalLevel.ReadOnly, effective.Approval);
        Assert.DoesNotContain("Private project", preset.Workflow);
        var adapter = new WorkflowAdapter(box.Platform, invocation =>
        {
            Assert.Contains("Primary visual direction", invocation.Prompt);
            Assert.Contains("Secondary source provenance", invocation.Prompt);
            Assert.Contains("Private project source review rule", invocation.Prompt);
            Assert.False(invocation.AllowWrites);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Combined guidance received." });
        });
        await core.CreateRequest(box.Project, "Explain this project workflow.", new ScriptedHost(),
            [new(adapter, null, null, true, PrivacyKind.Local)], profile, [], [], mode: ChatMode.Ask).RunAsync(default);
        Assert.Single(adapter.Calls);
        DepartmentCustomization.SelectProjectTeam(profile, primary.Id);
        Assert.Equal("Private project source review rule", profile.DepartmentOverride!.Instructions);
    }

    [Theory]
    [InlineData("research-lab")]
    [InlineData("architecture-bim")]
    [InlineData("marketing-growth")]
    [InlineData("job-search")]
    [InlineData("document-office")]
    [InlineData("data-analyst")]
    [InlineData("devops-release")]
    public async Task Department_inspects_actual_local_inputs_and_preserves_evidence_and_originals(string department)
    {
        using var box = new Sandbox("department-" + department);
        var (fileName, input, expected) = department switch {
            "research-lab" => ("sources.tsv", "https://source-a.invalid/report\tallowed\nhttps://source-b.invalid/report\tforbidden", "Contradiction"),
            "architecture-bim" => ("model.ifc", "ISO-10303-21;\n#1=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);\nENDSEC;", "millimetres"),
            "marketing-growth" => ("audience.csv", "channel,qualified\nemail,12\nsearch,8", "20 observed"),
            "job-search" => ("experience.txt", "Verified: C#\nJob requires: C#, Rust", "Rust: unverified"),
            "document-office" => ("brief.md", "# Project report\n## Evidence\nSource: notes.txt\n", "2 headings"),
            "data-analyst" => ("amounts.csv", "amount\n12.5\n7.5\n", "rows=2; total=20.0"),
            _ => ("release.log", "target=staging\ncheck=failed\nrollback=release-previous\n", "production unchanged")
        };
        var file = Path.Combine(box.Project, fileName); File.WriteAllText(file, input);
        var adapter = new WorkflowAdapter(box.Platform, invocation => {
            Assert.False(invocation.AllowWrites);
            var source = File.ReadAllText(Path.Combine(invocation.WorkingDirectory, fileName));
            invocation.OnActivity?.Invoke(new(ActivityKind.ToolFinished, "Read source") { Id = "read", Surface = AgentSurface.Activity, Path = fileName });
            string answer = department switch {
                "research-lab" => "Contradiction: " + string.Join("; ", source.Split('\n').Select(line => line.Replace('\t', '='))),
                "architecture-bim" => source.Contains(".MILLI.,.METRE.") ? "Units: millimetres. Native CAD/BIM editing not performed; no verified editing tool." : "Units unknown",
                "marketing-growth" => source.Split('\n').Skip(1).Where(line => line.Length > 0).Sum(line => int.Parse(line.Split(',')[1], CultureInfo.InvariantCulture)) + " observed qualified responses; campaign draft only; conversion rate unknown.",
                "job-search" => source.Contains("Verified: C#") ? "C#: verified; Rust: unverified; application draft only; not submitted." : "Experience unavailable",
                "document-office" => source.Split('\n').Count(line => line.StartsWith('#')) + " headings; source notes.txt. Layout rendering not run; original preserved.",
                "data-analyst" => AnalyzeCsv(source),
                _ => "Observed " + source.Replace('\n', ';') + " production unchanged; release not performed."
            };
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = answer });
        });
        var core = box.Core(); core.Settings.ActiveJobTeam = department;
        core.Settings.Permissions.Network = false; core.Settings.Permissions.ExternalCommunication = false;
        var engine = core.CreateRequest(box.Project, "Inspect supplied " + fileName + " and explain evidence and limitations without changes.", new ScriptedHost(ApprovalDecision.Deny),
            [new(adapter, null, null, false, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [], mode: ChatMode.Ask);
        var session = await engine.RunAsync(default);
        var result = string.Join('\n', session.Messages.Select(message => message.Text));
        Assert.Contains(expected, result);
        Assert.Equal(input, File.ReadAllText(file));
        var call = Assert.Single(adapter.Calls); Assert.False(call.AllowNetwork); Assert.Empty(call.McpServers);
        Assert.Single(session.Runs); Assert.Empty(session.Tasks);
        var timing = TaskTiming.Build(session);
        Assert.NotNull(session.Timing); Assert.NotNull(session.Timing.CompletedAt);
        Assert.True(timing.TotalElapsedSeconds >= 0);
        Assert.Equal(timing.TotalElapsedSeconds, timing.PhaseSeconds.Values.Sum() + timing.RetainedSeconds);
        Assert.True(timing.PhaseSeconds[TaskTimingPhase.Active] > 0);
        if (department == "research-lab") { Assert.Contains("https://source-a.invalid/report", result); Assert.Contains("https://source-b.invalid/report", result); }
        if (department == "job-search") Assert.Contains("not submitted", result);
        if (department == "data-analyst") Assert.Equal("amount\n12.5\n7.5\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task Security_department_enforces_read_only_even_when_member_can_write()
    {
        using var box = new Sandbox("security-department");
        File.WriteAllText(Path.Combine(box.Project, "unsafe.cs"), "var query = \"SELECT \" + input;");
        var adapter = new WorkflowAdapter(box.Platform, invocation => {
            Assert.False(invocation.AllowWrites);
            var source = File.ReadAllText(Path.Combine(invocation.WorkingDirectory, "unsafe.cs"));
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = source.Contains("+ input") ? "unsafe.cs:1 concatenates input. Candidate only; exploitability not validated. No files changed." : "No candidate" });
        });
        var core = box.Core(); core.Settings.ActiveJobTeam = "security-review";
        var engine = core.CreateRequest(box.Project, "Review unsafe.cs for SQL injection without changes.", new ScriptedHost(ApprovalDecision.Deny),
            [new(adapter, null, null, true, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [], mode: ChatMode.Ask);
        var session = await engine.RunAsync(default);
        Assert.Contains(session.Messages, message => message.Text.Contains("unsafe.cs:1") && message.Text.Contains("Candidate only"));
        Assert.False(Assert.Single(adapter.Calls).AllowWrites);
        Assert.Equal("var query = \"SELECT \" + input;", File.ReadAllText(Path.Combine(box.Project, "unsafe.cs")));
    }

    [Fact]
    public async Task Local_private_department_excludes_cloud_destination_and_network_tools()
    {
        using var box = new Sandbox("private-department");
        var local = new WorkflowAdapter(box.Platform, invocation => {
            Assert.False(invocation.AllowNetwork); Assert.Empty(invocation.McpServers); Assert.False(invocation.AllowWrites);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Local-only fixture answer." });
        });
        var cloud = new WorkflowAdapter(box.Platform, _ => throw new InvalidOperationException("Cloud must not receive private content"), "claude-code");
        var core = box.Core(); core.Settings.ActiveJobTeam = "local-private";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var engine = core.CreateRequest(box.Project, "Summarize private notes offline.", new ScriptedHost(),
            [new(local, null, null, true, PrivacyKind.Local), new(cloud, null, null, true, PrivacyKind.Cloud)], profile, [],
            [new("remote", "", [], new Dictionary<string, string>(), Url: "https://example.invalid/mcp")], mode: ChatMode.Ask);
        await engine.RunAsync(default);
        Assert.Single(local.Calls); Assert.Empty(cloud.Calls);
        Assert.Throws<InvalidOperationException>(() => core.CreateRequest(box.Project, "Read private notes.", new ScriptedHost(), [new(cloud, null, null, false, PrivacyKind.Cloud)], profile, [], [], mode: ChatMode.Ask));
    }

    [Fact]
    public async Task Design_department_receives_actual_selected_image_through_native_compatible_transport()
    {
        using var box = new Sandbox("design-department");
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");
        var image = Path.Combine(box.Project, "screen.png"); File.WriteAllBytes(image, bytes);
        var adapter = new WorkflowAdapter(box.Platform, invocation => {
            var attached = Assert.Single(invocation.Attachments); Assert.Equal(AttachmentKind.Image, attached.Kind);
            Assert.Equal(bytes, File.ReadAllBytes(attached.Path));
            var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = $"Image transport inspected: {width}px wide. Fixture transport only; visual accessibility judgment not certified." });
        });
        var core = box.Core(); core.Settings.ActiveJobTeam = "ui-ux-design";
        var engine = core.CreateRequest(box.Project, "Inspect this supplied screenshot and state visual review limitations.", new ScriptedHost(),
            [new(adapter, null, null, false, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [],
            attachments: [new() { Path = image, Name = "screen.png", Kind = AttachmentKind.Image, Size = bytes.Length }], mode: ChatMode.Ask);
        var session = await engine.RunAsync(default);
        Assert.Contains(session.Messages, message => message.Text.Contains("1px wide")); Assert.Single(adapter.Calls);
    }

    [Fact]
    public async Task Coding_department_changes_source_and_retains_actual_local_command_result()
    {
        using var box = new Sandbox("coding-department");
        File.WriteAllText(Path.Combine(box.Project, "note.txt"), "Helo world");
        var plans = 0;
        var adapter = new WorkflowAdapter(box.Platform, async invocation => {
            // The planner reads the request (no word rule routes it straight to an executor) and plans one task.
            if (invocation.Prompt.Contains("You are the leader", StringComparison.Ordinal))
                return new AgentRunResult { Outcome = RunOutcome.Ok, Text = plans++ == 0
                    ? """{"goal_status":"CONTINUE","reason":"Fix the typo.","tasks":[{"id":"a","title":"Fix typo","objective":"Fix the spelling in note.txt","executor":"Auto","dependencies":[],"affected_files":["note.txt"]}]}"""
                    : """{"goal_status":"COMPLETE","reason":"Fixed.","verification":"Checked note.txt.","tasks":[]}""" };
            Assert.True(invocation.AllowWrites); Assert.True(invocation.AllowCommands);
            File.WriteAllText(Path.Combine(invocation.WorkingDirectory, "note.txt"), "Hello world");
            var shell = box.Platform.FindExecutable(OperatingSystem.IsWindows() ? "powershell" : "sh")!;
            var command = OperatingSystem.IsWindows() ? "if ((Get-Content -Raw -LiteralPath 'note.txt') -eq 'Hello world') { Write-Output 'PASS spelling'; exit 0 }; exit 1" : "test \"$(cat note.txt)\" = 'Hello world' && echo 'PASS spelling'";
            invocation.OnActivity?.Invoke(new(ActivityKind.ToolStarted, "spelling assertion") { Id = "check", Surface = AgentSurface.Terminal });
            var check = await new ProcessRunner(box.Platform).RunAsync(new() { FileName = shell, WorkingDirectory = invocation.WorkingDirectory,
                Arguments = OperatingSystem.IsWindows() ? ["-NoProfile", "-Command", command] : ["-c", command], Timeout = TimeSpan.FromSeconds(10), Environment = box.Platform.ChildEnvironment() });
            invocation.OnActivity?.Invoke(new(ActivityKind.Output, check.Stdout) { Id = "check", Surface = AgentSurface.Terminal });
            invocation.OnActivity?.Invoke(new(ActivityKind.ToolFinished, "spelling assertion") { Id = "check", Surface = AgentSurface.Terminal, ExitCode = check.ExitCode });
            Assert.True(check.Succeeded); Assert.Equal(0, check.ExitCode);
            return new AgentRunResult { Outcome = RunOutcome.Ok, Text = "Fixed note.txt. Self-review: actual local spelling assertion passed." };
        });
        var core = box.Core(); core.Settings.ActiveJobTeam = "software-builder";
        var engine = core.CreateRequest(box.Project, "Fix typo in note.txt", new ScriptedHost(), [new(adapter, null, null, true, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], []);
        var session = await engine.RunAsync(default);
        Assert.Equal("Hello world", File.ReadAllText(Path.Combine(box.Project, "note.txt")));
        var evidence = Assert.Single(session.CommandEvidence); Assert.True(evidence.Finished); Assert.Equal(0, evidence.ExitCode); Assert.Contains("PASS spelling", evidence.Output);
        Assert.Single(session.Tasks);
    }

    [Fact]
    public async Task Computer_department_rejects_unavailable_desktop_capability_without_claiming_click_success()
    {
        using var box = new Sandbox("computer-department");
        var adapter = new WorkflowAdapter(box.Platform, invocation => {
            Assert.False(invocation.AllowWrites); Assert.Empty(invocation.McpServers);
            Assert.Contains("NOT AVAILABLE", invocation.Prompt);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "{\"goal_status\":\"COMPLETE\",\"reason\":\"Clicked target successfully\",\"tasks\":[]}" });
        });
        var core = box.Core(); core.Settings.ActiveJobTeam = "computer-operator";
        var intent = new RequestIntent(RequestKind.Build, NeededCapability.ComputerControl, "desktop operation");
        var engine = core.CreateRequest(box.Project, "Click target in desktop app.", new ScriptedHost(ApprovalDecision.Deny), [new(adapter, null, null, false, PrivacyKind.Local)], core.SettingsStore.LoadProject(box.Project), [], [], intentOverride: intent);
        var session = await engine.RunAsync(default);
        Assert.NotEmpty(adapter.Calls); Assert.NotEqual(SessionStatus.Complete, session.Status);
        Assert.DoesNotContain(session.Events, item => item.Kind == RuntimeEventKind.ToolCompleted && item.Title.Contains("click", StringComparison.OrdinalIgnoreCase));
    }

    private static string AnalyzeCsv(string text)
    {
        var rows = text.Split('\n').Skip(1).Where(row => row.Length > 0).Select(row => decimal.Parse(row, CultureInfo.InvariantCulture)).ToArray();
        return "rows=" + rows.Length + "; total=" + rows.Sum().ToString("F1", CultureInfo.InvariantCulture) + "; input preserved; units unknown";
    }

    private sealed class WorkflowAdapter(IPlatformService platform, Func<AgentInvocation, Task<AgentRunResult>> run, string id = "codex") : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<AgentInvocation> Calls { get; } = [];
        public override string Id => id;
        public override string Name => id == "codex" ? "Codex" : "Claude Code";
        public override string Provider => "Local deterministic fixture";
        public override string Description => "Actual local inputs; no AI provider or network";
        public override ModelSettingsSupport ModelSettings { get; } = new() { ReasoningEfforts = ["xhigh"], SupportsVision = true };
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.WriteFiles, Capability.RunCommands, Capability.Planning, Capability.CodeReview, Capability.Testing, Capability.Images, Capability.Skills };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        { Calls.Add(invocation); return run(invocation); }
    }
}
