using System.Text.RegularExpressions;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Core.Teams;

/// <summary>The teams Auto chose for one request, and why. Skipped teams are listed too, so the plan can say what it left out.</summary>
public sealed record AutoSelection(IReadOnlyList<string> TeamIds, IReadOnlyDictionary<string, string> Reasons, IReadOnlyList<string> Skipped)
{
    public string Describe(Func<string, string> nameOf) =>
        "AUTO TEAM SELECTION (chosen from the request; plan only these teams): "
        + string.Join("; ", TeamIds.Select(id => nameOf(id) + " - " + Reasons[id]))
        + (Skipped.Count > 0 ? ". Not used: " + string.Join("; ", Skipped) : "") + ".";
}

public sealed record AutoResolution(JobTeam Team, AutoSelection Selection);

/// <summary>
/// "Auto (Smart Multi-Team)": T-Rex reads the request and combines the specialist teams it needs into one team for that request.
/// The choice is rule-based and free of cost: no model call, nothing is sent anywhere. 3D is selected only when the request asks for it.
/// </summary>
public static partial class AutoTeams
{
    public const string Id = "auto";
    public const string Name = "Auto (Smart Multi-Team)";
    public const int MaximumTeams = 6;

    /// <summary>A stand-in team the picker hands back when the user chooses Auto. It is never run; the request resolves the real teams.</summary>
    public static JobTeam Marker { get; } = JobTeamCatalog.Get("software-builder")! with
    {
        Id = Id, Name = Name, OriginId = "", Summary = "T-Rex picks and combines the right teams for each request.",
    };

    public static bool IsAuto(string? id) => string.Equals(id, Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when Auto is the team in use for this project (or for the app when there is no project).</summary>
    public static bool IsActive(TrexSettings settings, ProjectProfile? project) =>
        project?.UseGeneralWork != true && IsAuto(string.IsNullOrWhiteSpace(project?.Department) ? settings.ActiveJobTeam : project.Department);

    private static Regex Rule(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly Regex Advertising = Rule(@"\b(?:ads?|adverts?|advertis\w*|commercials?|campaigns?|slogans?|taglines?|copy(?:writing)?|scripts?|marketing|promos?|brand\w*|social posts?)\b|إعلان|اعلان|دعاية|حملة");
    private static readonly Regex Graphics = Rule(@"\b(?:images?|photos?|photography|pictures?|posters?|logos?|graphics?|storyboards?|thumbnails?|banners?|illustrations?|mock-?ups?|moodboards?|key ?art)\b|صور|شعار|بوستر");
    private static readonly Regex Video = Rule(@"\b(?:videos?|films?|footage|clips?|reels?|trailers?|teasers?|edit(?:ing)?|montage|cinemat\w*|animation|motion|mp4|subtitles?|captions?|commercials?|ads?|adverts?|advertisements?)\b|فيديو|فيلم|مونتاج|إعلان|اعلان");
    private static readonly Regex Voice = Rule(@"\b(?:voice-?overs?|narrat\w*|tts|text[- ]to[- ]speech|speech|dubb?(?:ing)?|audio|music|soundtrack|sound|jingle|podcast|voice)\b|تعليق صوتي|صوت|موسيقى");
    private static readonly Regex Research = Rule(@"\b(?:research|sources?|competitors?|market analysis|fact[- ]check|survey|benchmark)\b|بحث");
    private static readonly Regex Software = Rule(@"\b(?:bugs?|refactor\w*|compile|unit tests?|codebase|repository|repo|endpoint|function|stack trace|exception|pull request|commit|typescript|python|javascript|c#|\.net|react|sql|api|backend|frontend)\b");
    private static readonly Regex Documents = Rule(@"\b(?:docx|word document|memo|report|slides|presentation|proposal|spreadsheet|pdf)\b");
    private static readonly Regex Data = Rule(@"\b(?:csv|dataset|data analysis|statistics|regression|pivot|dashboard)\b");
    private static readonly Regex Security = Rule(@"\b(?:vulnerabilit\w*|security review|threat model|exploit|cve|penetration)\b");
    private static readonly Regex Devops = Rule(@"\b(?:deploy\w*|ci/cd|pipeline|docker|kubernetes|release notes|rollback)\b");
    private static readonly Regex Cad = Rule(@"\b(?:cad|dxf|openscad|freecad|mechanical part|3d print\w*)\b");
    private static readonly Regex Architecture = Rule(@"\b(?:floor ?plans?|architectur\w*|building|interior design|bim|revit)\b");

    /// <summary>Chooses the teams for a request. An empty list means general work: no team fits clearly.</summary>
    public static AutoSelection Select(string request, Func<string, bool>? exists = null)
    {
        request ??= "";
        exists ??= id => JobTeamCatalog.Get(id) is not null;
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var skipped = new List<string>();
        void Add(string id, string reason) { if (exists(id) && !reasons.ContainsKey(id)) reasons[id] = reason; }

        var production = CreativeProduction.IsProduction(request, null) || Video.IsMatch(request) && (Advertising.IsMatch(request) || Voice.IsMatch(request));
        var wants3D = CreativeProduction.Requests3D(request);
        var voice = Voice.IsMatch(request);
        var video = Video.IsMatch(request);

        if (production || wants3D && (video || Advertising.IsMatch(request)))
        {
            Add("creative-director", "turns the brief into a plan, a technique per shot and a style guide");
            if (Advertising.IsMatch(request) && !Regex.IsMatch(request, @"\bno (?:script|copy)\b", RegexOptions.IgnoreCase))
                Add("advertising-marketing", "writes the script, narration lines and on-screen copy");
            if (Graphics.IsMatch(request)) Add("graphic-design-photo", "makes the storyboard frames, stills and graphics");
            if (wants3D) Add("modeling-animation", "the request asks for 3D, so it builds the scene and renders");
            else skipped.Add("3D Modeling & Animation (3D was not requested)");
            if (video || production) Add("video-cinematography", "assembles shots, titles, transitions and exports the video");
            if (voice) Add("voice-sound", "records or synthesizes the voice-over, music and sound, and mixes them");
            else skipped.Add("Voice & Sound (no voice-over, music or audio was requested)");
            if (reasons.Count >= 2) Add("production-qa", "probes the final file, inspects frames and audio, and sends fixes back");
        }
        else
        {
            if (Graphics.IsMatch(request)) Add("graphic-design-photo", "makes the images and graphics");
            if (Advertising.IsMatch(request)) Add("advertising-marketing", "writes the copy and campaign material");
            if (voice) Add("voice-sound", "works on voice and audio");
            if (video) Add("video-cinematography", "works on video");
            if (wants3D) Add("modeling-animation", "the request asks for 3D");
            if (Research.IsMatch(request)) Add("research-lab", "gathers and checks sources");
            if (Software.IsMatch(request)) Add("software-builder", "writes and tests the code");
            if (Documents.IsMatch(request)) Add("document-office", "drafts and formats the document");
            if (Data.IsMatch(request)) Add("data-analyst", "analyses the data reproducibly");
            if (Security.IsMatch(request)) Add("security-review", "reviews for security problems");
            if (Devops.IsMatch(request)) Add("devops-release", "prepares and checks the release");
            if (Cad.IsMatch(request)) Add("engineering-cad", "handles the CAD work");
            if (Architecture.IsMatch(request)) Add("architecture-visualization", "handles the architecture and visualization");
        }
        // The pipeline order of a production, then the rest in the order they matched. The first team is the primary one.
        var order = new[] { "creative-director", "advertising-marketing", "graphic-design-photo", "modeling-animation", "video-cinematography", "voice-sound", "production-qa" };
        var ids = order.Where(reasons.ContainsKey).Concat(reasons.Keys.Except(order)).Take(MaximumTeams).ToArray();
        return new(ids, ids.ToDictionary(id => id, id => reasons[id]), production ? skipped : []);
    }

    /// <summary>
    /// For Auto: the combined team for this request, or null when Auto is not the team in use or nothing fits (general work then applies).
    /// One match uses that team alone; two or more are combined the same way "Combine Teams" does it, but only for this request.
    /// </summary>
    public static AutoResolution? Resolve(TrexSettings settings, ProjectProfile? project, string request)
    {
        if (!IsActive(settings, project)) return null;
        var selection = Select(request, id => DepartmentCustomization.Catalog(settings, project).Any(team => team.Id == id));
        if (selection.TeamIds.Count == 0) return null;
        var catalog = DepartmentCustomization.Catalog(settings, project);
        var teams = selection.TeamIds.Select(id => catalog.First(team => team.Id == id)).ToList();
        var team = teams.Count == 1 ? teams[0] : DepartmentCustomization.Compose(teams, "Auto · " + string.Join(" + ", teams.Select(item => item.Name))) with { Id = "auto-run" };
        return new(team, selection);
    }
}
