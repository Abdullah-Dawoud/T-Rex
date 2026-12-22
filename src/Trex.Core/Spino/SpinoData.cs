using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trex.Core.Spino;

/// <summary>
/// A saved contact. Numbers are kept with their country code (+20...). A WhatsApp username can stand in for a number: Spino then finds
/// the chat by searching the username in WhatsApp.
/// </summary>
public sealed record SpinoContact(string Id, string FullName, IReadOnlyList<string> Aliases, IReadOnlyList<string> Phones,
    IReadOnlyList<string> WhatsApp, IReadOnlyList<string> Emails, string Notes)
{
    public IReadOnlyList<string> Usernames { get; init; } = [];
}

/// <summary>One task on today's list.</summary>
public sealed record SpinoTask(int Id, string Text, bool Done, string ScheduledDate);

/// <summary>A routine: named steps that run with one command. Each step is a sentence Spino understands.</summary>
public sealed record SpinoRoutine(string Name, string Description, IReadOnlyList<string> Steps);

/// <summary>
/// The person's own Spino data: contacts, today's tasks and routines. It lives only on this computer, in the same files spino-tools
/// reads (%APPDATA%\Trex\Spino on Windows), never in a repository. Writes replace the file in one step, so a reader never sees half of it.
/// </summary>
public sealed class SpinoData(string folder)
{
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Lock Gate = new();

    public string Folder { get; } = folder;

    /// <summary>
    /// The folder spino-tools uses: SPINO_DATA_DIR, else %APPDATA%\Trex\Spino (~/.local/share/trex/spino elsewhere). The folder an
    /// earlier build used (Turbino\Spino) is kept in use while the new one doesn't exist, so nobody loses their contacts, tasks or
    /// routines; spino-tools picks the same way.
    /// </summary>
    public static string DefaultFolder(Func<string, string?>? environment = null, Func<string, bool>? exists = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        exists ??= Directory.Exists;
        if (environment("SPINO_DATA_DIR") is { Length: > 0 } custom) return custom;
        var (current, earlier) = Folders(environment);
        return !exists(current) && exists(earlier) ? earlier : current;
    }

    /// <summary>
    /// Moves what an earlier build kept under its old name (Turbino) to the T-Rex folder, once: only when the new folder doesn't exist yet,
    /// in one step, so it is either all there or all still in the old place (which stays in use until the move works).
    /// </summary>
    public static bool MoveEarlierFolder(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (environment("SPINO_DATA_DIR") is { Length: > 0 }) return false;
        var (current, earlier) = Folders(environment);
        try
        {
            if (Directory.Exists(current) || !Directory.Exists(earlier)) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(current)!);
            Directory.Move(earlier, current);
            var parent = Path.GetDirectoryName(earlier)!;
            if (!Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Directory.Exists(current) && !Directory.Exists(earlier); }
    }

    private static (string Current, string Earlier) Folders(Func<string, string?> environment)
    {
        string current, earlier;
        if (OperatingSystem.IsWindows())
        {
            var appData = environment("APPDATA") is { Length: > 0 } a ? a : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            (current, earlier) = (Path.Combine(appData, "Trex", "Spino"), Path.Combine(appData, "Turbino", "Spino"));
        }
        else
        {
            var home = environment("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var data = environment("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "share");
            (current, earlier) = (Path.Combine(data, "trex", "spino"), Path.Combine(data, "turbino", "spino"));
        }
        return (current, earlier);
    }

    // ── contacts ────────────────────────────────────────────────────────

    public IReadOnlyList<SpinoContact> Contacts()
    {
        var list = new List<SpinoContact>();
        if (Read("contacts.json") is JsonObject root && root["contacts"] is JsonArray array)
            foreach (var node in array.OfType<JsonObject>())
                list.Add(new SpinoContact(Str(node["id"]), Str(node["full_name"]), Strings(node["aliases"]), Numbers(node["phones"]),
                    Numbers(node["whatsapp"]), Numbers(node["emails"]), Str(node["notes"])) { Usernames = Strings(node["usernames"]) });
        return list;
    }

    /// <summary>Adds the contact, or replaces the one with the same id. Returns the saved contact (with an id).</summary>
    public SpinoContact SaveContact(SpinoContact contact)
    {
        if (string.IsNullOrWhiteSpace(contact.FullName)) throw new ArgumentException("A contact needs a name.");
        var saved = contact with
        {
            Id = string.IsNullOrEmpty(contact.Id) ? "contact_" + Guid.NewGuid().ToString("N")[..8] : contact.Id,
            FullName = contact.FullName.Trim(),
            Aliases = Clean(contact.Aliases), Phones = Clean(contact.Phones), WhatsApp = Clean(contact.WhatsApp), Emails = Clean(contact.Emails),
            Usernames = Clean(contact.Usernames.Select(name => name.Trim().TrimStart('@')).ToList()),
        };
        lock (Gate)
        {
            var all = Contacts().ToList();
            var index = all.FindIndex(existing => existing.Id == saved.Id);
            if (index >= 0) all[index] = saved; else all.Add(saved);
            WriteContacts(all);
        }
        return saved;
    }

    public bool DeleteContact(string id)
    {
        lock (Gate)
        {
            var all = Contacts().ToList();
            if (all.RemoveAll(contact => contact.Id == id) == 0) return false;
            WriteContacts(all);
            return true;
        }
    }

    private void WriteContacts(IEnumerable<SpinoContact> contacts) => Save("contacts.json", new JsonObject
    {
        ["contacts"] = new JsonArray(contacts.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["full_name"] = c.FullName, ["aliases"] = Array(c.Aliases), ["phones"] = Array(c.Phones),
            ["whatsapp"] = Array(c.WhatsApp), ["usernames"] = Array(c.Usernames), ["emails"] = Array(c.Emails), ["notes"] = c.Notes,
        }).ToArray()),
    });

    // ── today's tasks ───────────────────────────────────────────────────

    public IReadOnlyList<SpinoTask> Tasks()
    {
        var list = new List<SpinoTask>();
        if (Read("daily_planner.json") is JsonObject root && root["today_tasks"] is JsonArray array)
            foreach (var node in array.OfType<JsonObject>())
                if (node["id"] is JsonValue id && id.TryGetValue<int>(out var number))
                    list.Add(new SpinoTask(number, Str(node["task"]), Str(node["status"]) == "done", Str(node["scheduled_date"])));
        return list;
    }

    /// <summary>Tasks for today and overdue ones, as Spino reads them out.</summary>
    public IReadOnlyList<SpinoTask> DueTasks(DateOnly today) =>
        Tasks().Where(task => !DateOnly.TryParse(task.ScheduledDate, out var date) || date <= today).ToList();

    public SpinoTask AddTask(string text, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A task needs words.");
        lock (Gate)
        {
            var root = Read("daily_planner.json") as JsonObject ?? new JsonObject();
            var array = root["today_tasks"] as JsonArray ?? [];
            var id = array.OfType<JsonObject>().Select(node => node["id"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
            array.Add(new JsonObject
            {
                ["id"] = id, ["task"] = text.Trim(), ["status"] = "pending", ["scheduled_date"] = today.ToString("yyyy-MM-dd"),
                ["created_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            });
            root["today_tasks"] = array;
            Save("daily_planner.json", root);
            return new SpinoTask(id, text.Trim(), false, today.ToString("yyyy-MM-dd"));
        }
    }

    public void SetTaskDone(int id, bool done) => EditTask(id, node => node["status"] = done ? "done" : "pending");

    /// <summary>Moves a task to another day (the planner's "later").</summary>
    public void MoveTask(int id, DateOnly day) => EditTask(id, node => node["scheduled_date"] = day.ToString("yyyy-MM-dd"));

    public void RenameTask(int id, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        EditTask(id, node => node["task"] = text.Trim());
    }

    public void DeleteTask(int id)
    {
        lock (Gate)
        {
            if (Read("daily_planner.json") is not JsonObject root || root["today_tasks"] is not JsonArray array) return;
            foreach (var node in array.OfType<JsonObject>().Where(node => node["id"] is JsonValue v && v.TryGetValue<int>(out var n) && n == id).ToList())
                array.Remove(node);
            Save("daily_planner.json", root);
        }
    }

    private void EditTask(int id, Action<JsonObject> edit)
    {
        lock (Gate)
        {
            if (Read("daily_planner.json") is not JsonObject root || root["today_tasks"] is not JsonArray array) return;
            foreach (var node in array.OfType<JsonObject>())
                if (node["id"] is JsonValue v && v.TryGetValue<int>(out var n) && n == id) edit(node);
            Save("daily_planner.json", root);
        }
    }

    // ── routines ────────────────────────────────────────────────────────

    public IReadOnlyList<SpinoRoutine> Routines()
    {
        var list = new List<SpinoRoutine>();
        if (Read("routines.json") is JsonObject root)
            foreach (var (name, value) in root)
                if (value is JsonObject routine)
                    list.Add(new SpinoRoutine(name, Str(routine["description"]),
                        (routine["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(StepText).Where(text => text.Length > 0).ToList()));
        return list.OrderBy(routine => routine.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Saves a routine whose steps are the person's own words; Spino's model works out each one when the routine runs.</summary>
    public SpinoRoutine SaveRoutine(SpinoRoutine routine, string? previousName = null)
    {
        var name = routine.Name.Trim();
        if (name.Length is 0 or > 80) throw new ArgumentException("Give the routine a name of 1 to 80 characters.");
        var steps = Clean(routine.Steps);
        if (steps.Count is 0 or > 30) throw new ArgumentException("A routine needs 1 to 30 steps.");
        lock (Gate)
        {
            var root = Read("routines.json") as JsonObject ?? new JsonObject();
            if (previousName is { Length: > 0 } && previousName != name) root.Remove(previousName);
            root[name] = new JsonObject
            {
                ["description"] = routine.Description.Trim(),
                ["steps"] = new JsonArray(steps.Select(step => (JsonNode)new JsonObject { ["tool"] = "words", ["args"] = new JsonObject { ["text"] = step } }).ToArray()),
            };
            Save("routines.json", root);
        }
        return new SpinoRoutine(name, routine.Description.Trim(), steps);
    }

    public bool DeleteRoutine(string name)
    {
        lock (Gate)
        {
            if (Read("routines.json") is not JsonObject root || !root.Remove(name)) return false;
            Save("routines.json", root);
            return true;
        }
    }

    /// <summary>A step as words: a spoken command, or a readable form of an older tool step.</summary>
    private static string StepText(JsonObject step)
    {
        var tool = Str(step["tool"]);
        var args = step["args"] as JsonObject;
        string Arg(string key) => args is null ? "" : Str(args[key]);
        return tool switch
        {
            "words" or "spino_command" => Arg("text"),
            "open_app" => "افتح " + Arg("name"),
            "close_app" => "اقفل " + Arg("name"),
            "open_folder" => "افتح " + Arg("name"),
            "open_url" => "افتح " + Arg("url"),
            "whatsapp_draft" => "ابعت ل" + Arg("contact") + " " + Arg("text"),
            "planner_add" => "ضيف مهمة " + string.Join("، ", (args?["tasks"] as JsonArray ?? []).Select(Str)),
            "planner_list" => "ايه مهامي",
            _ => tool,
        };
    }

    // ── files ───────────────────────────────────────────────────────────

    private JsonNode? Read(string name)
    {
        var path = Path.Combine(Folder, name);
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void Save(string name, JsonNode value)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        var temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        File.WriteAllText(temp, value.ToJsonString(Write));
        File.Move(temp, path, overwrite: true);
    }

    private static string Str(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static List<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(Str).Where(s => s.Length > 0).ToList();

    /// <summary>Numbers saved as text, or as {"value": ..., "default": true}; the default one comes first.</summary>
    private static List<string> Numbers(JsonNode? node)
    {
        var items = new List<(string Value, bool Default)>();
        foreach (var item in node as JsonArray ?? [])
        {
            if (item is JsonObject entry) items.Add((Str(entry["value"]), entry["default"] is JsonValue d && d.TryGetValue<bool>(out var isDefault) && isDefault));
            else items.Add((Str(item), false));
        }
        return items.Where(i => i.Value.Length > 0).OrderByDescending(i => i.Default).Select(i => i.Value).ToList();
    }

    private static List<string> Clean(IEnumerable<string> values) =>
        values.Select(v => (v ?? "").Trim()).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    private static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
}
