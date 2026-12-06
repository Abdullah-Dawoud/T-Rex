using System.Text.RegularExpressions;

namespace Trex.Tests;

/// <summary>
/// Work order items 14 and 15: T-Rex does not intercept a native agent's own shell, so no product string or document may promise that
/// payments, credentials, publishing or other sensitive actions always ask without saying that the promise covers only T-Rex's own tools.
/// </summary>
public sealed class ConsentClaimTests
{
    private static readonly Regex Promise = new(@"(payments|publishing|sensitive actions|sensitive and unclassified actions|commands, scripts, network)[^.]*\b(still|always) asks?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static IEnumerable<string> Sources()
    {
        var root = ReleaseSigningTests.RepositoryRoot();
        var code = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
        // Published release notes describe their own release and are not rewritten.
        var docs = Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}release-notes{Path.DirectorySeparatorChar}"));
        return code.Concat(docs);
    }

    [Fact]
    public void No_string_promises_that_sensitive_actions_ask_without_naming_what_the_promise_covers()
    {
        var unqualified = Sources()
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (path, line, index)))
            .Where(item => Promise.IsMatch(item.line) && !item.line.Contains("own tools", StringComparison.Ordinal) && !item.line.Contains("own shell", StringComparison.Ordinal))
            .Select(item => $"{Path.GetRelativePath(ReleaseSigningTests.RepositoryRoot(), item.path)}:{item.index + 1}")
            .ToList();
        Assert.True(unqualified.Count == 0, "Unqualified approval promise at: " + string.Join(", ", unqualified));
    }
}
