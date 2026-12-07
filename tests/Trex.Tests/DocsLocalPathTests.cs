using System.Text.RegularExpressions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 10: committed design notes carried absolute paths from the author's machine (with the Windows account
/// name) and linked to screenshots that were never committed. No document may name a user profile folder, and every
/// relative link in the docs tree must point at a file that exists in the repository.
/// </summary>
public sealed partial class DocsLocalPathTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void No_document_names_a_user_profile_folder()
    {
        var found = Markdown()
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line, index)))
            .Where(entry => ProfilePath().IsMatch(entry.line))
            .Select(entry => $"{Path.GetRelativePath(Root, entry.file)}:{entry.index + 1}")
            .ToList();
        Assert.Empty(found);
    }

    [Fact]
    public void Every_relative_link_in_the_docs_tree_points_at_a_file_that_exists()
    {
        var broken = new List<string>();
        foreach (var file in Markdown())
        {
            foreach (Match link in Link().Matches(File.ReadAllText(file)))
            {
                var target = link.Groups[1].Value;
                if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith('#') || target.StartsWith("mailto:", StringComparison.Ordinal)) continue;
                var path = Uri.UnescapeDataString(target.Split('#')[0]);
                var full = Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, path));
                if (Path.IsPathRooted(path) || !(File.Exists(full) || Directory.Exists(full))) broken.Add($"{Path.GetRelativePath(Root, file)}: {target}");
            }
        }
        Assert.Empty(broken);
    }

    private static IEnumerable<string> Markdown() => Directory.EnumerateFiles(Path.Combine(Root, "docs"), "*.md", SearchOption.AllDirectories);

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }

    // A drive-letter user profile (C:\Users\name, C:/Users/name) or a macOS home folder (/Users/name).
    [GeneratedRegex(@"(?i)\b[A-Z]:[\\/]+Users[\\/]+[^\\/\s<>`'""]+|(?<![\w.])/Users/[A-Za-z][^/\s]*/")]
    private static partial Regex ProfilePath();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
