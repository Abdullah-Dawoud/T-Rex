using System.Text.RegularExpressions;
using Trex.Core.Teams;

namespace Trex.Core.Orchestration;

/// <summary>
/// Recognises a request for media, for the access it needs and the teams offered. It writes nothing into any prompt: how the work is made is the agent's choice.
/// </summary>
public static partial class CreativeProduction
{
    public static readonly string[] CreativeTeamIds = ["creative-director", "advertising-marketing", "graphic-design-photo", "modeling-animation", "video-cinematography", "voice-sound", "production-qa"];

    [GeneratedRegex(@"\b(?:create|make|produce|generate|build|design|write|prepare|edit|render|record)\b[^.!?\r\n]{0,80}\b(?:ads?|adverts?|advertisements?|advertising|commercials?|promos?|trailers?|reels?|teasers?|videos?|storyboards?|voice-?overs?|campaigns?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex ProductionRequest();

    /// <summary>"I need an ad", "we want a video with a voice-over": a request to have media made. The article keeps "I want to understand video ads" out.</summary>
    [GeneratedRegex(@"\b(?:i|we)(?:'d| would)?\s+(?:need|want|like|require)\s+(?:to\s+(?:get|have|make)\s+)?(?:a|an|the|some)\s+[^.!?\r\n]{0,40}\b(?:ads?|adverts?|advertisements?|commercials?|promos?|trailers?|reels?|teasers?|videos?|voice-?overs?|storyboards?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex NeedsProduction();

    [GeneratedRegex(@"(?:أنشئ|اعمل|صمم|انتج|أنتج|اصنع|اكتب)[^.!؟\r\n]{0,60}(?:إعلان|اعلان|فيديو|فيلم|دعاية)", RegexOptions.CultureInvariant, 200)]
    private static partial Regex ArabicProductionRequest();

    [GeneratedRegex(@"\b3\s*-?\s*d\b|\bthree[\s-]dimensional\b|\bblender\b|\bcgi\b|\.(?:blend|glb|fbx)\b|ثلاثي(?:ة)?\s+الأبعاد|ثري\s*دي", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex ThreeD();

    [GeneratedRegex(@"\b(?:no|without|not|skip|avoid|don'?t|do\s+not)\s+(?:any\s+|the\s+)?(?:3\s*-?\s*d|blender|cgi)\b|\b2\s*-?\s*d\s+only\b|\b3\s*-?\s*d[\s-]+free\b|بدون\s+(?:ثلاثي|3d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex ThreeDRefused();

    /// <summary>True for a request to make an ad, video, storyboard or voice-over, or when a creative production team is selected.</summary>
    public static bool IsProduction(string request, JobTeam? team)
    {
        // A combined team (including the one Auto builds) counts when any team it combines is a production team.
        IReadOnlyList<string> ids = team is null ? [] : team.ComponentTeamIds.Count > 0 ? team.ComponentTeamIds : [team.OriginId.Length > 0 ? team.OriginId : team.Id];
        if (ids.Any(id => id is "creative-director" or "video-cinematography" or "voice-sound" or "production-qa")) return true;
        request ??= "";
        // A pattern that times out on a very long message means "not recognised as production", never a crash of the whole request.
        try { return ProductionRequest().IsMatch(request) || NeedsProduction().IsMatch(request) || ArabicProductionRequest().IsMatch(request); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The user explicitly asked for 3D work and did not rule it out.</summary>
    public static bool Requests3D(string request)
    {
        request ??= "";
        if (!ThreeD().IsMatch(request) || ThreeDRefused().IsMatch(request)) return false;
        // "...or include 3D elements if justified" is a permission, not a request. Only a sentence that names 3D without a condition counts.
        return Regex.Split(request, @"(?<=[.!?؟;\r\n])\s+").Any(sentence => ThreeD().IsMatch(sentence) && !ConditionalThreeD().IsMatch(sentence));
    }

    [GeneratedRegex(@"\b(?:if|when|unless|only\s+if)\s+(?:it\s+is\s+|they\s+are\s+|that\s+is\s+)?(?:justified|needed|necessary|appropriate|helpful|required|useful|worth)\b|\b(?:may|might|could|optional(?:ly)?|possibly|if\s+you\s+(?:want|like|think|decide))\b|\bor\s+(?:include|use|add)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex ConditionalThreeD();

    /// <summary>
    /// A program the user explicitly named in the request and this computer does not have. Nothing is inferred from the kind of request:
    /// a video, voice or image request never makes a particular program a requirement. Only an explicit request for 3D names Blender.
    /// </summary>
    public static IReadOnlyList<MissingCapability> Gaps(string request, bool blender)
    {
        request ??= "";
        var gaps = new List<MissingCapability>();
        if (Requests3D(request) && !blender)
            gaps.Add(new(NeededCapability.RunShell, "Blender is not installed", "You asked for 3D. T-Rex drives Blender in the background; review its install and access.", RecoveryKind.OpenProductionTools, "blender", Blocking: false));
        return gaps;
    }
}
