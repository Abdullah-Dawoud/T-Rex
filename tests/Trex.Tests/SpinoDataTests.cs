using System.Text.Json.Nodes;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino: Spino's contacts, tasks and routines, in the same files spino-tools reads.</summary>
public sealed class SpinoDataTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "spino-data-" + Guid.NewGuid().ToString("N"));
    private SpinoData Data => new(_folder);

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public void Contacts_are_written_in_spino_tools_format()
    {
        var saved = Data.SaveContact(new SpinoContact("", " Test Mother ", ["ماما", "ماما", " "], [], ["+201001234567"], [], ""));
        Assert.StartsWith("contact_", saved.Id);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "contacts.json")))!;
        var contact = json["contacts"]![0]!;
        Assert.Equal("Test Mother", (string?)contact["full_name"]);
        Assert.Equal("ماما", (string?)contact["aliases"]![0]);
        Assert.Single(contact["aliases"]!.AsArray());
        Assert.Equal("+201001234567", (string?)contact["whatsapp"]![0]);
        Assert.Contains("ماما", File.ReadAllText(Path.Combine(_folder, "contacts.json"))); // readable, not \u escapes
    }

    [Fact]
    public void Contacts_written_by_spino_tools_are_read_with_the_default_number_first()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "contacts.json"),
            """{"contacts":[{"id":"c1","full_name":"P","aliases":["x"],"whatsapp":[{"value":"+1"},{"value":"+2","default":true}],"phones":["+3"],"emails":[],"notes":"n"}]}""");
        var contact = Assert.Single(Data.Contacts());
        Assert.Equal(["+2", "+1"], contact.WhatsApp);
        Assert.Equal("n", contact.Notes);
    }

    [Fact]
    public void Editing_keeps_the_place_and_id_and_delete_removes()
    {
        var first = Data.SaveContact(new SpinoContact("", "A", [], [], [], [], ""));
        Data.SaveContact(new SpinoContact("", "B", [], [], [], [], ""));
        Data.SaveContact(first with { FullName = "A2" });
        Assert.Equal(["A2", "B"], Data.Contacts().Select(c => c.FullName));
        Assert.True(Data.DeleteContact(first.Id));
        Assert.False(Data.DeleteContact(first.Id));
        Assert.Equal(["B"], Data.Contacts().Select(c => c.FullName));
    }

    [Fact]
    public void A_contact_needs_a_name()
    {
        Assert.Throws<ArgumentException>(() => Data.SaveContact(new SpinoContact("", "  ", [], [], [], [], "")));
    }

    [Fact]
    public void Tasks_add_complete_and_delete_and_future_ones_wait()
    {
        var today = new DateOnly(2026, 12, 19);
        var task = Data.AddTask("اشتري عيش", today);
        Data.SetTaskDone(task.Id, true);
        Assert.True(Assert.Single(Data.DueTasks(today)).Done);
        Directory.CreateDirectory(_folder);
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "daily_planner.json")))!;
        root["today_tasks"]!.AsArray().Add(new JsonObject { ["id"] = 9, ["task"] = "later", ["status"] = "pending", ["scheduled_date"] = "2026-12-25" });
        File.WriteAllText(Path.Combine(_folder, "daily_planner.json"), root.ToJsonString());
        Assert.Single(Data.DueTasks(today));
        Assert.Equal(2, Data.Tasks().Count);
        Data.DeleteTask(task.Id);
        Assert.Equal([9], Data.Tasks().Select(t => t.Id));
    }

    [Fact]
    public void Routines_are_saved_as_spoken_steps_and_old_tool_steps_read_as_words()
    {
        Data.SaveRoutine(new SpinoRoutine("الصبح", "", ["افتح كروم", " ", "ابعت لماما صباح الخير"]));
        var routine = Assert.Single(Data.Routines());
        Assert.Equal(["افتح كروم", "ابعت لماما صباح الخير"], routine.Steps);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "routines.json")))!;
        Assert.Equal("words", (string?)json["الصبح"]!["steps"]![0]!["tool"]);

        File.WriteAllText(Path.Combine(_folder, "routines.json"),
            """{"old":{"description":"","steps":[{"tool":"open_app","args":{"name":"chrome"}},{"tool":"whatsapp_draft","args":{"contact":"ماما","text":"هاي"}}]}}""");
        Assert.Equal(["افتح chrome", "ابعت لماما هاي"], Assert.Single(Data.Routines()).Steps);
    }

    [Fact]
    public void Renaming_a_routine_replaces_the_old_one()
    {
        Data.SaveRoutine(new SpinoRoutine("a", "", ["افتح كروم"]));
        Data.SaveRoutine(new SpinoRoutine("b", "", ["افتح كروم"]), previousName: "a");
        Assert.Equal(["b"], Data.Routines().Select(r => r.Name));
        Assert.Throws<ArgumentException>(() => Data.SaveRoutine(new SpinoRoutine("c", "", [" "])));
        Assert.True(Data.DeleteRoutine("b"));
    }

    [Fact]
    public void A_damaged_file_reads_as_empty_instead_of_failing()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "contacts.json"), "{broken");
        Assert.Empty(Data.Contacts());
    }

    [Fact]
    public void The_folder_matches_spino_tools()
    {
        Assert.Equal("X", SpinoData.DefaultFolder(name => name == "SPINO_DATA_DIR" ? "X" : null));
        Func<string, string?> env = name => name == "APPDATA" ? "A" : name == "HOME" ? "H" : null;
        var (current, earlier) = OperatingSystem.IsWindows()
            ? (Path.Combine("A", "Trex", "Spino"), Path.Combine("A", "Turbino", "Spino"))
            : (Path.Combine("H", ".local", "share", "trex", "spino"), Path.Combine("H", ".local", "share", "turbino", "spino"));
        Assert.Equal(current, SpinoData.DefaultFolder(env, _ => false));
        // What an earlier build (Turbino) saved stays in use until the new folder exists.
        Assert.Equal(earlier, SpinoData.DefaultFolder(env, path => path == earlier));
        Assert.Equal(current, SpinoData.DefaultFolder(env, _ => true));
    }
}
