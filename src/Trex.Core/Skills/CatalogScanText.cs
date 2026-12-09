namespace Trex.Core.Skills;

/// <summary>
/// Wording for the scan line on a catalogue entry. A scan is evidence someone produced outside T-Rex against a named commit and
/// named file hashes, so the line says what was scanned and what was found and never that a skill is safe. It is shown only while
/// it still describes this entry: the same commit, the same files with the same hashes, and counts that agree with the findings
/// listed. A scan that no longer matches is not shown at all, because a stale line would state something untrue about this entry.
/// </summary>
public static class CatalogScanText
{
    private static readonly string[] Severities = ["high", "medium", "low"];

    /// <summary>True when the entry carries a scan that still describes exactly what this entry pins.</summary>
    public static bool IsCurrent(SkillManifest manifest) => manifest.Scan is { } scan && Problems(manifest, scan).Count == 0;

    /// <summary>
    /// The one line for the card: "Scanned · Cisco Skill Scanner 2.3.2 · commit 1843d18 · 0 high, 2 medium, 1 low · reviewed".
    /// "Not scanned." when the entry carries no scan, and null when it carries one that no longer matches, so a stale scan is not
    /// shown rather than shown wrong.
    /// </summary>
    public static string? Line(SkillManifest manifest) => manifest.Scan is null ? "Not scanned." : IsCurrent(manifest) ? Describe(manifest.Scan) : null;

    /// <summary>
    /// What the scanner recorded, one line per finding, for the place the person reads the entry in full. Empty when there is
    /// nothing to show: no scan, a scan that no longer matches, or a scan that found nothing.
    /// </summary>
    public static string Findings(SkillManifest manifest)
    {
        if (!IsCurrent(manifest)) return "";
        var scan = manifest.Scan!;
        if (scan.Findings.Count == 0) return "No findings were recorded for this commit.";
        return string.Join("\n", scan.Findings.Select(finding => string.Join(" · ", new[]
        {
            Title(finding.Severity),
            finding.Title,
            finding.File,
            finding.Recommendation,
        }.Where(part => part.Length > 0))));
    }

    /// <summary>The plain sentence that keeps the line from reading as a safety claim, shown under it where the entry is read in full.</summary>
    public const string Note = "Recorded by whoever ran the scan, against the commit and file hashes above. It says what was found, not that this skill is safe.";

    private static string Describe(CatalogScan scan) => string.Join(" · ", new[]
    {
        "Scanned",
        (scan.Scanner.Name + " " + scan.Scanner.Version).Trim(),
        "commit " + Short(scan.Commit),
        $"{scan.Counts.High} high, {scan.Counts.Medium} medium, {scan.Counts.Low} low",
        scan.Verdict,
    }.Where(part => part.Length > 0));

    private static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;

    private static string Title(string severity) => severity.Length == 0 ? severity : char.ToUpperInvariant(severity[0]) + severity[1..];

    /// <summary>Everything that has to hold before the line may be shown. Empty means the scan describes this entry as it stands.</summary>
    private static List<string> Problems(SkillManifest manifest, CatalogScan scan)
    {
        var problems = new List<string>();
        if (manifest.Source is not { } source) { problems.Add("no pinned source"); return problems; }
        if (scan.Commit != source.Commit) problems.Add("scanned commit differs from the pinned commit");
        if (scan.Scanner.Name.Length == 0 || scan.Scanner.Version.Length == 0) problems.Add("scanner is unnamed");
        if (scan.ScannedOn.Length == 0) problems.Add("scan has no date");
        var pinned = source.Files.Select(file => (file.Path, file.Sha256)).Concat(source.ExtraFiles.Select(extra => (extra.To, extra.Sha256))).ToList();
        if (pinned.Count != scan.Files.Count) problems.Add("scanned file count differs from the pinned file count");
        foreach (var (path, hash) in pinned)
            if (scan.Files.Count(scanned => scanned.Path == path && scanned.Sha256 == hash) != 1) problems.Add("scanned hash differs for " + path);
        if (scan.Findings.Any(finding => !Severities.Contains(finding.Severity))) problems.Add("a finding has an unknown severity");
        if (scan.Counts.High != scan.Findings.Count(finding => finding.Severity == "high")
            || scan.Counts.Medium != scan.Findings.Count(finding => finding.Severity == "medium")
            || scan.Counts.Low != scan.Findings.Count(finding => finding.Severity == "low")) problems.Add("counts disagree with the findings listed");
        return problems;
    }
}
