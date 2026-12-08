namespace Trex.Desktop.Pages;

/// <summary>
/// The words for each memory section, in the order they are offered.
/// The ids are what the page compares against; these labels are what a person reads.
/// One table so the section list and the shortcut buttons cannot name the same section two ways.
/// </summary>
internal static class MemorySectionNames
{
    public static readonly string[] Order =
        ["Overview", "Projects", "Global", "Decisions", "Knowledge Graph", "Timeline", "Sources", "Search", "Code", "Candidates", "Attention", "Archived", "Past state"];

    public static string Label(string id) => id switch
    {
        "Projects" => "Project knowledge",
        "Global" => "Global knowledge",
        "Knowledge Graph" => "Knowledge graph",
        "Timeline" => "Recent work",
        "Candidates" => "Suggestions to review",
        "Attention" => "Needs attention",
        "Archived" => "Archived knowledge",
        _ => id,
    };
}
