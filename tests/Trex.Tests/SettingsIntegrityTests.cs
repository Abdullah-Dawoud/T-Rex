using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Sessions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Settings, their grants, and what retention does at start-up. An import replaced the live profile without checking that the previous one
/// was backed up first, and start-up retention deleted history without saying how many sessions it removed or what happened when the
/// settings could not be read at all.
/// </summary>
public sealed class SettingsIntegrityTests
{
    [Fact]
    public void An_import_that_cannot_back_up_the_current_settings_fails_and_changes_nothing()
    {
        using var box = new Sandbox("settings-import-backup");
        var store = new SettingsStore(box.Platform.Paths);
        var settings = store.Load();
        settings.Theme = ThemeChoice.Dark;
        store.Save(settings);
        var export = Path.Combine(box.Root, "export.json");
        store.ExportTo(export, includeProjects: false);
        // The export asks for a different theme, so a completed import is visible.
        var node = JsonNode.Parse(File.ReadAllText(export))!;
        node["settings"]!["theme"] = "light";
        File.WriteAllText(export, node.ToJsonString());
        // A file where the backup folder belongs: the pre-import backup cannot be created.
        var backups = box.Platform.Paths.Backups;
        if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(backups)!);
        File.WriteAllText(backups, "not a folder");

        // An import is previewed and then applied; it must fail loudly instead of replacing the profile when the previous settings
        // could not be backed up first. Which of the two steps refuses is the store's business, so the test only requires that one does.
        var failure = Record.Exception(() =>
        {
            var preview = store.PreviewImport(export, false);
            store.ApplyImport(preview);
        });

        Assert.NotNull(failure);
        // The live profile still holds the settings the failed import would have replaced.
        Assert.Equal(ThemeChoice.Dark, new SettingsStore(box.Platform.Paths).Load().Theme);
    }

    [Fact]
    public void Recovery_grants_survive_a_save_and_a_load()
    {
        using var box = new Sandbox("settings-grants");
        var store = new SettingsStore(box.Platform.Paths);
        var settings = store.Load();
        settings.Recovery.Grants.Add(new RecoveryGrant
        {
            Project = box.Project,
            Destination = new RecoveryDestination("codex", "account", "https://example.invalid", "Auto", Trex.Core.Agents.PrivacyKind.Cloud),
            Operations = [RecoveryOperation.ReadOnly, RecoveryOperation.Write],
            MaximumAdditionalRuns = 3,
        });
        store.Save(settings);

        var grant = Assert.Single(new SettingsStore(box.Platform.Paths).Load().Recovery.Grants);

        Assert.Equal(box.Project, grant.Project);
        Assert.Equal(3, grant.MaximumAdditionalRuns);
        Assert.Equal([RecoveryOperation.ReadOnly, RecoveryOperation.Write], grant.Operations);
        Assert.Equal("codex", grant.Destination!.Agent);
        Assert.Equal("https://example.invalid", grant.Destination.Endpoint);
    }

    [Fact]
    public void An_invalid_grant_is_kept_in_the_file_and_the_policy_starts_without_grants()
    {
        using var box = new Sandbox("settings-invalid-grant");
        var paths = box.Platform.Paths;
        var node = JsonNode.Parse(JsonSerializer.Serialize(new TrexSettings(), Json.Options))!.AsObject();
        node["recovery"] = JsonNode.Parse("""
            {"mode":"ask_before_switching","grants":[{"project":"x","destination":{"agent":"codex","account":"a","endpoint":"https://example.invalid","model":"m","privacy":"cloud"},"operations":["read_only"],"maximum_additional_runs":99}]}
            """);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Settings)!);
        File.WriteAllText(paths.Settings, node.ToJsonString());

        var store = new SettingsStore(paths);
        var loaded = store.Load();

        Assert.Empty(loaded.Recovery.Grants);
        Assert.Contains(store.LoadIssues, issue => issue.Contains("preserved"));
        // "Preserved" has to mean the file still carries it after the next save, or the grant is gone for good.
        store.Save(loaded);
        Assert.Contains("invalid_recovery_policy", File.ReadAllText(paths.Settings));
    }

    [Fact]
    public void Start_up_retention_says_how_many_sessions_it_removed()
    {
        using var box = new Sandbox("startup-retention-report");
        var first = box.Core();
        first.SettingsStore.Save(first.Settings);
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var expired = new Session { Request = "old", Status = SessionStatus.Complete };
        Assert.True(store.Save(expired));
        SessionRetentionTests.SetIndexTimes(box.Platform.Paths.Sessions, expired.Id, DateTimeOffset.UtcNow.AddDays(-200));

        var second = box.Core();

        Assert.DoesNotContain(second.Sessions.List(), item => item.Id == expired.Id);
        Assert.Contains(second.StartupNotices, notice => notice.Contains("removed by the retention setting"));
    }

    [Fact]
    public void Start_up_retention_does_not_run_on_defaults_after_a_damaged_settings_file()
    {
        using var box = new Sandbox("startup-retention-damaged");
        var store = new SessionStore(box.Platform.Paths.Sessions);
        var expired = new Session { Request = "old", Status = SessionStatus.Complete };
        Assert.True(store.Save(expired));
        SessionRetentionTests.SetIndexTimes(box.Platform.Paths.Sessions, expired.Id, DateTimeOffset.UtcNow.AddDays(-200));
        Directory.CreateDirectory(Path.GetDirectoryName(box.Platform.Paths.Settings)!);
        File.WriteAllText(box.Platform.Paths.Settings, "{ damaged");

        var core = box.Core();

        // The defaults that replace a damaged file are not the user's retention choice, so they delete nothing.
        Assert.Contains(core.Sessions.List(), item => item.Id == expired.Id);
        Assert.Contains(core.StartupNotices, notice => notice.Contains("cleanup was skipped"));
    }
}
