using System.Text.RegularExpressions;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 9: docs/INSTALL.md called 2.0.0 a pre-release, its copy-paste commands named 2.0.0 packages that no
/// release carries any more, and it linked to a README anchor that does not exist. The page must not pin a version in
/// its commands, and every relative link must resolve to a file and heading in the repository.
/// </summary>
public sealed partial class InstallDocTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void The_install_page_names_no_fixed_version_in_its_text_or_commands()
    {
        var page = File.ReadAllText(Path.Combine(Root, "docs", "INSTALL.md"));
        Assert.Empty(Version().Matches(page).Select(match => match.Value));
    }

    /// <summary>
    /// The README is the first page a visitor reads, and the rule that keeps docs/INSTALL.md honest applies to it too: no hand-written
    /// version, and one executable name per platform. The review package's Trex.exe belongs in docs/DEVELOPMENT.md.
    /// </summary>
    [Fact]
    public void The_readme_pins_no_version_and_names_no_second_executable()
    {
        var page = File.ReadAllText(Path.Combine(Root, "README.md"));
        Assert.Empty(Version().Matches(page).Select(match => match.Value));
        Assert.DoesNotContain("trex.exe", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_relative_link_on_the_install_page_resolves_to_a_file_and_heading()
    {
        var page = Path.Combine(Root, "docs", "INSTALL.md");
        var broken = new List<string>();
        foreach (Match link in Link().Matches(File.ReadAllText(page)))
        {
            var target = link.Groups[1].Value;
            if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal)) continue;
            var hash = target.IndexOf('#');
            var file = hash < 0 ? target : target[..hash];
            var path = file.Length == 0 ? page : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, file));
            if (!File.Exists(path) && !Directory.Exists(path)) { broken.Add(target); continue; }
            if (hash >= 0 && !Anchors(path).Contains(target[(hash + 1)..])) broken.Add(target);
        }
        Assert.Empty(broken);
    }

    /// <summary>GitHub's heading anchors: lower case, punctuation other than '-' and '_' removed, spaces to '-'.</summary>
    private static HashSet<string> Anchors(string markdown) =>
        File.ReadAllLines(markdown)
            .Where(line => line.StartsWith('#'))
            .Select(line => line.TrimStart('#').Trim().ToLowerInvariant())
            .Select(heading => new string(heading.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Replace(' ', '-'))
            .ToHashSet();

    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return root!.FullName;
    }

    [GeneratedRegex(@"\b\d+\.\d+\.\d+\b")]
    private static partial Regex Version();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
