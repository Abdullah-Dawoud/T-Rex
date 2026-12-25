using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trex.Core.Connections;
using Trex.Core.Spino;

namespace Trex.Tests;

/// <summary>Spino inside Revit. Revit itself isn't needed: the code is checked against its published interface, and the helper is run
/// against a small stand-in for it.</summary>
public class SpinoRevitTests
{
    private const string Villa = """
        using System.Linq;
        var ground = LevelAt(0, "Ground");
        var first = LevelAt(3.2, "First");
        var type = All<WallType>().First(t => t.Kind == WallKind.Basic);
        var corners = new[] { P(0, 0), P(12, 0), P(12, 9), P(0, 9) };
        var walls = new List<Wall>();
        for (var i = 0; i < corners.Length; i++)
        {
            var wall = Wall.Create(doc, Line.CreateBound(corners[i], corners[(i + 1) % 4]), type.Id, ground.Id, M(3.2), 0, false, false);
            wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE).Set(first.Id);
            walls.Add(wall);
        }
        var loop = CurveLoop.Create(corners.Select((c, i) => (Curve)Line.CreateBound(c, corners[(i + 1) % 4])).ToList());
        Floor.Create(doc, new List<CurveLoop> { loop }, All<FloorType>().First().Id, ground.Id);
        doc.Regenerate();
        foreach (var (category, where) in new[] { (BuiltInCategory.OST_Doors, P(6, 0)), (BuiltInCategory.OST_Windows, P(3, 9, 1)) })
        {
            var symbol = Types(category).FirstOrDefault();
            if (symbol == null) { Print("no type for " + category); continue; }
            if (!symbol.IsActive) symbol.Activate();
            doc.Create.NewFamilyInstance(where, symbol, category == BuiltInCategory.OST_Doors ? walls[0] : walls[2], ground, StructuralType.NonStructural);
        }
        var outline = new CurveArray();
        foreach (var curve in loop) outline.Append(curve.CreateTransformed(Transform.CreateTranslation(P(0, 0, 3.2))));
        ModelCurveArray made;
        var roof = doc.Create.NewFootPrintRoof(outline, first, All<RoofType>().First(), out made);
        foreach (ModelCurve edge in made) { roof.set_DefinesSlope(edge, true); roof.set_SlopeAngle(edge, 0.5); }
        double Area(Element e) => e.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble() ?? 0;
        Print($"walls {walls.Count}, area {walls.Sum(Area):0.0}, {walls[0].GetType().Name}");
        Show3D(DisplayStyle.Realistic);
        return walls.Count;
        """;

    /// <summary>The published interface of each Revit, where this computer has it (the bridge's own build fetches the same packages).</summary>
    public static TheoryData<string> Versions()
    {
        var data = new TheoryData<string>();
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages", "nice3point.revit.api.revitapi");
        if (OperatingSystem.IsWindows() && Directory.Exists(packages)) foreach (var folder in Directory.GetDirectories(packages)) data.Add(Path.GetFileName(folder));
        if (data.Count == 0) data.Add("");
        return data;
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void The_helper_and_a_whole_villa_compile_for_each_revit(string version)
    {
        if (version.Length == 0) return;
        var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        using var temp = new TempFolder();
        foreach (var name in new[] { "revitapi", "revitapiui" })
        {
            var folder = Directory.GetDirectories(Path.Combine(packages, "nice3point.revit.api." + name), version[..5] + "*")[0];
            var file = Directory.GetFiles(folder, "RevitAPI*.dll", SearchOption.AllDirectories)[0];
            File.Copy(file, Path.Combine(temp.Path, Path.GetFileName(file)));
        }
        if (SpinoRevitCode.RuntimeFolder(temp.Path) is not { } runtime) return; // that .NET isn't on this computer
        Assert.Empty(SpinoRevitCode.CompileHelper(temp.Path, runtime).Problems);
        Assert.Empty(SpinoRevitCode.Compile(Villa, temp.Path, runtime).Problems);
        Assert.Empty(SpinoRevitCode.Compile("NewProject(@\"C:\\houses\\villa.rvt\");", temp.Path, runtime).Problems);
        Assert.Contains("Line 2", Assert.Single(SpinoRevitCode.Compile("var a = 1;\nvar w = new Wal();", temp.Path, runtime).Problems));
        foreach (var bad in new[] { "doc.SynchronizeWithCentral(null, null);", "TaskDialog.Show(\"a\", \"b\");", "uiapp.PostCommand(null);",
            "uiapp.Idling += (s, e) => { };", "new ExternalCommandData();" })
            Assert.NotEmpty(SpinoRevitCode.Compile(bad, temp.Path, runtime).Problems);
    }

    [Theory]
    [InlineData("System.IO.File.Delete(\"a\");")]
    [InlineData("var f = new System.IO.FileInfo(\"a\");")]
    [InlineData("System.Diagnostics.Process.Start(\"cmd\");")]
    [InlineData("using System.IO;\nPrint(File.Exists(\"a\"));")]
    [InlineData("new System.Net.WebClient();")]
    [InlineData("System.Reflection.Assembly.Load(new byte[1]);")]
    [InlineData("Print(typeof(string).Assembly);")]
    [InlineData("doc.GetType().GetMethod(\"Title\");")]
    [InlineData("System.Activator.CreateInstance(typeof(string));")]
    [InlineData("Environment.Exit(0);")]
    [InlineData("dynamic d = doc; d.Close();")]
    [InlineData("_Tick();")]
    [InlineData("again: goto again;")]
    [InlineData("return null; } } class Other { static void X() {")]
    [InlineData("System.Func<string, bool> f = System.IO.File.Exists;")]
    [InlineData("return null; } [System.Runtime.InteropServices.DllImport(\"a\")] static extern void X(); object Y() {")]
    public void Nothing_outside_the_model_is_in_reach(string code)
    {
        using var revit = new StandIn();
        Assert.NotEmpty(SpinoRevitCode.Compile(code, revit.Folder, StandIn.Runtime).Problems);
    }

    [Fact]
    public async Task Code_runs_inside_and_says_what_came_of_it()
    {
        using var revit = new StandIn();
        revit.Start();
        var open = revit.Spino.Ready()!;
        Assert.Equal("2099", open.Version);
        async Task<JsonElement> Run(string code, bool transaction = true) => await revit.Spino.RunAsync(open, code, transaction, () => Task.FromResult<JsonElement?>(null), default);

        var good = await Run("for (var i = 0; i < 3; i++) doc.Add(\"wall \" + i);\nPrint(\"three walls, ٣\");\nreturn M(3.048);");
        Assert.True(good.GetProperty("ok").GetBoolean(), good.GetRawText());
        Assert.Equal("three walls, ٣", good.GetProperty("printed").GetString());
        Assert.StartsWith("10", good.GetProperty("returned").GetString());
        Assert.Equal(3, good.GetProperty("made").GetInt32());
        Assert.Equal(3, revit.Elements);

        // A mistake halfway: its line is told and nothing stays behind.
        var failed = await Run("doc.Add(\"door\");\nstring none = null;\nPrint(none.Length);");
        Assert.False(failed.GetProperty("ok").GetBoolean());
        Assert.StartsWith("Line 3: NullReferenceException", failed.GetProperty("error").GetString());
        Assert.Equal(3, revit.Elements);

        // Without end: stopped where it is, and undone.
        var endless = Run("doc.Add(\"x\");\nwhile (true) { }");
        await Task.Delay(700);
        File.WriteAllText(Path.Combine(revit.Spino.Box, "stop"), "");
        Assert.Contains("stopped", (await endless).GetProperty("error").GetString());
        Assert.Equal(3, revit.Elements);
        var deep = await Run("int F(int n) => F(n + 1) + 1;\nreturn F(0);");
        Assert.Contains("InsufficientExecutionStack", deep.GetProperty("error").GetString());

        // An error of the model itself undoes the step instead of bringing up a window.
        var refused = await Run("doc.Add(\"error: walls overlap\");");
        Assert.Contains("walls overlap", refused.GetProperty("error").GetString());
        Assert.Equal(3, revit.Elements);
        var warned = await Run("doc.Add(\"warning: slightly off axis\");");
        Assert.True(warned.GetProperty("ok").GetBoolean());
        Assert.Equal("warning: slightly off axis", warned.GetProperty("warnings")[0].GetString());
    }

    [Fact]
    public async Task A_dialog_in_the_way_is_told_and_the_code_never_runs_later()
    {
        using var revit = new StandIn();
        revit.Start(takes: false);
        var tools = new Hands();
        var spino = new SpinoRevitTools(tools, revit.Spino);
        tools.Screen = new { ok = true, dialog = new { title = "Warning", says = "Save first?", buttons = new[] { "Yes", "No" } } };
        var held = await spino.CallAsync("revit_code", new { code = "doc.Add(\"a\");" }, default);
        Assert.Equal("Warning", held.GetProperty("dialog").GetProperty("title").GetString());
        Assert.Empty(Directory.GetFiles(revit.Spino.Box, "*.run"));
        // No dialog, but a tool of Revit's left in use: put down once with Esc, then said.
        tools.Screen = new { ok = true };
        Assert.False((await spino.CallAsync("revit_code", new { code = "doc.Add(\"a\");" }, default)).GetProperty("ok").GetBoolean());
        Assert.Single(tools.Calls, call => call.StartsWith("press_keys", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_helper_is_set_up_only_after_the_person_answered()
    {
        using var revit = new StandIn();
        var tools = new Hands();
        var spino = new SpinoRevitTools(tools, revit.Spino) { RevitIsOpen = () => false, StartLimit = TimeSpan.FromMilliseconds(50) };
        Assert.Contains(await spino.ListToolsAsync(default), tool => tool.Name == "revit_code");
        for (var i = 0; i < 2; i++) // asking twice isn't an answer
            Assert.True((await spino.CallAsync("revit_code", new { code = "Print(1);" }, default)).GetProperty("needs_yes").GetBoolean());
        Assert.False(File.Exists(revit.Spino.Manifest("2099")));
        spino.PersonSpoke();
        var starting = await spino.CallAsync("revit_code", new { code = "Print(1);" }, default);
        Assert.True(starting.GetProperty("still_starting").GetBoolean(), starting.GetRawText());
        Assert.Contains("SpinoRevit.dll", File.ReadAllText(revit.Spino.Manifest("2099")));
        Assert.True(revit.Spino.IsSetUp());
        spino.RevitIsOpen = () => true;
        Assert.Contains("save and close", (await spino.CallAsync("revit_code", new { code = "Print(1);" }, default)).GetProperty("error").GetString());
    }

    private sealed class Hands : ISpinoTools
    {
        public object Screen { get; set; } = new { ok = true };
        public List<string> Calls { get; } = [];
        public Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
        {
            Calls.Add(tool);
            return Task.FromResult(JsonSerializer.SerializeToElement(tool == "screen_state" ? Screen : new { ok = true }));
        }
        public Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpToolDescription>>([new("open_app", "", "{}")]);
        public ValueTask DisposeAsync() => default;
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("spino-revit-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>The few parts of Revit's interface the helper and these tests use, made for the test, and a Revit thread that runs events.</summary>
    private sealed class StandIn : IDisposable
    {
        private readonly TempFolder _temp = new();
        private Assembly? _api;
        private object? _app, _host;

        public string Folder { get; }
        public SpinoRevit Spino { get; }
        public static string Runtime { get; } = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        public int Elements => (int)_api!.GetType("Autodesk.Revit.Stand")!.GetMethod("Count")!.Invoke(null, null)!;

        public StandIn()
        {
            Folder = Path.Combine(_temp.Path, "Autodesk", "Revit 2099");
            Directory.CreateDirectory(Folder);
            var core = Directory.GetFiles(Runtime, "System*.dll").Where(file => { try { AssemblyName.GetAssemblyName(file); return true; } catch (BadImageFormatException) { return false; } })
                .Select(file => (MetadataReference)MetadataReference.CreateFromFile(file)).ToList();
            void Make(string name, string source, params string[] more)
            {
                var made = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], core.Concat(more.Select(file => MetadataReference.CreateFromFile(file))),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(Path.Combine(Folder, name + ".dll"));
                Assert.True(made.Success, string.Join("\n", made.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
            }
            Make("RevitAPI", Api);
            Make("RevitAPIUI", Ui, Path.Combine(Folder, "RevitAPI.dll"));
            var shared = Path.Combine(_temp.Path, "shared");
            Directory.CreateDirectory(shared);
            Spino = new SpinoRevit(() => [new AutodeskProduct("revit", "2099", Folder)], Path.Combine(_temp.Path, "data"), Path.Combine(_temp.Path, "programs"),
                Path.Combine(_temp.Path, "addins"), _ => true, Path.GetDirectoryName(Runtime)) { Patience = TimeSpan.FromMilliseconds(300) };
        }

        /// <summary>Loads the helper as Revit does. takes false: a Revit that is held up by something and runs nothing.</summary>
        public void Start(bool takes = true)
        {
            Assert.Null(Spino.SetUp());
            if (!takes)
            {
                File.WriteAllText(Path.Combine(Spino.Box, "ready"), $"1\n2099\n{Folder}\n{Runtime}");
                return;
            }
            _api = Assembly.LoadFrom(Path.Combine(Folder, "RevitAPI.dll"));
            var ui = Assembly.LoadFrom(Path.Combine(Folder, "RevitAPIUI.dll"));
            var manifest = File.ReadAllText(Spino.Manifest("2099"));
            var helper = Assembly.LoadFrom(manifest.Split("<Assembly>")[1].Split("</Assembly>")[0]);
            _host = Activator.CreateInstance(ui.GetType("Autodesk.Revit.UI.UIControlledApplication")!);
            _app = Activator.CreateInstance(helper.GetType("SpinoRevit.App")!);
            _app!.GetType().GetMethod("OnStartup")!.Invoke(_app, [_host]);
            for (var i = 0; i < 100 && Spino.Ready() is null; i++) Thread.Sleep(50);
        }

        public void Dispose()
        {
            _app?.GetType().GetMethod("OnShutdown")!.Invoke(_app, [_host]);
            _temp.Dispose();
        }

        private const string Api = """
            using System; using System.Collections; using System.Collections.Generic; using System.Linq;
            namespace Autodesk.Revit { public static class Stand { public static List<string> Model = new List<string>(); public static List<string> Before; public static int Count() { return Model.Count; } } }
            namespace Autodesk.Revit.Exceptions { public class ApplicationException : Exception { } }
            namespace Autodesk.Revit.Attributes { public enum TransactionMode { Manual } public class TransactionAttribute : Attribute { public TransactionAttribute(TransactionMode m) { } } }
            namespace Autodesk.Revit.ApplicationServices {
              public class Application { public string DefaultProjectTemplate { get { return ""; } } public DB.Document NewProjectDocument(string t) { return null; } public DB.Document NewProjectDocument(DB.UnitSystem u) { return null; } }
              public class ControlledApplication { public string VersionNumber { get { return "2099"; } } public event EventHandler<DB.Events.DocumentChangedEventArgs> DocumentChanged { add { DB.Document.Changed += value; } remove { } } } }
            namespace Autodesk.Revit.DB.Events { public class DocumentChangedEventArgs : EventArgs { public int N; ICollection<DB.ElementId> Some(int n) { return Enumerable.Range(0, n).Select(i => new DB.ElementId()).ToList(); }
              public ICollection<DB.ElementId> GetAddedElementIds() { return Some(N); } public ICollection<DB.ElementId> GetModifiedElementIds() { return Some(0); } public ICollection<DB.ElementId> GetDeletedElementIds() { return Some(0); } } }
            namespace Autodesk.Revit.DB.Architecture { public class Stub { } }
            namespace Autodesk.Revit.DB.Structure { public class Stub { } }
            namespace Autodesk.Revit.DB {
              public enum UnitSystem { Metric } public enum DisplayStyle { ShadingWithEdges, Realistic } public enum ViewFamily { ThreeDimensional } public enum ViewType { ThreeD }
              public enum BuiltInCategory { OST_Walls, OST_Doors, OST_Windows, OST_Floors, OST_Roofs, OST_Stairs, OST_Rooms, OST_Furniture, OST_Columns }
              public class ElementId { } public class XYZ { public XYZ(double x, double y, double z) { } }
              public class Element { public ElementId Id { get { return new ElementId(); } } public string Name { get; set; } }
              public class FamilySymbol : Element { } public class ViewFamilyType : Element { public ViewFamily ViewFamily { get { return 0; } } }
              public class Level : Element { public double Elevation { get { return 0; } } public static Level Create(Document d, double e) { return new Level(); } }
              public class View : Element { public ViewType ViewType { get { return 0; } } public bool IsTemplate { get { return false; } } public DisplayStyle DisplayStyle { get; set; } }
              public class View3D : View { public bool IsPerspective { get { return false; } } public static View3D CreateIsometric(Document d, ElementId i) { return new View3D(); } }
              public class FilteredElementCollector : IEnumerable<Element> { public FilteredElementCollector(Document d) { } public FilteredElementCollector OfClass(Type t) { return this; } public FilteredElementCollector OfCategory(BuiltInCategory c) { return this; }
                public FilteredElementCollector WhereElementIsNotElementType() { return this; } public int GetElementCount() { return 0; } public IEnumerator<Element> GetEnumerator() { return new List<Element>().GetEnumerator(); } IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); } }
              public class Document { public static EventHandler<Events.DocumentChangedEventArgs> Changed; public string Title { get { return "House"; } } public bool IsReadOnly { get { return false; } } public View ActiveView { get { return new View { Name = "Plan" }; } }
                public void Add(string what) { Stand.Model.Add(what); } public void SaveAs(string p) { } public bool Close(bool s) { return true; } }
              public enum TransactionStatus { Uninitialized, Started, Committed, RolledBack } public enum FailureSeverity { Warning, Error } public enum FailureProcessingResult { Continue, ProceedWithRollBack }
              public interface IFailuresPreprocessor { FailureProcessingResult PreprocessFailures(FailuresAccessor a); }
              public class FailureMessageAccessor { public string T; public string GetDescriptionText() { return T; } public FailureSeverity GetSeverity() { return T.StartsWith("warning") ? FailureSeverity.Warning : FailureSeverity.Error; } }
              public class FailuresAccessor { public IList<FailureMessageAccessor> GetFailureMessages() { return Stand.Model.Skip(Stand.Before.Count).Where(e => e.Contains(": ")).Select(e => new FailureMessageAccessor { T = e }).ToList(); } public void DeleteWarning(FailureMessageAccessor m) { } }
              public class FailureHandlingOptions { public IFailuresPreprocessor P; public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor p) { P = p; return this; } public FailureHandlingOptions SetClearAfterRollback(bool b) { return this; } }
              public class TransactionGroup : IDisposable { TransactionStatus s; public TransactionGroup(Document d, string n) { } public TransactionStatus Start() { return s = TransactionStatus.Started; } public TransactionStatus Assimilate() { return s = TransactionStatus.Committed; } public TransactionStatus RollBack() { return s = TransactionStatus.RolledBack; } public TransactionStatus GetStatus() { return s; } public void Dispose() { } }
              public class Transaction : IDisposable { TransactionStatus s; FailureHandlingOptions o = new FailureHandlingOptions(); public Transaction(Document d, string n) { } public FailureHandlingOptions GetFailureHandlingOptions() { return o; } public void SetFailureHandlingOptions(FailureHandlingOptions x) { o = x; }
                public TransactionStatus Start() { Stand.Before = Stand.Model.ToList(); return s = TransactionStatus.Started; } public TransactionStatus GetStatus() { return s; } public void Dispose() { }
                public TransactionStatus RollBack() { Stand.Model = Stand.Before; return s = TransactionStatus.RolledBack; }
                public TransactionStatus Commit() { if (o.P.PreprocessFailures(new FailuresAccessor()) == FailureProcessingResult.ProceedWithRollBack) return RollBack(); Document.Changed(null, new Events.DocumentChangedEventArgs { N = Stand.Model.Count - Stand.Before.Count }); return s = TransactionStatus.Committed; } }
            }
            """;

        private const string Ui = """
            using System; using System.Collections.Generic; using System.Threading; using Autodesk.Revit.DB; using Autodesk.Revit.ApplicationServices;
            namespace Autodesk.Revit.UI.Selection { public class Selection { public ICollection<ElementId> GetElementIds() { return new List<ElementId>(); } } }
            namespace Autodesk.Revit.UI.Events { public class DialogBoxShowingEventArgs : EventArgs { public string DialogId { get { return ""; } } public bool OverrideResult(int r) { return true; } }
              public class TaskDialogShowingEventArgs : DialogBoxShowingEventArgs { public string Message { get { return ""; } } } public class MessageBoxShowingEventArgs : DialogBoxShowingEventArgs { public string Message { get { return ""; } } } }
            namespace Autodesk.Revit.UI {
              public enum Result { Succeeded } public interface IExternalApplication { Result OnStartup(UIControlledApplication a); Result OnShutdown(UIControlledApplication a); }
              public interface IExternalEventHandler { void Execute(UIApplication a); string GetName(); }
              public class ExternalEvent { IExternalEventHandler h; int busy; public static ExternalEvent Create(IExternalEventHandler h) { return new ExternalEvent { h = h }; }
                public void Raise() { if (Interlocked.Exchange(ref busy, 1) == 1) return; new Thread(() => { try { h.Execute(new UIApplication()); } finally { busy = 0; } }).Start(); } }
              public class UIControlledApplication { public ControlledApplication ControlledApplication = new ControlledApplication(); public IntPtr MainWindowHandle { get { return IntPtr.Zero; } } public event EventHandler<Events.DialogBoxShowingEventArgs> DialogBoxShowing; }
              public class UIView { public ElementId ViewId { get { return null; } } public void ZoomToFit() { } }
              public class UIDocument { public Document Document { get { return new Document(); } } public View ActiveView { get; set; } public Selection.Selection Selection { get { return new Selection.Selection(); } } public IList<UIView> GetOpenUIViews() { return new List<UIView>(); } }
              public class UIApplication { public Application Application { get { return new Application(); } } public UIDocument ActiveUIDocument { get { return new UIDocument(); } } public UIDocument OpenAndActivateDocument(string p) { return null; } }
            }
            """;
    }
}
