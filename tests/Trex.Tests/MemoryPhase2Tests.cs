using System.Reflection;
using Trex.Core.Memory;
using Microsoft.Data.Sqlite;

namespace Trex.Tests;

public sealed class MemoryPhase2Tests
{
    [Fact]
    public void Schema_one_migrates_preserving_canonical_data_and_can_restore_old_backup()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Home, "old.db");
        using (var c = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = (string)typeof(MemoryStore).GetField("Schema", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO projects VALUES('old-project','old-path','Old'); PRAGMA user_version=1";
            cmd.ExecuteNonQuery();
        }
        var original = File.ReadAllBytes(path);
        var backup = Path.Combine(box.Home, "old-backup.db"); File.WriteAllBytes(backup, original);
        var store = new MemoryStore(path);
        Assert.Contains(store.Projects(), p => p.Id == "old-project");
        using (var c = store.Open())
        {
            Assert.Equal((long)MemoryStore.SchemaVersion, MemoryStore.Scalar(c, "PRAGMA user_version"));
            Assert.Equal(1L, MemoryStore.Scalar(c, "SELECT count(*) FROM sqlite_master WHERE name='semantic_vectors'"));
        }
        store.Restore(backup);
        Assert.Contains(store.Projects(), p => p.Id == "old-project");
        Assert.Equal(original, File.ReadAllBytes(backup));
    }

    [Fact]
    public void Foreign_version_one_database_is_refused_without_mutation()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Home, "foreign.db");
        using (var c = new SqliteConnection("Data Source=" + path))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE foreign_data(value TEXT); PRAGMA user_version=1"; cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new MemoryStore(path).Projects());
        using var check = new SqliteConnection("Data Source=" + path); check.Open();
        Assert.Equal(1L, MemoryStore.Scalar(check, "PRAGMA user_version"));
        Assert.Equal(0L, MemoryStore.Scalar(check, "SELECT count(*) FROM sqlite_master WHERE name='semantic_vectors'"));
    }
}
