using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace Trex.Core.Spino;

/// <summary>
/// Turns the C# a model writes for Revit into something Revit runs at once. It is compiled here, against the very Revit and .NET that will
/// run it, so a mistake comes back with its line before anything is touched. And it is held to Revit's own work: files, programs, the
/// internet and other code are not in reach, whatever the text says (each name is looked up, not matched as a word).
/// </summary>
public static class SpinoRevitCode
{
    public sealed record Compiled(byte[]? Code, byte[]? Lines, IReadOnlyList<string> Problems);

    private const string FileName = "code";
    private const string Why = "revit_code is for the Revit model; files, programs and the internet go through run_command.";

    private static readonly HashSet<string> Namespaces = new(StringComparer.Ordinal)
    {
        "System", "System.Linq", "System.Collections", "System.Collections.Generic", "System.Collections.ObjectModel", "System.Text", "System.Text.RegularExpressions",
        "System.Globalization", "Autodesk.Revit.DB", "Autodesk.Revit.ApplicationServices", "Autodesk.Revit.Creation", "Autodesk.Revit.Exceptions",
        "Autodesk.Revit.UI", "Autodesk.Revit.UI.Selection", "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Structure", "Autodesk.Revit.DB.Structure.StructuralSections",
        "Autodesk.Revit.DB.Mechanical", "Autodesk.Revit.DB.Electrical", "Autodesk.Revit.DB.Plumbing", "Autodesk.Revit.DB.Fabrication", "Autodesk.Revit.DB.Analysis",
        "Autodesk.Revit.DB.Lighting", "Autodesk.Revit.DB.Visual", "Autodesk.Revit.DB.IFC", "Autodesk.Revit.DB.ExtensibleStorage",
    };

    /// <summary>Of System: what reaches out of the calculation (other programs, other code, the running program itself).</summary>
    private static readonly HashSet<string> SystemTypes = new(StringComparer.Ordinal)
    {
        "Environment", "Activator", "AppDomain", "AppContext", "GC", "Console", "Delegate", "MulticastDelegate", "MarshalByRefObject", "TypedReference",
        "RuntimeTypeHandle", "RuntimeMethodHandle", "RuntimeFieldHandle", "ModuleHandle", "OperatingSystem", "WeakReference",
    };

    /// <summary>Of Revit's window: only what shows and selects. Dialogs, buttons and commands of Revit's own stay with the person.</summary>
    private static readonly HashSet<string> WindowTypes = new(StringComparer.Ordinal) { "UIApplication", "UIDocument", "UIView" };

    /// <summary>What goes to other people, to a printer, or runs something else.</summary>
    private static readonly HashSet<string> Withheld = new(StringComparer.Ordinal)
    {
        "SynchronizeWithCentral", "ReloadLatest", "SaveAsCloudModel", "SaveCloudModel", "PostCommand", "LoadAddIn", "LoadAddIns", "Print", "SubmitPrint", "RelinquishOwnership",
    };

    private static readonly CSharpParseOptions Parsing = new(LanguageVersion.Latest);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<MetadataReference>> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The code for one call, in the shape the helper inside Revit runs.</summary>
    public static Compiled Compile(string code, string revitFolder, string runtimeFolder)
    {
        var usings = new List<string>();
        // "using" lines at the top belong above the method the code becomes the body of; their lines stay, empty, so the numbers still fit.
        var body = Regex.Replace(code.Replace("\r\n", "\n", StringComparison.Ordinal), @"\A(?:[ \t]*(?:using [\w.]+;)?[ \t]*\n)+", top =>
        {
            usings.AddRange(Regex.Matches(top.Value, @"using ([\w.]+);").Select(match => match.Groups[1].Value));
            return new string('\n', top.Value.Count(c => c == '\n'));
        });
        if (usings.Find(name => !Namespaces.Contains(name)) is { } foreign) return new(null, null, [$"'{foreign}' can't be used here. {Why}"]);
        var top = string.Concat(new[] { "System", "System.Linq", "System.Collections.Generic", "System.Text", "Autodesk.Revit.DB", "Autodesk.Revit.DB.Architecture",
            "Autodesk.Revit.DB.Structure", "Autodesk.Revit.UI", "Autodesk.Revit.UI.Selection" }.Concat(usings).Distinct().Select(name => $"using {name}; "));
        var written = Parse(top + "\npublic sealed partial class SpinoCode { private object _Body() {\n#line 1 \"" + FileName + "\"\n" + body + "\n#line hidden\n; return null; } }", FileName);
        var helpers = Parse(Resource("helpers"), "helpers");
        var references = References(revitFolder, runtimeFolder);
        var problems = Problems(written, written.GetDiagnostics());
        if (problems.Count > 0) return new(null, null, problems);
        var whole = CSharpCompilation.Create("Spino" + Guid.NewGuid().ToString("N")[..8], [written, helpers], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug, allowUnsafe: false));
        problems = Problems(written, whole.GetDiagnostics());
        if (problems.Count > 0) return new(null, null, problems);
        if (Refused(whole.GetSemanticModel(written)) is { } refused) return new(null, null, [refused]);
        // Every turn of a loop asks whether the person stopped Spino. Nothing is added on a line of its own, so the line numbers stay.
        var watched = Parse(new Watched().Visit(written.GetRoot())!.ToFullString(), FileName);
        return Emit(whole.ReplaceSyntaxTree(written, watched), watched);
    }

    /// <summary>The helper that Revit loads as it starts, for the Revit in <paramref name="revitFolder"/>.</summary>
    public static Compiled CompileHelper(string revitFolder, string runtimeFolder)
    {
        var source = Parse(Resource("addin"), "addin");
        return Emit(CSharpCompilation.Create("SpinoRevit", [source], References(revitFolder, runtimeFolder),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release)), source);
    }

    /// <summary>The .NET a Revit runs on, from what its own library was built for. Null when it isn't on this computer.</summary>
    public static string? RuntimeFolder(string revitFolder, string? shared = null)
    {
        Version? wanted = null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(revitFolder, "RevitAPI.dll"));
            using var file = new System.Reflection.PortableExecutable.PEReader(stream);
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(file);
            foreach (var handle in reader.AssemblyReferences)
            {
                var reference = reader.GetAssemblyReference(handle);
                if (reader.GetString(reference.Name) is "System.Runtime" or "mscorlib" or "System.Private.CoreLib") wanted = reference.Version;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException) { return null; }
        if (wanted is null) return null;
        if (wanted.Major <= 4)
        {
            var framework = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319");
            return File.Exists(Path.Combine(framework, "mscorlib.dll")) ? framework : null;
        }
        shared ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.NETCore.App");
        if (!Directory.Exists(shared)) return null;
        return Directory.GetDirectories(shared, wanted.Major + ".*").Where(folder => Version.TryParse(Path.GetFileName(folder), out _))
            .OrderByDescending(folder => Version.Parse(Path.GetFileName(folder))).FirstOrDefault();
    }

    internal static string Resource(string name)
    {
        using var stream = typeof(SpinoRevitCode).Assembly.GetManifestResourceStream("Trex.Core.Spino.Revit." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static SyntaxTree Parse(string text, string path) => CSharpSyntaxTree.ParseText(text, Parsing, path, Encoding.UTF8);

    private static IReadOnlyList<MetadataReference> References(string revitFolder, string runtimeFolder) =>
        Known.GetOrAdd(revitFolder + "|" + runtimeFolder, _ =>
        {
            var framework = File.Exists(Path.Combine(runtimeFolder, "mscorlib.dll")) && !File.Exists(Path.Combine(runtimeFolder, "System.Private.CoreLib.dll"));
            var files = framework
                ? new[] { "mscorlib.dll", "System.dll", "System.Core.dll" }.Select(name => Path.Combine(runtimeFolder, name))
                : Directory.GetFiles(runtimeFolder, "*.dll").Where(Managed);
            return files.Concat(new[] { "RevitAPI.dll", "RevitAPIUI.dll" }.Select(name => Path.Combine(revitFolder, name)))
                .Select(file => (MetadataReference)MetadataReference.CreateFromFile(file)).ToList();
        });

    private static bool Managed(string file)
    {
        try { AssemblyName.GetAssemblyName(file); return true; }
        catch (Exception ex) when (ex is BadImageFormatException or IOException) { return false; }
    }

    private static Compiled Emit(CSharpCompilation compilation, SyntaxTree own)
    {
        using var code = new MemoryStream();
        using var lines = new MemoryStream();
        var made = compilation.Emit(code, lines, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        return made.Success ? new(code.ToArray(), lines.ToArray(), []) : new(null, null, Problems(own, made.Diagnostics) is { Count: > 0 } said ? said
            : made.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(4).Select(d => d.ToString()).ToList());
    }

    private static List<string> Problems(SyntaxTree own, IEnumerable<Diagnostic> found) => found.Where(d => d.Severity == DiagnosticSeverity.Error).Take(8)
        .Select(d => (d.Location.SourceTree == own ? "Line " + (d.Location.GetMappedLineSpan().StartLinePosition.Line + 1) + ": " : "")
            + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Distinct().ToList();

    private static string? Refused(SemanticModel model)
    {
        string? At(SyntaxNode node, string what) => $"Line {node.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1}: {what} {Why}";
        foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case UsingDirectiveSyntax: continue;
                case GotoStatementSyntax or LabeledStatementSyntax: return At(node, "'goto' can't be used here.");
                case AttributeSyntax or UnsafeStatementSyntax or StackAllocArrayCreationExpressionSyntax or FunctionPointerTypeSyntax:
                    return At(node, "This can't be used here.");
                case ClassDeclarationSyntax { Identifier.Text: not "SpinoCode" } or StructDeclarationSyntax or InterfaceDeclarationSyntax:
                    return At(node, "Give only the statements to run, with no class around them.");
                case MemberDeclarationSyntax member and not (ClassDeclarationSyntax or MethodDeclarationSyntax { Identifier.Text: "_Body" } or GlobalStatementSyntax):
                    return At(member, "Give only the statements to run, with no class or method around them (a function inside them is fine).");
            }
            if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax)) continue;
            if (node.Parent is NameEqualsSyntax or NameColonSyntax or UsingDirectiveSyntax || node.Ancestors().Any(above => above is UsingDirectiveSyntax)) continue;
            if (node is SimpleNameSyntax && model.GetTypeInfo(node).Type is { TypeKind: TypeKind.Dynamic }) return At(node, "'dynamic' can't be used here.");
            var symbol = model.GetSymbolInfo(node).Symbol;
            if (symbol is IMethodSymbol { MethodKind: MethodKind.ReducedExtension } extension) symbol = extension.ReducedFrom;
            if (symbol is null or INamespaceSymbol or ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ITypeParameterSymbol or IDiscardSymbol or ILabelSymbol
                or IDynamicTypeSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction } or IArrayTypeSymbol) continue;
            var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
            if (type is null || type.IsAnonymousType || type.IsTupleType && symbol is not INamedTypeSymbol) continue;
            while (type.ContainingType is { } outer) type = outer;
            var space = type.ContainingNamespace?.ToDisplayString() ?? "";
            var name = symbol.Name;
            var bad = type.Name == "SpinoCode" ? name.StartsWith('_') || name == "Run"
                : space == "System.Reflection" && name == "Name" ? false // thing.GetType().Name
                : !Namespaces.Contains(space) ? true
                : space == "System" && type.Name == "Type" ? symbol is not INamedTypeSymbol && name is not ("Name" or "FullName" or "Equals" or "ToString")
                : space == "System" && SystemTypes.Contains(type.Name) ? true
                : space == "Autodesk.Revit.UI" && !WindowTypes.Contains(type.Name) ? true
                : symbol is IEventSymbol || space.StartsWith("Autodesk.", StringComparison.Ordinal) && symbol is IMethodSymbol && Withheld.Contains(name);
            if (bad) return At(node, type.Name == "TaskDialog" ? "Use Print(...) to say something; TaskDialog would wait for somebody." : $"'{(symbol is INamedTypeSymbol || name == ".ctor" ? type.Name : type.Name + "." + name)}' can't be used here.");
        }
        return null;
    }

    private sealed class Watched : CSharpSyntaxRewriter
    {
        private static readonly StatementSyntax Tick = SyntaxFactory.ParseStatement("_Tick(); ");

        private static BlockSyntax With(StatementSyntax body) => body is BlockSyntax block
            ? block.WithStatements(block.Statements.Insert(0, Tick))
            : SyntaxFactory.Block(Tick, body).WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken)).WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken));

        public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node) => ((WhileStatementSyntax)base.VisitWhileStatement(node)!) is var n ? n.WithStatement(With(n.Statement)) : null;
        public override SyntaxNode? VisitDoStatement(DoStatementSyntax node) => ((DoStatementSyntax)base.VisitDoStatement(node)!) is var n ? n.WithStatement(With(n.Statement)) : null;
        public override SyntaxNode? VisitForStatement(ForStatementSyntax node) => ((ForStatementSyntax)base.VisitForStatement(node)!) is var n ? n.WithStatement(With(n.Statement)) : null;
        public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node) => ((ForEachStatementSyntax)base.VisitForEachStatement(node)!) is var n ? n.WithStatement(With(n.Statement)) : null;
        public override SyntaxNode? VisitForEachVariableStatement(ForEachVariableStatementSyntax node) => ((ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)!) is var n ? n.WithStatement(With(n.Statement)) : null;

        public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node) =>
            (ParenthesizedLambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node)! is { Block: { } block } n ? n.WithBlock(With(block)) : base.VisitParenthesizedLambdaExpression(node);

        /// <summary>A function that calls itself without end would take the whole program down; it is caught while there is still room.</summary>
        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            var n = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!;
            if (n.Body is { } body) return n.WithBody(With(body));
            if (n.ExpressionBody is not { } short_) return n;
            var plain = n.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };
            StatementSyntax only = plain ? SyntaxFactory.ExpressionStatement(short_.Expression) : SyntaxFactory.ReturnStatement(SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space), short_.Expression, SyntaxFactory.Token(SyntaxKind.SemicolonToken));
            return n.WithExpressionBody(null).WithSemicolonToken(default).WithBody(With(only));
        }
    }
}
