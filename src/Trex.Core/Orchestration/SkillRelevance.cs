using System.Text.RegularExpressions;

namespace Trex.Core.Orchestration;

/// <summary>
/// With Skills on Auto, T-Rex sends a skill only when it can matter for the
/// request: a PDF skill for PDFs, security skills for security work, web
/// research for questions about the web. Skills the user chose for the request
/// are always sent. Skills T-Rex has no rule for are always sent.
/// </summary>
public static class SkillRelevance
{
    private static readonly Dictionary<string, Regex> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tirex-software-workflow"] = Words(@"code|coding|source|repo|repository|c#|csharp|tests?|bugs?|fix\w*|debug\w*|implement\w*|software"),
        ["tirex-design-workflow"] = Words(@"ui|ux|design|screenshots?|accessib\w*|layout|responsive|visual"),
        ["tirex-research-workflow"] = Words(@"research|sources?|citations?|evidence|compare|contradict\w*"),
        ["tirex-data-workflow"] = Words(@"data|csv|xlsx|statistics?|analysis|dataset|chart|spreadsheet"),
        ["tirex-documents-workflow"] = Words(@"documents?|docx|pptx|pdf|report|presentation|slides?"),
        ["tirex-bim-workflow"] = Words(@"bim|revit|autocad|ifc|drawing|model units|building"),
        ["tirex-marketing-workflow"] = Words(@"marketing|campaign|audience|growth|brand|advert\w*"),
        ["tirex-ad-video-workflow"] = Words(@"commercials?|advert\w*|ads?|video\s+ads?|ad\s+video|tik-?tok|reels?|shorts?|promo\w*|storyboard|voice-?over|narration|shot list|real estate|video|clip"),
        ["tirex-project-workflow"] = Words(@"project plan|milestone|schedule|dependencies|coordinate|handoff|roadmap"),
        ["tirex-computer-workflow"] = Words(@"computer|desktop|click|browser|navigate|fill form"),
        ["tirex-jobs-workflow"] = Words(@"jobs?|resume|cv|cover letter|application|recruit\w*|career"),
        ["tirex-private-workflow"] = Words(@"private|privacy|local.only|offline|no cloud"),
        ["tirex-security-workflow"] = Words(@"secur\w*|vulnerab\w*|threat|auth\w*|permissions?|injection|risk"),
        ["pdf-documents"] = Words(@"pdf|pdfs"),
        ["jupyter-notebook"] = Words(@"jupyter|notebooks?|ipynb"),
        ["security-best-practices"] = Words(@"secur\w*|vulnerab\w*|auth\w*|login|password|token|xss|csrf|injection|encrypt\w*|permissions?"),
        ["security-threat-model"] = Words(@"threat|secur\w*|attack\w*|risk"),
        ["security-ownership-map"] = Words(@"secur\w*|ownership|owners"),
        ["differential-review"] = Words(@"secur\w*|diff|review|pull request|pr"),
        ["semgrep-scan"] = Words(@"semgrep|static analysis|secur\w*|scan"),
        ["codeql-setup"] = Words(@"codeql|code scanning"),
        ["gh-fix-ci"] = Words(@"ci|github actions?|workflow|pipeline|checks?"),
        ["gh-address-comments"] = Words(@"pr|pull request|review comments?|comments"),
        ["vercel-deploy"] = Words(@"vercel|deploy\w*"),
        ["netlify-deploy"] = Words(@"netlify|deploy\w*"),
        ["cloudflare-deploy"] = Words(@"cloudflare|workers?|deploy\w*"),
        ["render-deploy"] = Words(@"render\.com|render|deploy\w*"),
        ["aspnet-core"] = Words(@"asp\.?net|\.net|c#|csharp|blazor|razor"),
        ["winui-app"] = Words(@"winui|windows app|xaml"),
        ["modern-python"] = Words(@"python|pip|uv|poetry|pyproject"),
        ["mcp-builder"] = Words(@"mcp"),
        ["skill-creator"] = Words(@"skills?"),
        ["finishing-a-development-branch"] = Words(@"branch|merge|pull request|pr"),
        ["using-git-worktrees"] = Words(@"worktrees?|branch"),
        ["caveman-commit"] = Words(@"commit\w*"),
        ["frontend-design"] = Words(@"ui|ux|design|css|layout|style|page|website|landing|frontend|polish\w*|beautiful|modern|look"),
        ["webapp-testing"] = Words(@"web ?app|browser|page|ui|e2e|end-to-end|game|localhost"),
        ["playwright-cli"] = Words(@"browser|page|e2e|playwright|game|localhost|click"),
        ["figma-context"] = Words(@"figma|design"),
        ["notion-mcp"] = Words(@"notion"),
        ["linear-mcp"] = Words(@"linear|issues?|tickets?"),
        ["sentry-mcp"] = Words(@"sentry|errors?|crash\w*|exceptions?"),
        ["supabase-mcp"] = Words(@"supabase|database|db|postgres\w*|sql|tables?"),
        ["github-mcp"] = Words(@"github|issues?|pull requests?|prs?|actions"),
        ["systematic-debugging"] = Words(@"bugs?|fix\w*|errors?|fail\w*|crash\w*|broken|debug\w*|exceptions?|not working|regression"),
        ["test-driven-development"] = Words(@"tests?|testing|tdd|bugs?|fix\w*|regression"),
        ["property-based-testing"] = Words(@"property|fuzz\w*|tests?|testing"),
        ["requesting-code-review"] = Words(@"review\w*|pr|pull request|feedback|audit"),
        ["receiving-code-review"] = Words(@"review\w*|pr|pull request|feedback|comments?"),
        ["caveman-review"] = Words(@"review\w*|pr|pull request"),
        ["writing-plans"] = Words(@"plans?|planning|roadmap|design doc|spec"),
        ["acquire-codebase-knowledge"] = Words(@"codebase|repo|repository|explain|understand|architecture|onboard\w*|how does"),
    };

    /// <summary>
    /// Families of installed skills, matched by id prefix, so every skill of a repository (remotion-*, blender-*) is equipped when its subject is in the request
    /// without a rule for each name. Blender skills need an explicit 3D or Blender word: 3D is never assumed.
    /// </summary>
    private static readonly (string Prefix, Regex Rule)[] Families =
    [
        ("remotion", Words(@"remotion|video|videos|animation|animate\w*|motion|render\w*|reels?|tik-?tok|shorts?|ads?|advert\w*|commercials?|promo\w*|clip|titles?|captions?|subtitles?")),
        ("custom-remotion", Words(@"remotion|video|videos|animation|animate\w*|motion|render\w*|reels?|tik-?tok|shorts?|ads?|advert\w*|commercials?|promo\w*|clip|titles?|captions?|subtitles?")),
        ("blender", Words(@"blender|3d|three-?d|model\w*|mesh|scene|glb|gltf|fbx|stl|obj|sculpt\w*|cgi")),
        ("cc-blender", Words(@"blender|3d|three-?d|model\w*|mesh|scene|glb|gltf|fbx|stl|obj|sculpt\w*|cgi")),
    ];

    /// <summary>Skills about carrying out work: sent only when the team does the work (Build).</summary>
    private static readonly HashSet<string> BuildOnly = new(StringComparer.OrdinalIgnoreCase) { "verification-before-completion", "executing-plans" };

    /// <summary>Web research servers: useful only when the request needs the internet.</summary>
    private static readonly HashSet<string> WebResearch = new(StringComparer.OrdinalIgnoreCase) { "web-fetch", "exa-search", "brave-search", "tavily-search", "firecrawl" };

    private static Regex Words(string pattern) => new($@"(?<![\w])(?:{pattern})(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <param name="context">Request text plus attachment names, lower-cased or not.</param>
    public static bool IsRelevant(string skillId, RequestIntent intent, string context)
    {
        if (skillId.Length == 0) return true;
        if (CapabilityRouting.KnownTools.ContainsKey(skillId)) return false; // handed out by capability routing only
        if (WebResearch.Contains(skillId)) return intent.Wants(NeededCapability.ExternalNetwork);
        if (intent.Kind == RequestKind.Chat) return false;
        if (CapabilityTree.Owns(skillId)) return CapabilityTree.Wants(skillId, intent, context);
        if (BuildOnly.Contains(skillId)) return intent.Kind == RequestKind.Build;
        if (Rules.TryGetValue(skillId, out var rule)) return rule.IsMatch(context);
        // A family is recognised anywhere in the id ("custom-blender-export" belongs to the blender family), never only as a prefix.
        foreach (var (prefix, family) in Families)
            if (skillId.Contains(prefix, StringComparison.OrdinalIgnoreCase)) return family.IsMatch(context);
        // No rule for this skill: it is relevant only when the request names its subject. A general question never pulls in a specialist skill.
        return NamesSubject(skillId, context);
    }

    private static readonly HashSet<string> GenericIdWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "custom", "skill", "skills", "workflow", "best", "practices", "create", "tool", "tools", "helper", "guide", "pro", "the", "and", "for", "with", "mcp", "cli", "setup", "make", "build", "using", "use",
    };

    /// <summary>True when a distinctive word of the skill id (at least 4 letters, not a generic word) appears as a whole word in the request.</summary>
    internal static bool NamesSubject(string skillId, string context)
    {
        foreach (var word in skillId.Split(['-', '_', '.', ' ', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length < 4 || GenericIdWords.Contains(word)) continue;
            try { if (Regex.IsMatch(context, $@"(?<![\w]){Regex.Escape(word)}(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200))) return true; }
            catch (RegexMatchTimeoutException) { }
        }
        return false;
    }
}

/// <summary>
/// Which skills a request uses. Auto suggests skills from the task (a Team's
/// pinned skills are candidates, never a limit); the user's additions and
/// persistent manual removals always win. Any installed skill can be added.
/// </summary>
public static class SkillSelection
{
    /// <param name="overrides">Persistent conversation or project choice: true = added by the user, false = removed by the user.</param>
    public static IReadOnlyList<string> Suggested(IEnumerable<Trex.Core.Skills.InstalledSkill> installed, RequestIntent intent, string context,
        IReadOnlyCollection<string>? projectSkills, IReadOnlyCollection<string>? teamPins) =>
        installed.Where(skill => skill.Enabled && skill.DisabledReason.Length == 0)
            .Where(skill => teamPins?.Contains(skill.Id) == true || projectSkills is null || projectSkills.Contains(skill.Id))
            .Where(skill => skill.Manifest.ExplicitInvocationOnly
                ? Trex.Core.Skills.SkillManager.InvocationRequested(skill.Manifest, context)
                : SkillRelevance.IsRelevant(skill.Id, intent, context))
            .Select(skill => skill.Id).ToList();

    public static IReadOnlyList<string> Resolve(IEnumerable<Trex.Core.Skills.InstalledSkill> installed, RequestIntent intent, string context,
        IReadOnlyCollection<string>? projectSkills, IReadOnlyCollection<string>? teamPins, IReadOnlyDictionary<string, bool>? overrides)
    {
        var usable = installed.Where(skill => skill.DisabledReason.Length == 0).ToList();
        var result = Suggested(usable, intent, context, projectSkills, teamPins).ToList();
        if (overrides is null) return result;
        foreach (var (id, add) in overrides)
        {
            if (!add) result.Remove(id);
            else if (!result.Contains(id) && usable.Any(skill => skill.Id == id)) result.Add(id);
        }
        return result;
    }
}
