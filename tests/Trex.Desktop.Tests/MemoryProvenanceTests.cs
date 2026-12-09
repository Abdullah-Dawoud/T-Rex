using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Trex.Core.Memory;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// A memory record's source used to print its 64-character fingerprint under "Source provenance". A person cannot read, compare or use that value,
/// and Verify is what checks it, so the line now says what the fingerprint is for instead of printing it.
/// </summary>
public sealed class MemoryProvenanceTests
{
    private static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void The_provenance_lines_say_what_a_person_can_check_and_never_print_the_fingerprint()
    {
        var hash = Fingerprint("notes/plan.md");
        var lines = MemoryPage.ProvenanceLines(new MemorySource("file", "notes/plan.md", "notes/plan.md", hash));
        Assert.Contains("Type: file", lines);
        Assert.Contains(lines, line => line.Contains("fingerprint", StringComparison.Ordinal));
        Assert.Contains("Source is available", lines);
        Assert.DoesNotContain(lines, line => line.Contains(hash, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, line => Regex.IsMatch(line, "[0-9A-Fa-f]{16,}"));
    }

    [Fact]
    public void A_record_without_a_source_file_says_nothing_about_a_fingerprint_and_a_missing_source_says_so()
    {
        Assert.DoesNotContain(MemoryPage.ProvenanceLines(new MemorySource("user", "statement", "Explicit user statement")),
            line => line.Contains("fingerprint", StringComparison.Ordinal));
        Assert.Contains("Original source is unavailable",
            MemoryPage.ProvenanceLines(new MemorySource("file", "gone.md", "gone.md", Fingerprint("gone.md"), Available: false)));
    }
}
