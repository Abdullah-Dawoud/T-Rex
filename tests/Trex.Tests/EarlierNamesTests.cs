using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// What versions before 3.1 saved under the earlier name (settings, chats, snapshots, imported history, start entries) still opens, and the
/// next save carries T-Rex's own names.
/// </summary>
public sealed class EarlierNamesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Settings_saved_by_an_earlier_version_keep_the_choices_made_for_the_models_agent()
    {
        using var box = new Sandbox("earlier-settings");
        var store = new SettingsStore(box.Platform.Paths);
        var settings = new TrexSettings { FirstRunComplete = true };
        settings.AgentOptions["trex-models"] = new AgentOptions { ProviderId = "omniroute", Model = "auto", CustomModel = true };
        settings.EnabledAgents = ["codex", "trex-models"];
        store.Save(settings);
        var file = box.Platform.Paths.Settings;
        File.WriteAllText(file, File.ReadAllText(file).Replace("trex-models", "agex-models"));

        var loaded = new SettingsStore(box.Platform.Paths).Load();
        Assert.Equal("omniroute", loaded.AgentOptions["trex-models"].ProviderId);
        Assert.Equal(["codex", "trex-models"], loaded.EnabledAgents);
        Assert.DoesNotContain("agex-models", loaded.AgentOptions.Keys);
        store.Save(loaded);
        Assert.DoesNotContain("agex", File.ReadAllText(file));
    }

    [Fact]
    public void Settings_with_both_names_open_because_an_earlier_version_can_run_again_after_this_one()
    {
        using var box = new Sandbox("earlier-both");
        Directory.CreateDirectory(Path.GetDirectoryName(box.Platform.Paths.Settings)!);
        File.WriteAllText(box.Platform.Paths.Settings, """
            {"schema_version": SCHEMA, "first_run_complete": true, "theme": "dark",
             "agent_options": {"trex-models": {"model": "one"}, "codex": {"model": "kept"}, "agex-models": {"model": "two"}}}
            """.Replace("SCHEMA", TrexSettings.CurrentSchema.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var store = new SettingsStore(box.Platform.Paths);
        var loaded = store.Load();
        Assert.Empty(store.LoadIssues);
        Assert.Equal(ThemeChoice.Dark, loaded.Theme);
        Assert.Equal("kept", loaded.AgentOptions["codex"].Model);
        Assert.Contains(loaded.AgentOptions["trex-models"].Model, new[] { "one", "two" });
    }

    [Fact]
    public void A_project_and_a_chat_saved_by_an_earlier_version_name_the_models_agent_as_it_is_called_now()
    {
        using var box = new Sandbox("earlier-chat");
        var store = new SettingsStore(box.Platform.Paths);
        store.SaveProject(new ProjectProfile { Path = box.Project, Name = "p", PreferredAgents = ["trex-models"] });
        var profile = Assert.Single(Directory.GetFiles(box.Platform.Paths.Projects, "*.json"));
        File.WriteAllText(profile, File.ReadAllText(profile).Replace("trex-models", "agex-models"));
        Assert.Equal(["trex-models"], store.LoadProject(box.Project).PreferredAgents);

        var sessions = new SessionStore(box.Platform.Paths.Sessions);
        var session = new Session { Id = "20261201-090000-abcdef", Project = box.Project, Title = "t", Status = SessionStatus.Complete };
        session.Tasks.Add(new TaskItem { Id = "a", Title = "a", Agent = "trex-models" });
        sessions.Save(session);
        foreach (var file in Directory.EnumerateFiles(box.Platform.Paths.Sessions, "*.json", SearchOption.AllDirectories))
            File.WriteAllText(file, File.ReadAllText(file).Replace("trex-models", "agex-models"));
        Assert.Equal("trex-models", Assert.Single(new SessionStore(box.Platform.Paths.Sessions).Load(session.Id)!.Tasks).Agent);
    }

    [ToolFact("git")]
    public async Task A_snapshot_an_earlier_version_took_is_found_restored_and_swept()
    {
        using var box = new Sandbox("earlier-snapshot");
        var runner = new ProcessRunner(box.Platform);
        async Task<string> Git(params string[] args)
        {
            var result = await runner.RunAsync(new ProcessRequest { FileName = box.Platform.FindExecutable("git")!, Arguments = ["-C", box.Project, "-c", "user.name=t", "-c", "user.email=t@t", .. args], WorkingDirectory = box.Project });
            Assert.True(result.Succeeded, string.Join(' ', args) + ": " + result.Stderr);
            return result.Stdout.Trim();
        }
        await Git("init", "-q");
        var file = Path.Combine(box.Project, "keep.txt");
        File.WriteAllText(file, "original");
        await Git("add", "keep.txt");
        await Git("commit", "-q", "-m", "init");
        var git = new GitService(box.Platform, runner);
        const string session = "20261201-090000-abcdef";
        var current = await git.SnapshotAsync(box.Project, session);
        Assert.Equal("refs/trex/snapshots/" + session, current);
        const string earlier = "refs/agex/snapshots/" + session;
        await Git("update-ref", earlier, current!);
        Assert.Equal([earlier, current!], (await git.SnapshotRefsAsync(box.Project)).Order(StringComparer.Ordinal));

        File.WriteAllText(file, "changed by an agent");
        Assert.True((await git.RestoreAsync(box.Project, earlier)).Ok);
        Assert.Equal("original", File.ReadAllText(file));

        // The sweep knows both: the chat that owns them is gone, so both go. A branch of the user's is never one of ours.
        var store = new SessionStore(box.Platform.Paths.Sessions);
        store.Save(new Session { Id = "20261202-090000-abcdef", Project = box.Project, Title = "another chat", Status = SessionStatus.Complete });
        Assert.Equal((2, 0), await new SnapshotSweep(store, git).RunAsync());
        Assert.Empty(await git.SnapshotRefsAsync(box.Project));
        Assert.False(await git.DeleteSnapshotAsync(box.Project, "refs/heads/main"));
    }

    [Fact]
    public void A_chat_an_earlier_version_imported_is_shown_under_the_current_name_and_is_not_imported_twice()
    {
        using var box = new Sandbox("earlier-import");
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = MemoryGrant.User(store.Project(box.Project).Id);
        var ingestion = new MemoryIngestion(store);
        ImportedConversation Chat(string provider) => new(provider, "20261201-090000-abcdef", "Plan the invoice", T0, [new("m1", "user", "Decision: keep the ledger append-only.", T0)]);
        var earlier = ingestion.Import(grant, Chat("agex"));

        Assert.Equal(earlier, ingestion.Import(grant, Chat("trex")));
        Assert.Equal("trex", Assert.Single(ingestion.Search(grant, "ledger")).Provider);
        Assert.Equal("trex", ingestion.Get(grant, earlier)!.Provider);
        // Another chat gets an id of its own, and a chat from another program is never mistaken for one.
        Assert.NotEqual(earlier, ingestion.Import(grant, Chat("trex") with { OriginalId = "20261203-090000-abcdef" }));
        Assert.NotEqual(earlier, ingestion.Import(grant, Chat("codex")));
    }

    [LinuxFact]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public void The_start_entry_an_earlier_version_wrote_counts_and_is_replaced_by_the_next_choice()
    {
        using var box = new Sandbox("earlier-start");
        var previous = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(box.Root, "config"));
            var autostart = Directory.CreateDirectory(Path.Combine(box.Root, "config", "autostart")).FullName;
            File.WriteAllText(Path.Combine(autostart, "agex.desktop"), "[Desktop Entry]\n");
            var platform = new LinuxPlatformService(box.Platform.Paths);
            Assert.True(platform.IsStartWithSystemEnabled());
            platform.SetStartWithSystem(true, "/opt/trex/T-Rex");
            Assert.Equal(["trex.desktop"], Directory.EnumerateFiles(autostart).Select(Path.GetFileName));
            platform.SetStartWithSystem(false, "/opt/trex/T-Rex");
            Assert.False(platform.IsStartWithSystemEnabled());
        }
        finally { Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previous); }
    }

    [Fact]
    public void The_mac_app_and_its_start_entry_share_one_identifier()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Trex.slnx"))) root = root.Parent;
        Assert.Contains($"<key>CFBundleIdentifier</key><string>{TrexInfo.MacBundleId}</string>", File.ReadAllText(Path.Combine(root.FullName, "tools", "build-release.ps1")));
    }
}
