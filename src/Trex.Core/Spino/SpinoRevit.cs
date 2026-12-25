using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core.Connections;

namespace Trex.Core.Spino;

/// <summary>
/// Revit, from the inside: Spino sends it C# that builds and changes the model through Revit's own interface, in the open window, with no
/// mouse, no menus and no guessing where to press. A small helper that starts with Revit runs it (Spino/Revit/addin.txt); T-Rex
/// compiles that helper here for the Revit that is installed, after the person agreed to it once. Code and answers go through a folder in Spino's
/// own data that only this user can read; no port is opened.
/// </summary>
public sealed class SpinoRevit
{
    /// <summary>A Revit that is open with the helper in it.</summary>
    public sealed record Open(int Process, string Version, string Folder, string Runtime);

    private const string HelperId = "5E3C2F0B-6C0E-4D0F-9C55-2A7E1B8D4F61";
    private readonly string _box, _programs, _addins;
    private readonly Func<IReadOnlyList<AutodeskProduct>> _installed;
    private readonly Func<int, bool> _runs;
    private readonly string? _shared;

    /// <summary>How long Revit may leave a call lying there before whoever asked looks at why (a dialog, a tool in use).</summary>
    internal TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(1.5);

    public SpinoRevit(Func<IReadOnlyList<AutodeskProduct>> installed, string? data = null, string? programs = null, string? addins = null,
        Func<int, bool>? runs = null, string? shared = null)
    {
        _installed = installed;
        _box = Path.Combine(data ?? SpinoData.DefaultFolder(), "revit");
        _programs = programs ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Trex", "spino-revit");
        _addins = addins ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "Revit", "Addins");
        _runs = runs ?? IsRevit;
        _shared = shared;
    }

    public string Box => _box;

    /// <summary>The Revits on this computer that the helper fits (2021 and later).</summary>
    public IReadOnlyList<AutodeskProduct> Installed() => _installed().Where(product => product.Product == "revit" && int.TryParse(product.Year, out var year) && year >= 2021).ToList();

    public string Manifest(string year) => Path.Combine(_addins, year, "SpinoRevit.addin");

    /// <summary>Whether every Revit here starts with this T-Rex's helper.</summary>
    public bool IsSetUp()
    {
        try { return Installed() is { Count: > 0 } found && found.All(product => File.Exists(Manifest(product.Year)) && File.Exists(Helper(product.Year))
            && File.ReadAllText(Manifest(product.Year)).Contains(Escape(Helper(product.Year)), StringComparison.Ordinal)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>One folder per version of the helper: a Revit that is open keeps the file it started with.</summary>
    private string Helper(string year) => Path.Combine(_programs, year + "-" + Mark, "SpinoRevit.dll");

    private static readonly string Mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SpinoRevitCode.Resource("addin"))))[..10].ToLowerInvariant();

    /// <summary>Sets the helper up for every Revit here, for this user only. Null when it is, else why not.</summary>
    public string? SetUp()
    {
        Directory.CreateDirectory(_box);
        Platform.SecureFile.RestrictDirectory(_box);
        var problems = new List<string>();
        var done = 0;
        foreach (var product in Installed())
        {
            if (SpinoRevitCode.RuntimeFolder(product.InstallPath, _shared) is not { } runtime)
            { problems.Add($"{product.Name}: the .NET it runs on wasn't found."); continue; }
            var made = SpinoRevitCode.CompileHelper(product.InstallPath, runtime);
            if (made.Code is null) { problems.Add($"{product.Name}: {string.Join(" ", made.Problems.Take(2))}"); continue; }
            var file = Helper(product.Year);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file) || !File.ReadAllBytes(file).AsSpan().SequenceEqual(made.Code))
                try { File.WriteAllBytes(file, made.Code); }
                catch (IOException) when (File.Exists(file)) { } // an open Revit holds it: it is the same helper
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "box"), _box);
            Directory.CreateDirectory(Path.GetDirectoryName(Manifest(product.Year))!);
            File.WriteAllText(Manifest(product.Year),
                $"""
                <?xml version="1.0" encoding="utf-8"?>
                <RevitAddIns>
                  <AddIn Type="Application">
                    <Name>Spino (T-Rex)</Name>
                    <Assembly>{Escape(file)}</Assembly>
                    <AddInId>{HelperId}</AddInId>
                    <FullClassName>SpinoRevit.App</FullClassName>
                    <VendorId>TREX</VendorId>
                    <VendorDescription>T-Rex, github.com/abdalladawood00-arch</VendorDescription>
                  </AddIn>
                </RevitAddIns>
                """);
            done++;
        }
        return done > 0 && problems.Count == 0 ? null : problems.Count > 0 ? string.Join(" ", problems) : "Revit (2021 or later) wasn't found on this computer.";
    }

    /// <summary>Takes the helper out again.</summary>
    public void Remove()
    {
        foreach (var product in Installed()) File.Delete(Manifest(product.Year));
    }

    private static string Escape(string path) => System.Security.SecurityElement.Escape(path);

    /// <summary>The Revit that is open with the helper in it, or null.</summary>
    public Open? Ready()
    {
        try
        {
            var lines = File.ReadAllText(Path.Combine(_box, "ready")).Split('\n');
            return lines.Length >= 4 && int.TryParse(lines[0], out var process) && _runs(process) ? new(process, lines[1].Trim(), lines[2].Trim(), lines[3].Trim()) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a Revit is open at all, with the helper or without.</summary>
    public static bool IsOpen()
    {
        var found = Process.GetProcessesByName("Revit");
        try { return found.Length > 0; }
        finally { foreach (var process in found) process.Dispose(); }
    }

    private static bool IsRevit(int id)
    {
        try { using var process = Process.GetProcessById(id); return process.ProcessName.Equals("Revit", StringComparison.OrdinalIgnoreCase) && !process.HasExited; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static JsonElement Say(object value) => JsonSerializer.SerializeToElement(value);

    /// <summary>
    /// Runs C# in the open Revit and says what came of it. <paramref name="held"/> is asked when Revit doesn't take the code: a reason to
    /// give up, or null to go on waiting.
    /// </summary>
    public async Task<JsonElement> RunAsync(Open revit, string code, bool transaction, Func<Task<JsonElement?>> held, CancellationToken cancellationToken)
    {
        var made = SpinoRevitCode.Compile(code, revit.Folder, revit.Runtime);
        if (made.Code is null) return Say(new { ok = false, error = string.Join("\n", made.Problems), note = "Nothing was run. Correct it and call again.", revit = revit.Version });
        var name = Guid.NewGuid().ToString("N")[..12];
        var (going, waiting, done) = (Path.Combine(_box, name + ".tmp"), Path.Combine(_box, name + ".run"), Path.Combine(_box, name + ".done"));
        File.Delete(Path.Combine(_box, "stop"));
        using (var file = File.Create(going))
        {
            file.WriteByte(transaction ? (byte)1 : (byte)0);
            file.Write(BitConverter.GetBytes(made.Code.Length));
            file.Write(made.Code);
            file.Write(made.Lines);
        }
        File.Move(going, waiting);
        var clock = Stopwatch.StartNew();
        var look = Patience;
        try
        {
            while (!File.Exists(done))
            {
                await Task.Delay(15, cancellationToken).ConfigureAwait(false);
                if (clock.ElapsedMilliseconds % 500 < 16 && !_runs(revit.Process)) return Say(new { ok = false, error = "Revit was closed." });
                if (clock.Elapsed > TimeSpan.FromSeconds(200)) return Say(new { ok = false, error = "Revit is still working on it and gave no answer yet. Look at it with window_picture." });
                if (clock.Elapsed < look || !File.Exists(waiting)) continue;
                look = clock.Elapsed + TimeSpan.FromSeconds(3);
                if (await held().ConfigureAwait(false) is not { } reason) continue;
                if (Forget(waiting)) return reason; // not begun: it won't be later either
            }
            return Say(JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(done, cancellationToken).ConfigureAwait(false)));
        }
        catch (OperationCanceledException)
        {
            Halt();
            throw;
        }
        finally { Forget(waiting); Forget(done); }
    }

    /// <summary>The person stopped Spino: what runs in Revit for it ends and is undone, and what waits never begins.</summary>
    public void Halt()
    {
        try
        {
            if (!Directory.Exists(_box)) return;
            foreach (var waiting in Directory.GetFiles(_box, "*.run")) Forget(waiting);
            File.WriteAllText(Path.Combine(_box, "stop"), "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Forget(string file)
    {
        try { var there = File.Exists(file); File.Delete(file); return there; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Spino's tools with Revit's own interface added (<see cref="SpinoRevit"/>), on a computer that has Revit.</summary>
public sealed class SpinoRevitTools(ISpinoTools inner, SpinoRevit revit) : ISpinoTools
{
    public const string CodeTool = "revit_code";

    private readonly SpinoConsent _consent = new();

    /// <summary>How long a Revit that was just opened may take to be ready.</summary>
    internal TimeSpan StartLimit { get; set; } = TimeSpan.FromSeconds(110);
    internal Func<bool> RevitIsOpen { get; set; } = SpinoRevit.IsOpen;

    public void PersonSpoke() => _consent.PersonSpoke();

    public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
    {
        if (tool != CodeTool) return await inner.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        var args = arguments as JsonElement? ?? JsonSerializer.SerializeToElement(arguments);
        bool Flag(string name, bool usual) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : usual;
        var code = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("code", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? "" : "";
        if (code.Trim().Length == 0) return Answer(new { ok = false, error = "Give the C# to run in code." });
        if (SpinoWorkStyle.ByHand) return Answer(new { ok = false, error = "The person chose to watch it done by hand: use Revit's own buttons and shortcuts (click_control, press_keys)." });
        try
        {
            if (revit.Ready() is not { } open)
            {
                var (opened, problem) = await StartAsync(cancellationToken).ConfigureAwait(false);
                if (opened is null) return problem;
                open = opened;
            }
            else Guide(await inner.CallAsync("focus_app", new { name = "revit", wait_seconds = 0 }, cancellationToken).ConfigureAwait(false));
            var freed = false;
            return WithGuide(await revit.RunAsync(open, code, Flag("transaction", true), async () =>
            {
                var screen = await inner.CallAsync("screen_state", new { controls = 0 }, cancellationToken).ConfigureAwait(false);
                if (screen.ValueKind == JsonValueKind.Object && screen.TryGetProperty("dialog", out var dialog) && dialog.ValueKind == JsonValueKind.Object)
                    return Answer(new { ok = false, error = "Revit asks something first, so the code didn't run. Answer it with click_control, then call this again.", dialog });
                if (screen.ValueKind == JsonValueKind.Object && screen.TryGetProperty("busy", out _)) return null;
                if (freed) return Answer(new { ok = false, error = "Revit didn't take it: something in its window holds it up. Look with window_picture." });
                freed = true; // a tool the person left in use holds everything back; Esc puts it down
                await inner.CallAsync("press_keys", new { shortcut = "esc esc", look = false }, cancellationToken).ConfigureAwait(false);
                return null;
            }, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException && !cancellationToken.IsCancellationRequested)
        { return Answer(new { ok = false, error = "Revit couldn't be reached: " + ex.Message }); }
    }

    private string _guide = "";

    /// <summary>The guide to Revit comes once, with Revit's window; the model gets it with this tool's answer.</summary>
    private void Guide(JsonElement window)
    {
        if (window.ValueKind == JsonValueKind.Object && window.TryGetProperty("app_guide", out var guide) && guide.ValueKind == JsonValueKind.String) _guide = guide.GetString()!;
    }

    private JsonElement WithGuide(JsonElement answer)
    {
        if (_guide.Length == 0 || answer.ValueKind != JsonValueKind.Object) return answer;
        var with = System.Text.Json.Nodes.JsonNode.Parse(answer.GetRawText())!.AsObject();
        with["app_guide"] = _guide;
        _guide = "";
        return JsonSerializer.SerializeToElement(with);
    }

    private async Task<(SpinoRevit.Open?, JsonElement)> StartAsync(CancellationToken cancellationToken)
    {
        const string Setup = "revit-helper";
        const string Question = "At its first start with it Revit asks whether to load the add-in \"Spino (T-Rex)\": the person answers that with Always Load.";
        if (revit.Installed().Count == 0) return (null, Answer(new { ok = false, error = "Revit isn't installed on this computer." }));
        if (!revit.IsSetUp())
        {
            if (!_consent.Take(Setup))
            {
                _consent.Ask(Setup);
                return (null, Answer(new
                {
                    ok = false, needs_yes = true,
                    next = "Revit needs Spino's small helper once (an add-in made on this computer, for this user only), so it can build in it directly instead of with the mouse. "
                        + "Ask the person in one short question; after their yes, call this again as it is.",
                }));
            }
            if (revit.SetUp() is { } problem) return (null, Answer(new { ok = false, error = "Spino's helper couldn't be set up for Revit. " + problem }));
        }
        if (RevitIsOpen())
            return (null, Answer(new { ok = false, error = "Revit was opened without Spino's helper, which loads only as Revit starts. Ask the person to save and close Revit, then call this again. " + Question }));
        var started = await inner.CallAsync("open_app", new { name = "revit", look = false }, cancellationToken).ConfigureAwait(false);
        if (started.ValueKind == JsonValueKind.Object && started.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False) return (null, started);
        Guide(started);
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < StartLimit; await Task.Delay(100, cancellationToken).ConfigureAwait(false))
            if (revit.Ready() is { } open) return (open, default);
        return (null, Answer(new { ok = false, still_starting = true, error = "Revit is still starting. " + Question + " Then call this again." }));
    }

    public async Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var listed = await inner.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0 || listed.Any(tool => tool.Name == CodeTool) || revit.Installed().Count == 0) return listed;
        return
        [
            .. listed,
            new McpToolDescription(CodeTool,
                "Build, change and read anything in Revit at once: C# statements run inside the open Revit (opened if needed), one Undo step. At hand: doc, uidoc, app, view, Print(x), "
                + "P(x,y,z), M(m) and Mm(mm) in metric, All<Wall>(), Types(BuiltInCategory.OST_Doors), LevelAt(3.2,\"Level 2\"), Show(view), Show3D(DisplayStyle.Realistic), NewProject(path). "
                + "Whole parts per call. Mistakes come back with their line and change nothing. transaction false: for NewProject, saving, exporting or an edit scope of its own.",
                """{"type":"object","properties":{"code":{"type":"string","description":"C# statements, no class around them."},"transaction":{"type":"boolean","description":"Default true."}},"required":["code"]}"""),
        ];
    }

    public void Stop() { revit.Halt(); inner.Stop(); }

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    private static JsonElement Answer(object value) => JsonSerializer.SerializeToElement(value);
}
