using Trex.Core.Memory;
using Trex.Core.Settings;
using Microsoft.Data.Sqlite;

namespace Trex.Tests;

public sealed class ProfessionalMigrationSafetyTests
{
    [Fact]
    public void Newer_settings_cannot_be_silently_downgraded_by_a_normal_save()
    {
        using var box = new Sandbox();
        const string original = "{\"schema_version\":900,\"future_option\":{\"keep\":true}}";
        File.WriteAllText(box.Platform.Paths.Settings, original);
        var owner = new SettingsStore(box.Platform.Paths); var loaded = owner.Load();
        Assert.Throws<InvalidOperationException>(() => owner.Save(loaded));
        Assert.Equal(original, File.ReadAllText(box.Platform.Paths.Settings));
    }

    [Fact]
    public void Version_seven_settings_are_backed_up_and_keep_existing_choices()
    {
        using var box = new Sandbox();
        const string original = "{\"schema_version\":7,\"leader\":\"antigravity\",\"active_job_team\":\"software-builder\",\"team_skills\":{\"software-builder\":[\"existing\"]},\"future_option\":true}";
        File.WriteAllText(box.Platform.Paths.Settings, original);
        var owner = new SettingsStore(box.Platform.Paths); var loaded = owner.Load();
        Assert.Equal(8, loaded.SchemaVersion); Assert.Equal("antigravity", loaded.Leader);
        Assert.Equal("existing", Assert.Single(loaded.TeamSkills["software-builder"]));
        Assert.Contains("future_option", File.ReadAllText(box.Platform.Paths.Settings));
        Assert.Contains(Directory.EnumerateFiles(box.Platform.Paths.Backups, "settings.json", SearchOption.AllDirectories), path => File.ReadAllText(path) == original);
    }

    [Fact]
    public void Memory_upgrade_retains_a_readable_pre_migration_backup()
    {
        using var box = new Sandbox(); var file = Path.Combine(box.Home, "memory.db");
        var store = new MemoryStore(file); var grant = MemoryGrant.User(store.Project(box.Project).Id);
        store.Record(grant, new() { Content = "Retain source evidence", Source = new("user", "s", "User") });
        using (var connection = new SqliteConnection("Data Source=" + file + ";Pooling=False"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE memory_sources; DROP TABLE memory_snapshots; PRAGMA user_version=2;"; command.ExecuteNonQuery();
        }
        Assert.Single(new MemoryStore(file).Search(grant, "source evidence"));
        var backup = Assert.Single(Directory.GetFiles(box.Home, "memory.db.before-schema-3-*.db"));
        using var saved = new SqliteConnection("Data Source=" + backup + ";Mode=ReadOnly;Pooling=False"); saved.Open();
        using var version = saved.CreateCommand(); version.CommandText = "PRAGMA user_version";
        Assert.Equal(2L, version.ExecuteScalar());
    }
}
