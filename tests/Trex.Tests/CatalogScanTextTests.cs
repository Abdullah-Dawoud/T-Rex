using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// The scan line says what was scanned and what was found, and nothing more. These tests hold it to that: the line appears only
/// while the scan still describes the entry's own commit and hashes, a stale one disappears rather than reading as current, and
/// the wording never claims a skill is safe.
/// </summary>
public class CatalogScanTextTests
{
    private const string Commit = "1843d18f0e0f0e0f0e0f0e0f0e0f0e0f0e0f0e0f";

    private static SkillManifest Entry(CatalogScan? scan) => new()
    {
        Id = "example", Name = "Example", Kind = SkillKind.Instructions, Version = "1.0",
        Source = new SkillSource
        {
            Repository = "github/example", Commit = Commit,
            Files = [new CatalogFile { Path = "SKILL.md", Sha256 = "aa", Size = 10 }],
        },
        Scan = scan,
    };

    private static CatalogScan Scan(int medium = 1) => new()
    {
        Scanner = new CatalogScanScanner { Id = "cisco-skill-scanner", Name = "Cisco Skill Scanner", Version = "2.3.2" },
        Commit = Commit,
        ScannedOn = "2026-12-08",
        Counts = new CatalogScanCounts { Medium = medium },
        Verdict = "reviewed",
        Files = [new CatalogScanFile { Path = "SKILL.md", Sha256 = "aa" }],
        Findings = medium == 0
            ? []
            : [new CatalogScanFinding { Severity = "medium", Title = "Reads a URL", File = "SKILL.md", Recommendation = "disclosed in the entry" }],
    };

    [Fact]
    public void A_current_scan_prints_one_line_saying_what_was_scanned_and_found()
    {
        var line = CatalogScanText.Line(Entry(Scan()));

        Assert.Equal("Scanned · Cisco Skill Scanner 2.3.2 · commit 1843d18 · 0 high, 1 medium, 0 low · reviewed", line);
    }

    [Fact]
    public void The_line_never_says_the_skill_is_safe()
    {
        var line = CatalogScanText.Line(Entry(Scan()))!;

        Assert.DoesNotContain("safe", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("safe", CatalogScanText.Findings(Entry(Scan())), StringComparison.OrdinalIgnoreCase);
        // The one place the word belongs is the sentence that refuses to make the claim.
        Assert.Contains("not that this skill is safe", CatalogScanText.Note);
    }

    [Fact]
    public void An_entry_with_no_scan_says_plainly_that_it_was_not_scanned()
    {
        Assert.Equal("Not scanned.", CatalogScanText.Line(Entry(null)));
        Assert.Equal("", CatalogScanText.Findings(Entry(null)));
    }

    [Fact]
    public void A_scan_of_another_commit_is_not_shown_at_all()
    {
        var scan = Scan();
        scan.Commit = "0000000000000000000000000000000000000000";

        Assert.Null(CatalogScanText.Line(Entry(scan)));
        Assert.False(CatalogScanText.IsCurrent(Entry(scan)));
        Assert.Equal("", CatalogScanText.Findings(Entry(scan)));
    }

    [Fact]
    public void A_scan_whose_file_hash_differs_is_not_shown_at_all()
    {
        var scan = Scan();
        scan.Files[0].Sha256 = "bb";

        Assert.Null(CatalogScanText.Line(Entry(scan)));
        Assert.False(CatalogScanText.IsCurrent(Entry(scan)));
    }

    [Fact]
    public void Counts_that_disagree_with_the_findings_listed_are_not_shown()
    {
        var scan = Scan(medium: 0);
        scan.Counts.Medium = 1;

        Assert.Null(CatalogScanText.Line(Entry(scan)));
        Assert.False(CatalogScanText.IsCurrent(Entry(scan)));
    }

    [Fact]
    public void A_scan_with_no_findings_says_so_rather_than_showing_nothing()
    {
        Assert.Equal("No findings were recorded for this commit.", CatalogScanText.Findings(Entry(Scan(medium: 0))));
    }

    [Fact]
    public void The_findings_are_listed_one_per_line_behind_the_scan_line()
    {
        var findings = CatalogScanText.Findings(Entry(Scan()));

        Assert.Contains("Medium", findings);
        Assert.Contains("SKILL.md", findings);
        Assert.Contains("Reads a URL", findings);
        Assert.Contains("disclosed in the entry", findings);
    }

    [Fact]
    public void A_scan_is_never_current_when_the_entry_pins_nothing()
    {
        var entry = new SkillManifest { Id = "local", Kind = SkillKind.Mcp, Scan = Scan() };

        Assert.Null(CatalogScanText.Line(entry));
        Assert.False(CatalogScanText.IsCurrent(entry));
    }

    [Fact]
    public void A_critical_finding_is_counted_and_named_on_the_line()
    {
        var scan = Scan(medium: 0);
        scan.Counts.Critical = 1;
        scan.Findings.Add(new CatalogScanFinding { Severity = "critical", Title = "Runs a downloaded binary", File = "SKILL.md", Recommendation = "not installed here" });

        Assert.Equal("Scanned · Cisco Skill Scanner 2.3.2 · commit 1843d18 · 1 critical, 0 high, 0 medium, 0 low · reviewed", CatalogScanText.Line(Entry(scan)));
    }

    [Fact]
    public void A_clean_scan_does_not_gain_the_word_critical()
    {
        var line = CatalogScanText.Line(Entry(Scan()))!;

        Assert.DoesNotContain("critical", line);
        Assert.Contains("0 high, 1 medium, 0 low", line);
    }

    [Fact]
    public void A_producers_casing_never_hides_the_line()
    {
        var scan = Scan(medium: 0);
        scan.Counts.High = 1;
        scan.Findings.Add(new CatalogScanFinding { Severity = "High", Title = "Writes outside the project", File = "SKILL.md", Recommendation = "disclosed in the entry" });

        Assert.NotNull(CatalogScanText.Line(Entry(scan)));
        Assert.True(CatalogScanText.IsCurrent(Entry(scan)));
    }

    [Fact]
    public void Info_is_listed_but_not_counted()
    {
        var scan = Scan(medium: 0);
        scan.Findings.Add(new CatalogScanFinding { Severity = "info", Title = "Reads a public page", File = "SKILL.md", Recommendation = "nothing to do" });

        Assert.Equal("Scanned · Cisco Skill Scanner 2.3.2 · commit 1843d18 · 0 high, 0 medium, 0 low · reviewed", CatalogScanText.Line(Entry(scan)));
        Assert.Contains("Reads a public page", CatalogScanText.Findings(Entry(scan)));
    }

    [Fact]
    public void A_severity_nobody_defined_hides_the_line()
    {
        var scan = Scan(medium: 0);
        scan.Findings.Add(new CatalogScanFinding { Severity = "severe", Title = "Something", File = "SKILL.md", Recommendation = "unknown" });

        Assert.Null(CatalogScanText.Line(Entry(scan)));
    }
}
