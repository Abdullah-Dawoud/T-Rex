using System.Text.Json;
using System.Xml.Linq;

namespace Trex.Core.Teams;

public sealed record ProjectStackEvidence(string Stack, string Path, string Reason, DateTimeOffset DetectedAt);
public sealed record DepartmentSuggestion(string TeamId, string Reason, IReadOnlyList<string> Capabilities);

/// <summary>Offline discovery: 200 entries, depth 3, two seconds, 128 KiB per manifest and 4 MiB total. Links and ignored directories are skipped.</summary>
public static class ProjectRecommendations
{
    public static IReadOnlyList<ProjectStackEvidence> Inspect(string root, IReadOnlyList<string>? ignoredFolders = null)
    {
        var found = new List<ProjectStackEvidence>();
        var ignored = new HashSet<string>(new[] { ".git", "node_modules", "bin", "obj", ".venv", "venv", ".next", "Library", ".tmp" }.Concat(ignoredFolders ?? []), StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return found;
        var pending = new Queue<(string Path, int Depth)>(); pending.Enqueue((root, 0));
        var entries = 0; long readBytes = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (pending.Count > 0 && entries < 200 && timer.Elapsed < TimeSpan.FromSeconds(2))
        {
            var (directory, depth) = pending.Dequeue();
            try
            {
                foreach (var file in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (++entries > 200 || timer.Elapsed >= TimeSpan.FromSeconds(2)) break;
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0) { if (depth < 3 && !ignored.Contains(Path.GetFileName(file)) && !ignored.Contains(Path.GetRelativePath(root, file))) pending.Enqueue((file, depth + 1)); continue; }
                    var name = Path.GetFileName(file); var ext = Path.GetExtension(file).ToLowerInvariant();
                    void Add(string stack, string why) { if (!found.Any(item => item.Stack == stack && item.Path == file)) found.Add(new(stack, file, why, DateTimeOffset.UtcNow)); }
                    // Large binary artifacts are presence markers; never open their content.
                    if (ext is ".rvt" or ".ifc" or ".dwg") { Add("BIM", "Recognized drawing/model file"); continue; }
                    if (ext is ".fig" or ".sketch") { Add("Design", "Recognized design artifact"); continue; }
                    if (ext is ".csv" or ".parquet" or ".ipynb") { Add("Data", "Recognized data/analysis artifact"); continue; }
                    if (ext is ".docx" or ".pptx" or ".odt") { Add("Documents", "Recognized document artifact"); continue; }
                    var size = new FileInfo(file).Length;
                    if (size > 128 * 1024) continue;
                    if (name is "package.json" or "pubspec.yaml" or "ProjectVersion.txt" || ext == ".csproj")
                    {
                        if (readBytes + size > 4 * 1024 * 1024) break;
                        readBytes += size;
                    }
                    if (name == "package.json")
                    {
                        try
                        {
                            using var json = JsonDocument.Parse(File.ReadAllText(file));
                            foreach (var section in new[] { "dependencies", "devDependencies" })
                                if (json.RootElement.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object)
                                    foreach (var dep in deps.EnumerateObject())
                                        switch (dep.Name) { case "next": Add("Next.js", "Declared next dependency"); break; case "react": Add("React", "Declared react dependency"); break; case "@supabase/supabase-js": Add("Supabase", "Declared Supabase client dependency; remote access remains task-specific"); break; }
                        }
                        catch (JsonException) { }
                    }
                    else if (ext == ".csproj")
                    {
                        try
                        {
                            var document = XDocument.Parse(File.ReadAllText(file));
                            if (document.Root?.Name.LocalName != "Project") continue;
                            Add(".NET", "Readable project XML");
                            if (document.Descendants().Any(element => element.Name.LocalName == "PackageReference" && (element.Attribute("Include")?.Value ?? "").StartsWith("Avalonia", StringComparison.Ordinal))) Add("Avalonia", "Declared Avalonia package reference");
                        }
                        catch (System.Xml.XmlException) { }
                    }
                    else if (name is "pyproject.toml" or "requirements.txt" || ext == ".py") Add("Python", "Recognized Python source or manifest");
                    else if (name == "pubspec.yaml" && File.ReadAllText(file).Contains("flutter:", StringComparison.Ordinal)) Add("Flutter", "Flutter declaration in pubspec");
                    else if (name == "ProjectVersion.txt" && Path.GetFileName(directory) == "ProjectSettings" && File.ReadAllText(file).Contains("m_EditorVersion:", StringComparison.Ordinal)) Add("Unity", "Unity project version declaration");
                    else if (name == "config.toml" && Path.GetFileName(directory) == "supabase") Add("Supabase", "Supabase project configuration present; contents and credentials not read");
                    else if (ext is ".rvt" or ".ifc" or ".dwg") Add("BIM", "Recognized drawing/model file");
                    else if (ext is ".fig" or ".sketch") Add("Design", "Recognized design artifact");
                    else if (ext is ".csv" or ".parquet" or ".ipynb") Add("Data", "Recognized data/analysis artifact");
                    else if (ext is ".docx" or ".pptx" or ".odt") Add("Documents", "Recognized document artifact");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    public static IReadOnlyList<DepartmentSuggestion> Suggest(IReadOnlyList<ProjectStackEvidence> evidence, bool localOnly = false, IReadOnlyList<string>? dismissed = null)
    {
        var suggestions = evidence.GroupBy(item => item.Stack switch { "BIM" => "architecture-bim", "Design" => "ui-ux-design", "Data" => "data-analyst", "Documents" => "document-office", "Python" when evidence.Any(item => item.Stack == "Data") => "data-analyst", _ => "software-builder" }).Select(group => new DepartmentSuggestion(group.Key,
            string.Join("; ", group.Select(item => item.Stack + " at " + Path.GetFileName(item.Path)).Distinct()),
            group.Any(item => item.Stack is "Next.js" or "React") ? ["Local repository inspection", "Current library documentation", "Browser testing", localOnly ? "Cloud-only connections excluded by local privacy policy" : "Remote Supabase access only when the task requires it"] : ["Local file inspection", "Current source and validation evidence"]));
        return suggestions.Where(item => !(dismissed ?? []).Contains(item.TeamId)).Take(3).ToArray();
    }
}
