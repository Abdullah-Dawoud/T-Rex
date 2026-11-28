using System.Text.RegularExpressions;
using Trex.Core.Teams;

namespace Trex.Core.Orchestration;

/// <summary>
/// Planning rules for advertising and video requests. They are generic: nothing here knows a client, a product or a medium.
/// The leader plans from the request; these rules keep the plan to the teams the work needs, and keep 3D work out of a plan
/// unless the user asked for it or the leader writes down why 2D cannot deliver an essential asset.
/// </summary>
public static partial class CreativeProduction
{
    public const string ThreeDMarker = "3D-REQUIRED:";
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
    /// Told to every agent of a production run. Any model, including a text-only one, makes media by writing and running code in the project folder.
    /// This replaces "I can't generate video or audio". A missing program is reported by name so T-Rex can show an install button.
    /// </summary>
    public const string Bridge =
        "MEDIA: if your own tools can generate an image, clip, voice or music directly, use them: that is the best route. "
        + "Anything they cannot make, build with commands in the project folder, and never answer that you cannot. "
        + "Local options: video FFmpeg (or MoviePy, Remotion, Editly); voice Piper or espeak-ng; images Pillow, ImageMagick, SVG; 3D Blender scripts. "
        + "Check each file in the task that makes it (ffprobe for video); a trivial check is not a separate task. One clip or asset is one task. "
        + "If a program is missing, stop and name it in one line so T-Rex can offer the install. Never ask the user to write or run code.";

    /// <summary>Runtimes a request needs that this computer does not have yet, as one-click fixes. Only what the request really needs is listed.</summary>
    public static IReadOnlyList<MissingCapability> Gaps(string request, bool ffmpeg, bool voiceEngine, bool imageTool, bool blender)
    {
        request ??= "";
        var gaps = new List<MissingCapability>();
        var wantsVideo = Regex.IsMatch(request, @"\b(?:videos?|ads?|adverts?|commercials?|clips?|reels?|trailers?|animation|mp4)\b|فيديو|إعلان|اعلان", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var wantsVoice = Regex.IsMatch(request, @"\b(?:voice-?overs?|narrat\w*|speech|tts|dubb\w*|audio)\b|تعليق صوتي", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var wantsImages = Regex.IsMatch(request, @"\b(?:images?|posters?|logos?|storyboards?|thumbnails?|banners?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if ((wantsVideo || wantsVoice) && !ffmpeg)
            gaps.Add(new(NeededCapability.RunShell, "FFmpeg is not installed", "T-Rex builds video and audio with FFmpeg on this computer, with whichever model you chose. One click installs it.", RecoveryKind.InstallTool, "program:ffmpeg"));
        if (wantsVoice && !voiceEngine)
            gaps.Add(new(NeededCapability.RunShell, "No local voice engine", "A voice-over needs a text-to-speech engine on this computer. Piper gives natural voices, including Arabic. One click installs it.", RecoveryKind.InstallTool, "piper-tts", Blocking: false));
        if (wantsImages && !imageTool)
            gaps.Add(new(NeededCapability.RunShell, "No image toolkit", "ImageMagick resizes, composes and annotates frames. It is optional; agents can also use Python.", RecoveryKind.InstallTool, "imagemagick", Blocking: false));
        if (Requests3D(request) && !blender)
            gaps.Add(new(NeededCapability.RunShell, "Blender is not installed", "You asked for 3D. T-Rex drives Blender in the background; review its install and access.", RecoveryKind.OpenProductionTools, "blender", Blocking: false));
        return gaps;
    }

    public static string Guidance(bool wants3D) =>
        Bridge + "\n"
        + "CREATIVE PLAN: use only the teams this request needs and say in reason which you skipped. Order: creative director (brief, technique per shot), copywriting (timed script), images and graphics, "
        + "video (assemble, titles, grade) with voice and sound (voice-over, music, mix), then quality assurance (probe the final file, inspect frames, re-render if needed). "
        + "Independent teams run in parallel; dependencies carry handoffs. Each task names the project-relative files it reads and writes, and the task that produced each input. "
        + "Never invent client facts, prices, offers or addresses; label creative assumptions. "
        + (wants3D
            ? "The user asked for 3D: include the 3D team and name the scene, script and renders for the video team."
            : "The user did not ask for 3D: Do not plan Blender, 3D modeling or a 3D team. Use 2D design, images, typography, motion graphics and stills with camera moves, assembled with FFmpeg. "
              + $"Only if the brief proves 2D cannot deliver an essential asset, add one task whose objective starts with \"{ThreeDMarker} <specific reason>\".");

    /// <summary>A message for the leader when its plan contains 3D work that nobody asked for and the plan gives no reason; otherwise null.</summary>
    [GeneratedRegex(@"\b(?:no|not|non|without|never|avoid\w*|skip\w*|instead of|rather than|free of|excluding|exclude|don'?t|do not|2\s*-?\s*d)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Negation();

    [GeneratedRegex(@"\b(?:model(?:l?ing|s)?|build\w*|creat\w*|render\w*|animat\w*|sculpt\w*|scene|mesh(?:es)?|geometry|textur\w*|rig(?:ging)?|import\w*|export\w*)\b|\.blend\b|\.glb\b|\.fbx\b|\.gltf\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex ThreeDAction();

    /// <summary>
    /// True only when a task really does 3D work. Judged sentence by sentence: a sentence that names 3D but also says "no", "not", "without", "instead of"
    /// or "2D" is a statement that 3D is NOT used (for example "2D frames, no 3D") and never counts. A 3D word needs a 3D action next to it.
    /// A task that works in 2D (frames, motion graphics, FFmpeg) is never 3D by itself.
    /// </summary>
    public static bool PlansThreeDWork(string text)
    {
        foreach (var sentence in Regex.Split(text ?? "", @"(?<=[.!?;\r\n])\s+|\s[-\u2013\u2014]\s"))
        {
            if (!ThreeD().IsMatch(sentence) || ThreeDRefused().IsMatch(sentence) || Negation().IsMatch(sentence)) continue;
            if (ThreeDAction().IsMatch(sentence)) return true;
        }
        return false;
    }

    public static string? Unrequested3D(LeaderPlan plan, string request)
    {
        if (Requests3D(request)) return null;
        foreach (var task in plan.Tasks)
        {
            var text = string.Join(' ', task.Title, task.Objective, task.ExpectedOutput, string.Join(' ', task.AffectedFiles));
            // A task that carries the marker is an explicit claim that 3D is needed: it must give a real reason.
            var at = task.Objective.IndexOf(ThreeDMarker, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && task.Objective[(at + ThreeDMarker.Length)..].Trim().Length >= 20) continue;
            if (at < 0 && !PlansThreeDWork(text)) continue;
            return $"Task '{(task.Title.Length > 0 ? task.Title : task.Id)}' plans 3D work, but the user did not ask for 3D. Replace it with 2D design, images, motion graphics or stills, "
                + $"or start its objective with '{ThreeDMarker} <why 2D cannot deliver this asset>'.";
        }
        return null;
    }
}
