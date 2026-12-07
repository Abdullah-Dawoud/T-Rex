using System.Text.RegularExpressions;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Core.Teams;

/// <summary>The teams Auto chose for one request, and why. Skipped teams are listed too, so the plan can say what it left out.</summary>
public sealed record AutoSelection(IReadOnlyList<string> TeamIds, IReadOnlyDictionary<string, string> Reasons, IReadOnlyList<string> Skipped)
{
    public string Describe(Func<string, string> nameOf) =>
        "AUTO TEAM SUGGESTION (matched from words in the request before any model read it; the planner confirms or changes it): "
        + string.Join("; ", TeamIds.Select(id => nameOf(id) + " - " + Reasons[id]))
        + (Skipped.Count > 0 ? ". Not used: " + string.Join("; ", Skipped) : "") + ".";
}

public sealed record AutoResolution(JobTeam Team, AutoSelection Selection);

/// <summary>
/// "Auto (Smart Multi-Team)": T-Rex reads the request and combines the specialist teams it needs into one team for that request.
/// The choice is rule-based and free of cost: no model call, nothing is sent anywhere. 3D is selected only when the request asks for it.
/// Each team is scored: a specific cue counts <see cref="Strong"/> points, an ambiguous word ("script", "edit", "copy", "sound") counts
/// <see cref="Weak"/>. A team is used only when its score reaches <see cref="Threshold"/>, so one ambiguous word never forms a team.
/// </summary>
public static partial class AutoTeams
{
    public const string Id = "auto";
    public const string Name = "Auto (Smart Multi-Team)";
    public const int MaximumTeams = 6;
    /// <summary>A production uses its whole pipeline: creative direction, copy, graphics, 3D, video, sound and production QA.</summary>
    public const int MaximumProductionTeams = 7;
    public const int Strong = 2, Weak = 1, Threshold = 2;

    /// <summary>A stand-in team the picker hands back when the user chooses Auto. It is never run; the request resolves the real teams.</summary>
    public static JobTeam Marker { get; } = JobTeamCatalog.Get("software-builder")! with
    {
        Id = Id, Name = Name, OriginId = "", Summary = "T-Rex picks and combines the right teams for each request.",
    };

    public static bool IsAuto(string? id) => string.Equals(id, Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when Auto is the team mode of this project (or of the app when there is no project). See <see cref="TeamChoice"/>.</summary>
    public static bool IsActive(TrexSettings settings, ProjectProfile? project) => TeamChoice.For(settings, project).IsAuto;

    private static Regex Rule(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>Specific cues (strong) and ambiguous cues (weak) for one team. Each distinct weak word counts once.</summary>
    private sealed record Cues(Regex Specific, Regex? Ambiguous = null)
    {
        public int Score(string request)
        {
            var score = Specific.IsMatch(request) ? Strong : 0;
            if (Ambiguous is not null)
                score += Ambiguous.Matches(request).Select(match => match.Value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Count() * Weak;
            return score;
        }

        public bool Passes(string request) => Score(request) >= Threshold;
    }

    private static readonly Cues Advertising = new(
        Rule(@"\b(?:advertis\w*|adverts?|commercials?|ad campaigns?|marketing|slogans?|taglines?|copywriting|promos?|branding|social (?:media )?posts?)\b|إعلان|اعلان|دعاية|حملة إعلانية"),
        Rule(@"\b(?:ads?|campaigns?|copy|scripts?|brand)\b"));
    private static readonly Cues Graphics = new(
        Rule(@"\b(?:posters?|logos?|graphics?|storyboards?|thumbnails?|banners?|illustrations?|mock-?ups?|moodboards?|key ?art|photography)\b|شعار|بوستر"),
        Rule(@"\b(?:images?|photos?|pictures?)\b|صور"));
    private static readonly Cues Video = new(
        Rule(@"\b(?:videos?|films?|footage|trailers?|teasers?|montage|cinemat\w*|mp4|reels?)\b|فيديو|فيلم|مونتاج"),
        Rule(@"\b(?:clips?|edit(?:ing)?|animation|motion|subtitles?|captions?|commercials?|ads?)\b"));
    private static readonly Cues Voice = new(
        Rule(@"\b(?:voice-?overs?|narrat\w*|tts|text[- ]to[- ]speech|dubb(?:ed|ing)?|soundtracks?|jingles?|podcasts?)\b|تعليق صوتي|موسيقى"),
        Rule(@"\b(?:audio|music|sound|speech|voice)\b|صوت"));
    private static readonly Cues Research = new(
        Rule(@"\b(?:research|market analysis|fact[- ]check\w*|competitor\w*|literature review)\b|بحث"),
        Rule(@"\b(?:sources?|survey|benchmark)\b"));
    private static readonly Cues Software = new(
        Rule(@"\b(?:bugs?|refactor\w*|compile|unit tests?|codebase|repository|stack trace|pull request|typescript|javascript|c#|backend|frontend|endpoint)\b|\.net\b"),
        Rule(@"\b(?:repo|function|exception|commit|python|react|sql|api|code|scripts?)\b"));
    private static readonly Cues Documents = new(
        Rule(@"\b(?:docx|word document|presentation|slides|spreadsheet|proposal)\b"),
        Rule(@"\b(?:memo|report|pdf)\b"));
    private static readonly Cues Data = new(
        Rule(@"\b(?:csv|dataset|data analysis|statistics|regression|pivot table)\b"),
        Rule(@"\b(?:dashboard|chart|pivot)\b"));
    private static readonly Cues Security = new(
        Rule(@"\b(?:vulnerabilit\w*|security review|threat model|exploit|cve|penetration test\w*)\b"),
        Rule(@"\b(?:security|secure)\b"));
    private static readonly Cues Devops = new(
        Rule(@"\b(?:ci/cd|docker|kubernetes|release notes|rollback|deployment)\b"),
        Rule(@"\b(?:deploy|pipeline|release)\b"));
    private static readonly Cues Cad = new(Rule(@"\b(?:cad|dxf|openscad|freecad|mechanical part|3d print\w*)\b"));
    private static readonly Cues Architecture = new(
        Rule(@"\b(?:floor ?plans?|interior design|bim|revit)\b"),
        Rule(@"\b(?:architectur\w*|building)\b"));

    /// <summary>The score of each team cue set for a request. For diagnostics and tests.</summary>
    public static IReadOnlyDictionary<string, int> Scores(string request) => new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["advertising-marketing"] = Advertising.Score(request), ["graphic-design-photo"] = Graphics.Score(request),
        ["video-cinematography"] = Video.Score(request), ["voice-sound"] = Voice.Score(request), ["research-lab"] = Research.Score(request),
        ["software-builder"] = Software.Score(request), ["document-office"] = Documents.Score(request), ["data-analyst"] = Data.Score(request),
        ["security-review"] = Security.Score(request), ["devops-release"] = Devops.Score(request), ["engineering-cad"] = Cad.Score(request),
        ["architecture-visualization"] = Architecture.Score(request),
    };

    /// <summary>
    /// True when the request says it does not want a script or copy: "no script", "without a script", "skip the copy", "don't write any
    /// copy", "do not need a script". Other phrasings are left to the model's confirmation of the selection.
    /// </summary>
    internal static bool DeclinesCopy(string request) => Regex.IsMatch(request ?? "",
        @"\b(?:no|without|skip(?:ping)?|omit(?:ting)?|leave out|(?:do(?:es)?\s*n['’]?o?t|never)\s+(?:write|need|want|include|add|use|have))\s+(?:(?:a|an|any|the|me)\s+)*(?:voice-?over\s+)?(?:script|copy|copywriting)\b",
        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));

    /// <summary>Chooses the teams for a request. An empty list means general work: no team passes the threshold.</summary>
    public static AutoSelection Select(string request, Func<string, bool>? exists = null)
    {
        request ??= "";
        exists ??= id => JobTeamCatalog.Get(id) is not null;
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        var skipped = new List<string>();
        void Add(string id, string reason) { if (exists(id) && !reasons.ContainsKey(id)) reasons[id] = reason; }

        var advertising = Advertising.Passes(request);
        var graphics = Graphics.Passes(request);
        var video = Video.Passes(request);
        var voice = Voice.Passes(request);
        var wants3D = CreativeProduction.Requests3D(request);
        var production = CreativeProduction.IsProduction(request, null) || video && (advertising || voice);

        if (production || wants3D && (video || advertising))
        {
            Add("creative-director", "turns the brief into a plan, a technique per shot and a style guide");
            if (advertising && !DeclinesCopy(request))
                Add("advertising-marketing", "writes the script, narration lines and on-screen copy");
            if (graphics) Add("graphic-design-photo", "makes the storyboard frames, stills and graphics");
            if (wants3D) Add("modeling-animation", "the request asks for 3D, so it builds the scene and renders");
            else skipped.Add("3D Modeling & Animation (3D was not requested)");
            if (video || production) Add("video-cinematography", "assembles shots, titles, transitions and exports the video");
            if (voice) Add("voice-sound", "records or synthesizes the voice-over, music and sound, and mixes them");
            else skipped.Add("Voice & Sound (no voice-over, music or audio was requested)");
            if (reasons.Count >= 2) Add("production-qa", "probes the final file, inspects frames and audio, and sends fixes back");
        }
        else
        {
            if (graphics) Add("graphic-design-photo", "makes the images and graphics");
            if (advertising && !DeclinesCopy(request)) Add("advertising-marketing", "writes the copy and campaign material");
            if (voice) Add("voice-sound", "works on voice and audio");
            if (video) Add("video-cinematography", "works on video");
            if (wants3D) Add("modeling-animation", "the request asks for 3D");
            if (Research.Passes(request)) Add("research-lab", "gathers and checks sources");
            if (Software.Passes(request)) Add("software-builder", "writes and tests the code");
            if (Documents.Passes(request)) Add("document-office", "drafts and formats the document");
            if (Data.Passes(request)) Add("data-analyst", "analyses the data reproducibly");
            if (Security.Passes(request)) Add("security-review", "reviews for security problems");
            if (Devops.Passes(request)) Add("devops-release", "prepares and checks the release");
            if (Cad.Passes(request)) Add("engineering-cad", "handles the CAD work");
            if (Architecture.Passes(request)) Add("architecture-visualization", "handles the architecture and visualization");
        }
        // The pipeline order of a production, then the rest in the order they matched. The first team is the primary one.
        var order = new[] { "creative-director", "advertising-marketing", "graphic-design-photo", "modeling-animation", "video-cinematography", "voice-sound", "production-qa" };
        var matched = order.Where(reasons.ContainsKey).Concat(reasons.Keys.Except(order)).ToArray();
        // A production keeps its whole pipeline: production QA is the team that probes the final file, so it is never the one cut.
        var cap = production ? MaximumProductionTeams : MaximumTeams;
        var ids = matched.Take(cap).ToArray();
        List<string> notes = production ? skipped : [];
        notes.AddRange(matched.Skip(cap).Select(id => $"{id} (matched, but a request combines at most {cap} teams)"));
        return new(ids, ids.ToDictionary(id => id, id => reasons[id]), notes);
    }

    /// <summary>
    /// For Auto: the combined team for this request, or null when Auto is not the team in use or nothing fits (general work then applies).
    /// One match uses that team alone; two or more are combined the same way "Combine Teams" does it, but only for this request.
    /// </summary>
    public static AutoResolution? Resolve(TrexSettings settings, ProjectProfile? project, string request)
    {
        if (!IsActive(settings, project)) return null;
        var catalog = DepartmentCustomization.Catalog(settings, project);
        var selection = Select(request, id => catalog.Any(team => team.Id == id));
        if (selection.TeamIds.Count == 0) return null;
        var teams = selection.TeamIds.Select(id => catalog.First(team => team.Id == id)).ToList();
        var team = teams.Count == 1 ? teams[0] : DepartmentCustomization.Compose(teams, "Auto · " + string.Join(" + ", teams.Select(item => item.Name))) with { Id = "auto-run" };
        return new(team, selection);
    }
}
