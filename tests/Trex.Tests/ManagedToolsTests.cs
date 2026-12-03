using System.IO.Compression;
using System.Text;
using Trex.Core.Integrations;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Install and Re-check must agree. These tests run the real installer against a real Python and a real npm, but use local packages
/// (a wheel and a folder written by the test), so nothing is downloaded and no real user profile is touched.
/// </summary>
public sealed class ManagedToolsTests
{
    /// <summary>A test entry. A wheel path becomes a hashed, pinned requirements file, the only form T-Rex installs.</summary>
    private static IntegrationEntry Entry(string id, string module = "", string pip = "", IReadOnlyList<string>? npm = null, string executable = "")
    {
        var name = pip.Length > 0 ? Path.GetFileName(pip).Split('-')[0] : "";
        return new()
        {
            Id = id, Name = id, Repository = "test/" + id, Category = "Test", Kind = IntegrationKind.CliTool, Description = "fixture", License = "MIT",
            Install = IntegrationInstall.Command, PipPackage = name, PipVersion = pip.Length > 0 ? "1.0" : "",
            PipRequirements = pip.Length > 0 ? Requirement(pip) : "", NpmPackages = npm ?? [], PythonModule = module, Executable = executable,
        };
    }

    internal static string Requirement(string wheel, string? hash = null) =>
        Path.GetFileName(wheel).Split('-')[0] + " @ " + new Uri(wheel).AbsoluteUri + " \\\n    --hash=sha256:" + (hash ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(wheel))).ToLowerInvariant()) + "\n";

    /// <summary>A minimal pure-Python wheel: pip installs it offline.</summary>
    private static string Wheel(string directory, string module)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{module}-1.0-py3-none-any.whl");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text) { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(text); }
        Add($"{module}/__init__.py", "VALUE = 42\n");
        Add($"{module}-1.0.dist-info/METADATA", $"Metadata-Version: 2.1\nName: {module}\nVersion: 1.0\n");
        Add($"{module}-1.0.dist-info/WHEEL", "Wheel-Version: 1.0\nGenerator: test\nRoot-Is-Purelib: true\nTag: py3-none-any\n");
        Add($"{module}-1.0.dist-info/RECORD", $"{module}/__init__.py,,\n{module}-1.0.dist-info/METADATA,,\n{module}-1.0.dist-info/WHEEL,,\n{module}-1.0.dist-info/RECORD,,\n");
        return path;
    }

    [Fact]
    public async Task A_python_package_installs_into_the_managed_environment_and_Recheck_finds_it_at_once()
    {
        using var box = new Sandbox("managed-pip");
        if (box.Platform.FindExecutable("python") is null) return; // needs Python 3 on this computer (the developer machines and CI have it)
        var core = box.Core();
        var wheel = Wheel(Path.Combine(box.Root, "wheels"), "trexdemo_pkg");
        var entry = Entry("demo-pip", module: "trexdemo_pkg", pip: wheel);

        Assert.Null(IntegrationProbe.Detect(box.Platform, entry));
        Assert.Equal(IntegrationStatus.Available, core.Integrations.View(entry).Status);

        var result = await core.Integrations.InstallAsync(entry, null, default);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(InstallJobState.Succeeded, core.Integrations.Jobs.Get(entry.Id)!.State);

        // The environment lives under the data root, outside any release folder, and is the python that was asked.
        var venvPython = ManagedRuntimes.VenvPython(box.Platform.Paths.DataRoot);
        Assert.NotNull(venvPython);
        Assert.StartsWith(Path.Combine(box.Home, "runtimes", "python-venv"), venvPython, StringComparison.OrdinalIgnoreCase);

        // Install, Re-check, the Tools list and the Team view all use this one probe, and it says Installed straight away.
        var found = core.Integrations.Recheck(entry);
        Assert.NotNull(found);
        Assert.Contains("T-Rex Python environment", found);
        Assert.Equal(IntegrationStatus.Installed, core.Integrations.View(entry).Status);
        Assert.NotNull(IntegrationProbe.Peek(box.Platform, entry));

        // An agent that runs "python" gets the very same interpreter: the managed folder is first on its PATH.
        var path = box.Platform.ChildEnvironment().First(pair => pair.Key.Equals("Path", StringComparison.OrdinalIgnoreCase)).Value!;
        Assert.StartsWith(Path.GetDirectoryName(venvPython)!, path, StringComparison.OrdinalIgnoreCase);
        var import = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest { FileName = venvPython!, Arguments = ["-c", "import trexdemo_pkg; print(trexdemo_pkg.VALUE)"],
            WorkingDirectory = box.Root, Environment = box.Platform.ChildEnvironment() }, default);
        Assert.True(import.Succeeded, import.Stderr);
        Assert.Equal("42", import.Stdout.Trim());

        var removed = await core.Integrations.UninstallAsync(entry, default);
        Assert.True(removed.Succeeded, removed.Message);
        IntegrationProbe.Invalidate();
        Assert.Null(IntegrationProbe.Detect(box.Platform, entry));
    }

    /// <summary>A wheel that ships a console command, like a real MCP server package: pip writes the launcher into the environment.</summary>
    private static string CommandWheel(string directory, string module, string command)
    {
        var path = Wheel(directory, module);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        using var writer = new StreamWriter(zip.CreateEntry($"{module}-1.0.dist-info/entry_points.txt").Open(), new UTF8Encoding(false));
        writer.Write($"[console_scripts]\n{command} = {module}:main\n");
        return path;
    }

    [Fact]
    public void Blender_MCP_is_a_one_click_managed_MCP_server_entry()
    {
        var entry = IntegrationCatalog.All.Single(item => item.Id == "blender-mcp");
        Assert.Equal(IntegrationInstall.Command, entry.Install);
        Assert.True(entry.Managed && entry.Probeable && entry.IsMcpServer);
        Assert.Equal("blender-mcp", entry.PipPackage);
    }

    [Fact]
    public void An_MCP_server_already_wired_into_an_agent_counts_as_present_and_an_unrelated_one_does_not()
    {
        var entry = IntegrationCatalog.All.Single(item => item.Id == "blender-mcp");
        var wired = McpConfigScannerFor("""{"mcp":{"blender":{"type":"local","command":["uvx","blender-mcp"]}}}""", "OpenCode", "opencode");
        var found = IntegrationProbe.MentionedIn(wired, entry);
        Assert.Equal("OpenCode", found!.Source);
        var claude = McpConfigScannerFor("""{"mcpServers":{"scene":{"command":"C:/tools/blender_mcp.exe","args":[]}}}""", "Claude Code", "mcpServers");
        Assert.NotNull(IntegrationProbe.MentionedIn(claude, entry));
        var other = McpConfigScannerFor("""{"mcpServers":{"github":{"command":"npx","args":["-y","@modelcontextprotocol/server-github"]}}}""", "Claude Code", "mcpServers");
        Assert.Null(IntegrationProbe.MentionedIn(other, entry));
    }

    private static IReadOnlyList<Trex.Core.Connections.ExternalMcpServer> McpConfigScannerFor(string json, string source, string format) =>
        Trex.Core.Connections.McpConfigScanner.ParseJson(json, source, "config.json", format).ToList();

    [Fact]
    public void A_server_linked_in_Trex_s_own_MCP_list_is_found_by_the_same_probe_Recheck_uses()
    {
        using var box = new Sandbox("mcp-linked");
        var core = box.Core();
        var entry = Entry("demo-linked", executable: "no-such-command-xyz") with { McpMatch = ["demo-linked-server"] };
        Assert.Null(core.Integrations.Recheck(entry));
        core.Skills.AddMcpServer("Demo linked", "C:/tools/demo-linked-server.exe", [], new Dictionary<string, string>());
        var found = core.Integrations.Recheck(entry);
        Assert.Contains("MCP list", found);
        Assert.Equal(IntegrationStatus.Installed, core.Integrations.View(entry).Status);
    }

    [Fact]
    public async Task An_MCP_server_installs_into_the_managed_environment_and_is_linked_in_Trex()
    {
        using var box = new Sandbox("managed-mcp");
        if (box.Platform.FindExecutable("python") is null) return;
        var core = box.Core();
        var wheel = CommandWheel(Path.Combine(box.Root, "wheels"), "trexdemo_mcp", "trexmcp-demo");
        var entry = Entry("demo-mcp", pip: wheel, executable: "trexmcp-demo") with { McpMatch = ["trexmcp-demo"] };
        Assert.Null(IntegrationProbe.Detect(box.Platform, entry));

        var result = await core.Integrations.InstallAsync(entry, null, default);
        Assert.True(result.Succeeded, result.Message);
        var linked = Assert.Single(core.Skills.Installed(), skill => skill.Id == IntegrationManager.McpId(entry));
        Assert.Contains("trexmcp-demo", linked.Manifest.Mcp!.Command, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.Combine(box.Home, "runtimes"), linked.Manifest.Mcp.Command, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(IntegrationStatus.Installed, core.Integrations.View(entry).Status);
        Assert.True(core.Integrations.LinkMcp(entry)); // a second link is a no-op

        var removed = await core.Integrations.UninstallAsync(entry, default);
        Assert.True(removed.Succeeded, removed.Message);
        Assert.DoesNotContain(core.Skills.Installed(), skill => skill.Id == IntegrationManager.McpId(entry));
    }

    [Fact]
    public void A_suggestion_stays_in_the_team_list_while_it_installs_and_after_it_finishes()
    {
        using var box = new Sandbox("team-suggestion");
        var core = box.Core();
        var entry = IntegrationCatalog.All.First(item => item.TeamReasons.Count > 0 && item.Install == IntegrationInstall.Command);
        var team = entry.TeamReasons.Keys.First();
        Assert.Contains(core.Integrations.RecommendedFor(team), view => view.Entry.Id == entry.Id);
        var job = core.Integrations.Jobs.Start(entry.Id, entry.Name, "test");
        Assert.NotNull(job);
        Assert.Contains(core.Integrations.RecommendedFor(team), view => view.Entry.Id == entry.Id && view.Status == IntegrationStatus.Installing);
        core.Integrations.Jobs.Finish(job!, InstallJobState.Failed, "failed");
        Assert.Contains(core.Integrations.RecommendedFor(team), view => view.Entry.Id == entry.Id && view.Status == IntegrationStatus.Failed);
    }

    [Fact]
    public async Task An_install_that_cannot_be_verified_fails_with_the_real_reason_and_never_shows_Installed()
    {
        using var box = new Sandbox("managed-verify");
        if (box.Platform.FindExecutable("python") is null) return;
        var core = box.Core();
        // The package installs fine, but it does not provide the module the catalog entry promises.
        var wheel = Wheel(Path.Combine(box.Root, "wheels"), "trexdemo_other");
        var entry = Entry("demo-wrong-module", module: "trexdemo_expected", pip: wheel);

        var result = await core.Integrations.InstallAsync(entry, null, default);
        Assert.False(result.Succeeded);
        Assert.Contains("cannot find", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("trexdemo_expected", result.Message);
        var job = core.Integrations.Jobs.Get(entry.Id)!;
        Assert.Equal(InstallJobState.Failed, job.State);
        Assert.Contains(job.Lines(), line => line.Contains("Check failed", StringComparison.Ordinal));
        var view = core.Integrations.View(entry);
        Assert.Equal(IntegrationStatus.Failed, view.Status);
        Assert.NotEqual(IntegrationStatus.Installed, view.Status);
        Assert.False(core.Settings.Integrations.GetValueOrDefault(entry.Id)?.Installed ?? false);
    }

    [Fact]
    public async Task A_user_mark_never_overrides_the_probe_for_a_project_T_Rex_can_check()
    {
        using var box = new Sandbox("managed-mark");
        var core = box.Core();
        var checkable = Entry("demo-checkable", module: "trexdemo_missing_module");
        var uncheckable = new IntegrationEntry { Id = "demo-app", Name = "Demo app", Repository = "test/app", Category = "Test", Kind = IntegrationKind.DesktopApp, Description = "fixture", License = "MIT" };
        core.Integrations.MarkInstalled(checkable.Id);
        core.Integrations.MarkInstalled(uncheckable.Id);
        await Task.Run(() => IntegrationProbe.Detect(box.Platform, checkable));
        // "I installed it" is trusted only where no check exists; otherwise the tool list and Re-check would disagree.
        Assert.NotEqual(IntegrationStatus.Installed, core.Integrations.View(checkable).Status);
        Assert.Equal(IntegrationStatus.Installed, core.Integrations.View(uncheckable).Status);
    }

    [Fact]
    public async Task An_npm_tool_installs_from_its_pinned_lock_into_its_own_folder_and_its_command_is_found()
    {
        using var box = new Sandbox("managed-npm");
        if (box.Platform.FindExecutable("npm") is null) return;
        var core = box.Core();
        var (manifest, lockJson) = await PinnedInstallTests.NpmFixtureAsync(box);
        var entry = Entry("demo-npm", npm: ["trexdemo-cli"], executable: "trexdemo-cli");

        var runtimes = new ManagedRuntimes(box.Platform, new ProcessRunner(box.Platform));
        await runtimes.NpmInstallAsync(entry.Id, manifest, lockJson, _ => { }, default);
        IntegrationProbe.Invalidate();
        if (box.Platform is Trex.Core.Platform.PlatformServiceBase local) local.RefreshSearchPath();
        var found = core.Integrations.Recheck(entry);
        Assert.NotNull(found);
        Assert.StartsWith(ManagedRuntimes.NpmPrefix(box.Home, entry.Id), found, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(IntegrationStatus.Installed, core.Integrations.View(entry).Status);
    }

    [Fact]
    public void Skills_count_as_installed_when_folders_of_that_repository_are_registered()
    {
        using var box = new Sandbox("managed-skill-probe");
        var entry = new IntegrationEntry { Id = "demo-skills", Name = "Demo skills", Repository = "owner/repo", Category = "Test", Kind = IntegrationKind.AgentPlugin, Description = "fixture", License = "MIT",
            Install = IntegrationInstall.Command, SkillFolders = ["skills/a", "skills/b"] };
        Directory.CreateDirectory(box.Platform.Paths.Skills);
        var registry = Path.Combine(box.Platform.Paths.Skills, "installed.json");
        static string Skill(string path) => "{\"id\":\"s-" + path.Replace('/', '-') + "\",\"manifest\":{\"source\":{\"repository\":\"owner/repo\",\"base_path\":\"" + path + "\"}}}";
        File.WriteAllText(registry, "[" + Skill("skills/a") + "]");
        // One registered folder is enough: a listed folder with no SKILL.md must never turn a good install into a failure.
        Assert.True(IntegrationProbe.SkillsRegistered(box.Platform, entry));
        File.WriteAllText(registry, "[" + Skill("skills/a") + "," + Skill("skills/b") + "]");
        Assert.True(IntegrationProbe.SkillsRegistered(box.Platform, entry));
        Assert.NotNull(IntegrationProbe.Detect(box.Platform, entry));
        File.WriteAllText(registry, "[" + Skill("skills/a").Replace("owner/repo", "someone/else") + "," + Skill("skills/b").Replace("owner/repo", "someone/else") + "]");
        Assert.False(IntegrationProbe.SkillsRegistered(box.Platform, entry));
    }

    [Fact]
    public void Everything_T_Rex_can_install_by_itself_offers_Install_not_a_guide()
    {
        // Tools, MCP servers and skills with a programmatic route are managed. Only heavy desktop apps and GPU engines keep a guide.
        foreach (var id in new[] { "moviepy", "piper-tts", "editly", "remotion", "remotion-skills", "kinocut", "cc-blender-skill", "imagemagick", "espeak-ng", "blender-mcp" })
        {
            var entry = IntegrationCatalog.Get(id)!;
            Assert.True(entry.Managed, id + " must be installed by T-Rex");
            Assert.Equal(IntegrationInstall.Command, entry.Install);
            Assert.True(entry.Probeable, id + " must be checkable, so Install can verify it");
        }
        // agent-reach: the PyPI package of that name is a different project, so its upstream guide is the only safe route.
        foreach (var id in new[] { "comfyui", "voicestudio", "kokoro", "agent-reach" })
            Assert.Equal(IntegrationInstall.Guided, IntegrationCatalog.Get(id)!.Install);
        // Python tools install into the managed environment, never with --user into whatever python happens to be first.
        Assert.All(IntegrationCatalog.All.Where(entry => entry.PipPackage.Length > 0), entry => Assert.Empty(entry.InstallArguments));
    }
}
