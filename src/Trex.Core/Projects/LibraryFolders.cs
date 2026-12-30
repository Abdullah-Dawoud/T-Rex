using System.Text.RegularExpressions;
using Trex.Core.Sessions;

namespace Trex.Core.Projects;

/// <summary>
/// Folders a package manager fills: a Python environment under any name, node_modules. What an install puts there is not work anybody did,
/// so it is named as one installed folder and never listed file by file.
/// </summary>
public static partial class LibraryFolders
{
    [GeneratedRegex(@"^(?<root>.+?)/(?:Lib|lib(?:64)?/python[\d.]+)/site-packages/|^(?<root>(?:.*?/)?node_modules)/|^(?<root>.+?)/pyvenv\.cfg$", RegexOptions.CultureInvariant)]
    private static partial Regex Inside();

    /// <summary>True for a folder that is an environment or a package folder, whatever it is called.</summary>
    public static bool Is(string directory)
    {
        var name = Path.GetFileName(directory.TrimEnd('/', '\\'));
        return name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) || name.Equals("site-packages", StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(directory, "pyvenv.cfg")) || Directory.Exists(Path.Combine(directory, "conda-meta"));
    }

    /// <summary>The library folders in the top levels of a project, relative to it.</summary>
    public static IReadOnlyList<string> Find(string root)
    {
        var found = new List<string>();
        void Look(string directory, int depth)
        {
            IEnumerable<string> folders;
            try { folders = Directory.EnumerateDirectories(directory).Take(400).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            foreach (var folder in folders)
            {
                if (found.Count >= 20) return;
                if (Is(folder)) found.Add(Path.GetRelativePath(root, folder).Replace('\\', '/'));
                else if (depth < 3 && !Path.GetFileName(folder).StartsWith('.') && !ProjectScanner.DefaultIgnored.Contains(Path.GetFileName(folder))) Look(folder, depth + 1);
            }
        }
        if (Directory.Exists(root)) Look(Path.GetFullPath(root), 0);
        return found;
    }

    /// <summary>Splits recorded changes into the work itself and the library folders the rest belongs to.</summary>
    public static (List<FileChange> Work, List<string> Libraries) Split(IReadOnlyList<FileChange> changes)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
            if (Inside().Match(change.Path) is { Success: true } match) roots.Add(match.Groups["root"].Value);
        if (roots.Count == 0) return ([.. changes], []);
        return (changes.Where(change => !roots.Any(root => change.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))).ToList(), roots.Order().ToList());
    }

    /// <summary>Takes library files out of a saved chat that an earlier version filled with them.</summary>
    public static void Clean(Session session)
    {
        if (session.Changes.Count == 0) return;
        var (work, libraries) = Split(session.Changes);
        if (libraries.Count == 0) return;
        session.Changes = work;
        session.InstalledFolders = session.InstalledFolders.Union(libraries, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
