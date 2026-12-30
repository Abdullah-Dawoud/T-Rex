using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The four words a run can be given live in one place, RunOutcomeWords. A view that writes one of them out itself is a
/// second table, and a second table is how a finished group kept saying "Finished" in a badge while the row above it said
/// "Completed". This reads the source, in the spirit of ReviewOutcomeReadsOneWayTests, so a sixth surface cannot appear
/// quietly: adding one means adding it to the list below, on purpose, where a reviewer sees it.
/// </summary>
public sealed class RunWordLiteralsTests
{
    private static readonly string[] Words = ["Completed", "Not finished", "Stopped by you", "Incomplete"];

    /// <summary>Files that put a word for a run in front of a person. Each one takes its word from the table.</summary>
    private static readonly string[] Surfaces =
    [
        "src/Trex.Core/Sessions/SessionModel.cs",
        "src/Trex.Desktop/Pages/ActivityProjection.cs",
        "src/Trex.Desktop/Pages/LiveActivityHeader.cs",
        "src/Trex.Desktop/Pages/RuntimeDetailsView.Blocks.cs",
        "src/Trex.Desktop/Pages/TaskContributionView.cs",
        "src/Trex.Desktop/Pages/UsageContributionView.cs",
    ];

    /// <summary>
    /// The one badge that says "Failed" about how many errors a group holds, not about how a run ended. Anything else in a
    /// badge has to come from the table.
    /// </summary>
    private static readonly string[] AllowedInBadges = ["badges.Add((\"Failed\", Tone.Danger, failures));"];

    [Fact]
    public void Every_surface_that_names_a_run_reads_the_word_from_the_table()
    {
        foreach (var surface in Surfaces)
        {
            var code = Code(surface);
            Assert.True(code.Contains("RunOutcomeWords", StringComparison.Ordinal) || code.Contains("SessionStatusText.Label", StringComparison.Ordinal),
                surface + " shows a run's word but does not read it from RunOutcomeWords.");
        }
    }

    [Fact]
    public void Only_the_table_writes_the_word_that_claims_a_person_stopped_a_run()
    {
        // The other three are also codes the engine records, so they turn up as data. This one is display only, and it is
        // the one a hand-written copy would most easily get wrong: it says a person did something they may not have done.
        var offenders = Files()
            .Where(file => file != "src/Trex.Core/Sessions/RunOutcomeWords.cs")
            .Where(file => Code(file).Contains("\"Stopped by you\"", StringComparison.Ordinal))
            .ToArray();
        Assert.True(offenders.Length == 0,
            "These files write \"Stopped by you\" themselves instead of reading RunOutcomeWords.StoppedByYou: " + string.Join(", ", offenders));
    }

    [Fact]
    public void A_run_word_is_not_written_into_a_badge()
    {
        var offenders = new List<string>();
        foreach (var file in Surfaces.Where(path => path.StartsWith("src/Trex.Desktop/", StringComparison.Ordinal)))
        {
            foreach (var line in Code(file).Split('\n'))
            {
                if (AllowedInBadges.Any(allowed => line.Contains(allowed, StringComparison.Ordinal))) continue;
                if (!line.Contains(", Tone.", StringComparison.Ordinal) && !line.Contains("Kit.Badge(", StringComparison.Ordinal)) continue;
                foreach (var word in Words)
                    if (line.Contains('"' + word + '"', StringComparison.Ordinal) || line.Contains('"' + word + " · ", StringComparison.Ordinal))
                        offenders.Add(file + ": " + line.Trim());
            }
        }
        Assert.True(offenders.Count == 0, "A badge writes a run word itself: " + string.Join(" | ", offenders));
    }

    [Fact]
    public void The_words_themselves_are_declared_once()
    {
        var table = Code("src/Trex.Core/Sessions/RunOutcomeWords.cs");
        Assert.Contains("public const string Completed = \"Completed\";", table);
        Assert.Contains("public const string Failed = \"Not finished\";", table);
        Assert.Contains("public const string StoppedByYou = \"Stopped by you\";", table);
        Assert.Contains("public const string Incomplete = \"Incomplete\";", table);
    }

    private static string Code(string relative)
    {
        var text = File.ReadAllText(Path.Combine(Root(), relative));
        // Comments talk about the words on purpose, so they are not source. Only code counts here.
        var kept = text.Split('\n').Select(line =>
        {
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) return "";
            var inline = line.IndexOf(" //", StringComparison.Ordinal);
            return inline >= 0 ? line[..inline] : line;
        });
        return string.Join("\n", kept);
    }

    private static IEnumerable<string> Files()
    {
        var root = Root();
        return Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(relative => !relative.Contains("/obj/", StringComparison.Ordinal) && !relative.Contains("/bin/", StringComparison.Ordinal))
            .OrderBy(relative => relative, StringComparer.Ordinal);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return directory.FullName;
    }
}
