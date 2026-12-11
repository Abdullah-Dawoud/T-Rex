using System.Text.RegularExpressions;

namespace Trex.Core.Orchestration;

/// <summary>The mode chosen in the composer. Auto lets T-Rex classify each request.</summary>
public enum ChatMode { Auto, Ask, Plan, Build }

/// <summary>How T-Rex handles a request.</summary>
public enum RequestKind
{
    /// <summary>Greeting or small talk: one short reply, no project context.</summary>
    Chat,
    /// <summary>A question: one read-only answer, reading only the files needed.</summary>
    Question,
    /// <summary>A plan: analysis and a written plan, no changes.</summary>
    Plan,
    /// <summary>Work: the leader plans, the team executes and T-Rex verifies.</summary>
    Build,
}

/// <summary>What a request needs from agents and tools.</summary>
[Flags]
public enum NeededCapability
{
    None = 0,
    ReadProject = 1 << 0,
    EditProject = 1 << 1,
    RunShell = 1 << 2,
    Browser = 1 << 3,
    /// <summary>A page or server on this computer (localhost, 127.0.0.1, a local HTML file).</summary>
    LocalWeb = 1 << 4,
    ComputerControl = 1 << 5,
    OutsideFiles = 1 << 6,
    ExternalNetwork = 1 << 7,
    /// <summary>A program such as Revit, AutoCAD or Excel.</summary>
    AppControl = 1 << 8,
    Mcp = 1 << 9,
    ExternalCommunication = 1 << 10,
    Destructive = 1 << 11,
    ImageInput = 1 << 12,
}

/// <summary>T-Rex's reading of one request: how to handle it and which capabilities it needs.</summary>
public sealed record RequestIntent(RequestKind Kind, NeededCapability Needs, string Why)
{
    /// <summary>The request refers to existing user project files, not a new artifact.</summary>
    public bool RequiresUserProject { get; init; }
    /// <summary>The model must receive attached image pixels to satisfy this request.</summary>
    public bool RequiresVisualInput { get; init; }
    /// <summary>Capabilities that help but are not required (for example computer control when a browser tool can also play a web game).</summary>
    public NeededCapability Prefers { get; init; }
    /// <summary>Sensitive actions the request mentions, in plain words. These always need confirmation.</summary>
    public IReadOnlyList<string> Sensitive { get; init; } = [];
    /// <summary>Web addresses in the request, with where they point.</summary>
    public IReadOnlyList<(Uri Uri, TargetKind Kind)> Targets { get; init; } = [];

    public bool Has(NeededCapability capability) => (Needs & capability) == capability;
    public bool Wants(NeededCapability capability) => Has(capability) || (Prefers & capability) == capability;

    public static string KindLabel(RequestKind kind) => kind switch
    {
        RequestKind.Chat => "Chat",
        RequestKind.Question => "Ask",
        RequestKind.Plan => "Plan",
        _ => "Build",
    };

    public static string CapabilityText(NeededCapability capability) => capability switch
    {
        NeededCapability.ReadProject => "read the project",
        NeededCapability.EditProject => "change project files",
        NeededCapability.RunShell => "run commands",
        NeededCapability.Browser => "use a browser",
        NeededCapability.LocalWeb => "open pages on this computer",
        NeededCapability.ComputerControl => "control the mouse and keyboard",
        NeededCapability.OutsideFiles => "use files outside the project",
        NeededCapability.ExternalNetwork => "use the internet",
        NeededCapability.AppControl => "work with another program",
        NeededCapability.Mcp => "use connected tools",
        NeededCapability.ExternalCommunication => "send messages outside this computer",
        NeededCapability.Destructive => "delete or overwrite data",
        NeededCapability.ImageInput => "visually inspect attached images",
        _ => capability.ToString(),
    };

    public static IEnumerable<NeededCapability> Each(NeededCapability flags) =>
        Enum.GetValues<NeededCapability>().Where(value => value != NeededCapability.None && (flags & value) == value);
}

/// <summary>Where a web address points. The user's own computer is treated differently from other private networks.</summary>
public enum TargetKind { Loopback, LocalFile, PrivateNetwork, Public }

public static class LocalTargets
{
    public static TargetKind Classify(Uri uri)
    {
        if (uri.IsFile) return TargetKind.LocalFile;
        var host = uri.IdnHost.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return TargetKind.Loopback;
        if (System.Net.IPAddress.TryParse(host, out var address))
        {
            // ::ffff:192.168.1.10 is the IPv4 address written as IPv6: classify the IPv4 address it carries.
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (System.Net.IPAddress.IsLoopback(address)) return TargetKind.Loopback;
            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal ? TargetKind.PrivateNetwork : TargetKind.Public;
            var bytes = address.GetAddressBytes();
            var isPrivate = bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168
                || bytes[0] == 169 && bytes[1] == 254 || bytes[0] == 100 && bytes[1] is >= 64 and <= 127 || bytes[0] == 0;
            return isPrivate ? TargetKind.PrivateNetwork : TargetKind.Public;
        }
        // Single-label names (for example "nas" or "router") resolve inside the local network.
        return host.Contains('.') && !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            ? TargetKind.Public : TargetKind.PrivateNetwork;
    }

    /// <summary>
    /// Guidance for addresses on the user's local network (not this computer, not the internet): agents open them directly, because web
    /// search and public fetch services cannot reach them. Empty when the request names none.
    /// </summary>
    public static string LocalNetworkNote(IEnumerable<(Uri Uri, TargetKind Kind)> targets)
    {
        var local = targets.Where(target => target.Kind == TargetKind.PrivateNetwork).Select(target => target.Uri.GetLeftPart(UriPartial.Authority)).Distinct().ToList();
        return local.Count == 0 ? ""
            : $"LOCAL NETWORK: {string.Join(", ", local)}{(local.Count == 1 ? " is" : " are")} on the user's local network, not the internet. Open it directly with your browser or HTTP tools from this computer; web search cannot reach it. Do not guess its contents.\n";
    }
}

/// <summary>
/// Lightweight, rule-based request classification. It decides between a fast
/// reply, a read-only answer, a plan and full team work, and which capabilities
/// the work needs. It never calls a model, so it costs nothing and is instant.
/// </summary>
public static partial class RequestClassifier
{
    /// <summary>
    /// Use a T-Rex-owned conversation workspace for work that creates files without a user project.
    /// </summary>
    public static RequestIntent? WithoutProject(RequestIntent intent)
    {
        RequestIntent Strip() => intent with
        {
            Needs = intent.Needs & ~NeededCapability.ReadProject,
            Prefers = intent.Prefers & ~NeededCapability.ReadProject,
            Targets = intent.Targets.Where(target => target.Kind is not (TargetKind.Loopback or TargetKind.LocalFile)).ToList(),
        };
        // Files outside the project do not need a project: T-Rex asks about them and gives agents read-only copies (see OutsideReadPolicy).
        if (intent.RequiresUserProject) return null;
        return Strip();
    }

    [GeneratedRegex(@"^(hi|hii+|hello|hey|heya|hola|salam|salaam|marhaba|yo|sup|good (morning|afternoon|evening|night)|thanks?( you)?( so much| a lot)?|thank u|thx|ty|ok(ay)?|cool|nice|great|awesome|perfect|bye|goodbye|see you|how are (you|u)|who are (you|u)|what are (you|u)|what can (you|u) do|can (you|u) help( me)?|could you help( me)?|help|what model (are|do) (you|u)( using| use)?|which model (are|do) (you|u)( using| use)?|what('s| is) your (model|name))\b[\s!.?,]*(trex|there|again|everyone|all)?[\s!.?,]*$", RegexOptions.IgnoreCase)]
    private static partial Regex SmallTalk();

    [GeneratedRegex(@"^(?:please\s+|pls\s+|now\s+|ok(?:ay)?,?\s+|can you\s+|could you\s+|would you\s+|will you\s+|go ahead and\s+|i want you to\s+|i need you to\s+|let'?s\s+)*(implement|build|create|add|fix|repair|change|update|upgrade|refactor|rewrite|write|make|delete|remove|rename|move|install|deploy|run|test|open|play|launch|start|click|type|fill|migrate|generate|convert|set ?up|configure|improve|optimi[sz]e|clean ?up|redesign|translate|debug|continue|finish|apply|do it|go|proceed|transform|replace|edit|modify|use)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Imperative();

    [GeneratedRegex(@"^(?:please\s+|can you\s+|could you\s+)?(?:make|create|write|draft|give me|prepare|propose|outline)?\s*(?:a\s+|an\s+|the\s+)?(?:step[- ]by[- ]step\s+)?(plan|roadmap|strategy|approach|design proposal)\b|^(?:please\s+)?plan\b|\bhow (should|would|could) (i|we|you) (go about|approach|implement|build|add|structure|design)\b|\b(plan|outline|propose) (how|the steps|an approach)\b|\bwithout (changing|editing|touching) (anything|any files|the code)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlanRequest();

    [GeneratedRegex(@"^(what|why|how|where|which|who|whom|whose|when|is|are|was|were|does|do|did|has|have|should|would|could|can|explain|describe|summari[sz]e|tell me|show me|list|compare|what's|whats|define|walk me through|help me understand|review)\b", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionStart();

    [GeneratedRegex(@"\b(implement|build|create|add|fix|change|update|refactor|rewrite|write|make|save|export|delete|remove|rename|install|deploy|migrate|generate|convert|set ?up|improve|redesign|edit|modify|replace)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChangeVerb();

    // Arabic (Egyptian and Modern Standard) requests for work: the English lists above never matched them, so "اعملي ويب سايت" was
    // answered directly as a question, with no plan, no team and no skill. Verb forms only, with the usual object suffixes.
    [GeneratedRegex(@"(?:^|[\s،,.:؛]|و|ف)(?:ا|إ|أ|ت|ن|ي)?(?:عمل|بني|بن|نشئ|نشأ|صمم|كتب|عدل|عدّل|صلح|صلّح|ضيف|ضف|حذف|مسح|شغل|شغّل|حول|حوّل|ولد|ولّد|صنع|جهز|جهّز|طور|طوّر|نفذ|نفّذ|حسن|حسّن|غير|غيّر|ثبت|ثبّت|رفع|نشر|ركب|ركّب|سوي|سوّي|كمل|كمّل|ترجم|نظم|نظّم|رتب|رتّب|ظبط|ضبط|حدث|حدّث)(?:ي|ى|لي|لى|ها|هالي|هولي|وا|و|ه|هم|نا|يلي)?(?=$|[\s،,.:؛!؟?])")]
    private static partial Regex ArabicAction();

    [GeneratedRegex(@"^(?:ايه|إيه|ليه|ازاي|إزاي|فين|مين|امتى|إمتى|هل|ما هو|ما هي|ماذا|كيف|لماذا|متى|أين|اين|من هو|من هي|اشرح|إشرح|وضح|وضّح|لخص|لخّص|قارن|عرفني|عرّفني|قولي|قول لي|يعني ايه)(?=$|[\s،,؟?])")]
    private static partial Regex ArabicQuestionStart();

    [GeneratedRegex(@"\b(report|document|spreadsheet|presentation|website|web ?app|file|artifact|code|summary|result)\b.*\b(create|make|write|save|export|generate|build)\b|\b(create|make|write|save|export|generate|build)\b.*\b(report|document|spreadsheet|presentation|website|web ?app|file|artifact|code|summary|result)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArtifactRequest();

    [GeneratedRegex(@"\b(fix|repair|refactor|change|edit|modify|update)\b.*\b(this|the|my)\s+(project|repository|repo|codebase|existing (app|site|file))\b|\bfix\b.*\b(bug|error|login form)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExistingProjectRequest();

    [GeneratedRegex(@"\b(bugs?|fix(es|ing)?|repair|broken|crash(es)?|error)\b.*\b(fix|repair|solve|correct)\b|\bfix (it|them|this|that|the|any|all|bugs?)\b|\bif (you|u) find (any )?(bugs?|issues?|problems?)", RegexOptions.IgnoreCase)]
    private static partial Regex FixRequest();

    [GeneratedRegex(@"\b(run|test|tests|npm|pnpm|yarn|pip|dotnet|cargo|compile|install|start the server|dev server|serve|execute|script|terminal|command|shell)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ShellWords();

    [GeneratedRegex(@"\b(not (working|starting|loading|opening|responding)|doesn'?t (work|start|load|open)|does not (work|start|load|open)|won'?t (work|start|load|open)|can'?t (press|click|start|open|play)|broken|something('s| is)? wrong|there is a bug|crash(es|ing)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BugReport();

    /// <summary>Words that ask for a real browser by themselves.</summary>
    [GeneratedRegex(@"\b(browser|localhost|127\.0\.0\.1|urls?|in (chrome|edge|brave|firefox|safari)|open (it|the (game|app|site|page|website|web ?app))|(play|try|test) (it|the game) (in|on) (the|a) (browser|page)|play (it|the game)|as a (normal )?user|like a user)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BrowserWords();

    /// <summary>Things that live in a browser; they need one only when the request also asks to use them.</summary>
    [GeneratedRegex(@"\b(game|web ?page|website|site|web ?app|page|html|app|ui)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WebThings();

    [GeneratedRegex(@"\b(play|click|press|tap|type into|fill (in|out)|scroll|drag|interact|as a (normal )?user|like a user|use it|try it|try to play|test (it|the ui|the game|the app) (manually|by hand|like a user))\b", RegexOptions.IgnoreCase)]
    private static partial Regex InteractWords();

    [GeneratedRegex(@"\b(mouse|keyboard|my desktop|the desktop|my screen|on screen|the screen|my computer|the computer|taskbar|start menu|control panel|file explorer|notepad|visible apps?|screenshots?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ComputerWords();

    [GeneratedRegex(@"\b(revit|autocad|excel|word document|powerpoint|outlook|sketchup|photoshop|figma|navisworks|bluebeam|notion|slack|teams app)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AppWords();

    [GeneratedRegex(@"\b(local|locally|localhost|127\.0\.0\.1|my (game|app|site|page|project)|the (game|app|site|page)|this (game|app|site|page)|index\.html|dev server|file:///)", RegexOptions.IgnoreCase)]
    private static partial Regex LocalWords();

    [GeneratedRegex(@"\b(search the web|google|online|internet|latest|current version|news|research|documentation|docs for|look up|download|websites?|web pages?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NetworkWords();

    /// <summary>A site named without http (example.com, docs.github.io): a page on the internet, not in the project.</summary>
    [GeneratedRegex(@"\b[a-z0-9-]+(\.[a-z0-9-]+)*\.(com|org|net|io|dev|ai|app|co|edu|gov|info|me|uk|de|fr|eu|us|ca|au|in)\b(?!\.)", RegexOptions.IgnoreCase)]
    private static partial Regex BareDomain();

    [GeneratedRegex(@"\b(https?|file)://[^\s""'<>)\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"(?<![\w/])(?:[A-Za-z]:\\|\\\\|~/|/(?:home|Users|etc|var|opt|mnt|tmp|private|Volumes|media|srv|root)/)[^\s""'<>|]*")]
    private static partial Regex AbsolutePath();

    /// <summary>Absolute and ~/ paths named in a request, with trailing punctuation removed.</summary>
    public static IEnumerable<string> AbsolutePaths(string text) =>
        AbsolutePath().Matches(text).Select(match => match.Value.TrimEnd('.', ',', ';', ')'));

    private static readonly (string Label, NeededCapability Capability, Regex Pattern)[] SensitivePatterns =
    [
        ("Paying or buying something", NeededCapability.ExternalCommunication, new Regex(@"\b(?:buy|purchase|pay)\s+(?:for\s+)?(?:\$\d+|\d+\s*(?:dollars?|usd|eur|credits?|tickets?))|\b(?:place|submit|confirm)\s+(?:an?\s+|the\s+)?order\s+(?:for\s+)?(?:\$\d+|\d+)|\b(?:make|send|authorize)\s+(?:a\s+|the\s+)?payment\s+of\b|\btransfer\s+(?:money|funds)\b|\b(?:buy|purchase|pay|check ?out)\b.{0,40}\b(?:with|using|via)\s+(?:my\s+|the\s+)?(?:credit\s+|debit\s+)?(?:card|paypal|bank account)\b|(?:^|[.!?]\s+|\b(?:please|and|then|now)\s+)(?:buy|purchase)\s+(?:an?|the|some|more|new)\s+\w+|\b(?:place|submit|confirm)\s+(?:an?\s+|the\s+)?order\b", RegexOptions.IgnoreCase)),
        ("Sending messages or emails to other people", NeededCapability.ExternalCommunication, new Regex(@"\b(?:send|forward|post|dm|email|text)\s+(?:an?\s+)?(?:email|e-mail|mail|message|sms)\s+to\s+(?:[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\b|(?:my|our|the|all)\s+(?:clients?|customers?|users?|subscribers?|team|staff|partners?|investors?|mailing list)\b)|\bpost\s+to\s+(?:slack|teams|twitter|x\.com|linkedin)\b", RegexOptions.IgnoreCase)),
        ("Deleting a lot of data", NeededCapability.Destructive, new Regex(@"\b(delete|remove|wipe|erase|drop|purge|destroy)\s+(?:(?:all|every|the entire|the whole|my)\s+)?(?:\w+\s+){0,2}?(everything|databases?|repo(?:sitory|sitories|s)?|branch(?:es)?|git history|backups?|accounts?|production data|disk|drive)\b|\brm -rf\b|\bdrop table\b|\bformat (the )?(disk|drive)\b", RegexOptions.IgnoreCase)),
        ("Changing accounts or security settings", NeededCapability.Destructive, new Regex(@"\b(change|reset|disable|turn off)\b.{0,30}\b(password|2fa|two-factor|mfa|security settings?|account settings?|firewall|antivirus)\b", RegexOptions.IgnoreCase)),
        ("Publishing or submitting something that cannot be taken back", NeededCapability.ExternalCommunication, new Regex(@"\b(?:deploy to prod(?:uction)?|push to prod(?:uction)?|publish\b.{0,30}\bto\s+(?:npm|pypi|nuget|crates\.io|docker hub|rubygems))\b", RegexOptions.IgnoreCase)),
        ("Changing secrets or credentials", NeededCapability.Destructive, new Regex(@"\b(?:rotate|leak|expose)\s+(?:the\s+|my\s+|our\s+)?(?:api\s*key|secret|token|credentials?|private\s*key)\b", RegexOptions.IgnoreCase)),
    ];

    /// <summary>Classifies a request for the given composer mode.</summary>
    /// <param name="project">The active project, used to tell project paths from paths outside it.</param>
    public static RequestIntent Classify(string request, ChatMode mode = ChatMode.Auto, string? project = null, bool hasAttachments = false)
    {
        var text = (request ?? "").Trim();
        // Classification reads the opening of a very long message only: the rules are written for instructions, and a pasted document must never make a pattern time out.
        if (text.Length > 6000) text = text[..6000];
        NeededCapability needs, prefers;
        List<(Uri, TargetKind)> targets;
        try { needs = Capabilities(text, project, out prefers, out targets); }
        catch (RegexMatchTimeoutException)
        {
            text = text.Length > 1500 ? text[..1500] : text;
            try { needs = Capabilities(text, project, out prefers, out targets); }
            catch (RegexMatchTimeoutException) { needs = NeededCapability.None; prefers = NeededCapability.None; targets = []; }
        }
        // Directly requested media is a project output operation, even if the wording
        // does not mention editing project files. Auto must route it through artifact
        // production; Ask and Plan still strip write capabilities below.
        var sensitive = SensitivePatterns.Where(item => item.Pattern.IsMatch(text)).Select(item => item.Label).ToList();
        foreach (var item in SensitivePatterns.Where(item => item.Pattern.IsMatch(text))) needs |= item.Capability;
        var smallTalk = !hasAttachments && text.Length <= 80 && SmallTalk().IsMatch(text);
        // An explicit production action belongs to T-Rex, even when the conversational agent plans only.
        // Ask mode remains read-only; workspace, department and write approvals are still enforced at dispatch.

        RequestKind kind;
        string why;
        switch (mode)
        {
            case ChatMode.Ask:
                kind = smallTalk ? RequestKind.Chat : RequestKind.Question;
                why = "Ask mode: answer only, no changes.";
                needs &= ~(NeededCapability.EditProject | NeededCapability.Destructive | NeededCapability.ExternalCommunication);
                break;
            case ChatMode.Plan:
                kind = RequestKind.Plan;
                why = "Plan mode: analyse and write a plan, no changes.";
                needs &= ~(NeededCapability.EditProject | NeededCapability.Destructive | NeededCapability.ExternalCommunication | NeededCapability.ComputerControl);
                break;
            case ChatMode.Build:
                kind = RequestKind.Build;
                why = "Build mode.";
                break;
            default:
                (kind, why) = Auto(text, smallTalk, needs, hasAttachments);
                break;
        }
        if (kind is RequestKind.Question or RequestKind.Plan or RequestKind.Build) needs |= NeededCapability.ReadProject;
        if (kind == RequestKind.Chat) needs = NeededCapability.None;
        if (kind != RequestKind.Build) needs &= ~(NeededCapability.EditProject | NeededCapability.RunShell | NeededCapability.ComputerControl | NeededCapability.Destructive | NeededCapability.ExternalCommunication);
        return new RequestIntent(kind, needs, why)
        {
            RequiresUserProject = ExistingProjectRequest().IsMatch(text),
            Prefers = kind == RequestKind.Build ? prefers & ~needs : NeededCapability.None,
            Sensitive = kind == RequestKind.Build ? sensitive : [],
            Targets = targets,
        };
    }

    private static (RequestKind, string) Auto(string text, bool smallTalk, NeededCapability needs, bool hasAttachments)
    {
        if (text.Length == 0) return (RequestKind.Chat, "Empty request.");
        if (smallTalk) return (RequestKind.Chat, "Greeting or small talk.");
        if (PlanRequest().IsMatch(text)) return (RequestKind.Plan, "Asks for a plan.");
        var acts = (needs & (NeededCapability.EditProject | NeededCapability.RunShell | NeededCapability.ComputerControl | NeededCapability.Destructive | NeededCapability.ExternalCommunication)) != 0
            || (needs & NeededCapability.Browser) != 0 && InteractWords().IsMatch(text);
        if (Imperative().IsMatch(text) && acts) return (RequestKind.Build, "Asks for work to be done.");
        if (ArabicQuestionStart().IsMatch(text) || text.EndsWith('؟'))
            return acts && !ArabicQuestionStart().IsMatch(text) ? (RequestKind.Build, "Asks for work to be done.") : (RequestKind.Question, "A question: answered directly.");
        if (acts && ArabicAction().IsMatch(text)) return (RequestKind.Build, "Asks for work to be done.");
        if (QuestionStart().IsMatch(text) || text.EndsWith('?'))
        {
            // "Can you fix the login?" is a request for work phrased as a question.
            var polite = Regex.IsMatch(text, @"^(can|could|would|will) (you|u)\b", RegexOptions.IgnoreCase);
            var fix = FixRequest().IsMatch(text) || BugReport().IsMatch(text);
            // This choice only picks the route (a direct answer or the team) and with it the team and skills. It never narrows the agent: a
            // direct answer gets the same tools as a build under Full Access, and agents are never put in a read-only mode for it.
            var explains = Regex.IsMatch(text, @"^(what|why|how|where|which|who|whom|whose|when|explain|describe|summari[sz]e|tell me|show me|list|compare|define|walk me through|help me understand|review)\b", RegexOptions.IgnoreCase);
            return acts && (polite || fix || ArtifactRequest().IsMatch(text) || !explains) ? (RequestKind.Build, "Asks for work to be done.") : (RequestKind.Question, "A question: answered directly.");
        }
        if (acts || Imperative().IsMatch(text)) return (RequestKind.Build, "Asks for work to be done.");
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words <= 3 && !hasAttachments) return (RequestKind.Chat, "Short message.");
        return (RequestKind.Question, "No change requested: answered directly.");
    }

    private static NeededCapability Capabilities(string text, string? project, out NeededCapability prefers, out List<(Uri, TargetKind)> targets)
    {
        var needs = NeededCapability.None;
        prefers = NeededCapability.None;
        targets = [];
        // "Do not change any files" forbids changes; it does not ask for them.
        var asked = Regex.Replace(text, @"\b(do not|don't|dont|never|without|no need to)\s+(change|changing|modify|modifying|edit|editing|touch|touching|write|writing|delete|deleting)\b[^.,;!?]*", "", RegexOptions.IgnoreCase);
        var forbidsChanges = asked.Length < text.Length && Regex.IsMatch(text, @"\b(do not|don't|dont|never|without)\s+(change|modify|edit|touch|write)\w*\s+(any|the)?\s*(files?|code|project|anything)", RegexOptions.IgnoreCase);
        if (!forbidsChanges && (ChangeVerb().IsMatch(asked) || ArabicAction().IsMatch(asked) || FixRequest().IsMatch(asked) || BugReport().IsMatch(asked)
            || Trex.Core.Connections.ProductionTools.RequestsNewScene(asked))) needs |= NeededCapability.EditProject;
        if (ShellWords().IsMatch(text)) needs |= NeededCapability.RunShell;
        // Making an ad, video, voice-over or storyboard is production work: it writes files and runs media programs. A request such as
        // "produce a 30 second ad" must never be answered read-only just because it has no verb from the generic lists.
        if (!forbidsChanges && CreativeProduction.IsProduction(asked, null)) needs |= NeededCapability.EditProject | NeededCapability.RunShell;
        var browser = BrowserWords().IsMatch(text);
        var interact = InteractWords().IsMatch(text);
        foreach (Match match in UrlPattern().Matches(text))
        {
            if (!Uri.TryCreate(match.Value.TrimEnd('.', ',', ';'), UriKind.Absolute, out var uri)) continue;
            var kind = LocalTargets.Classify(uri);
            targets.Add((uri, kind));
            browser = true;
            needs |= kind switch
            {
                TargetKind.Loopback or TargetKind.LocalFile => NeededCapability.LocalWeb,
                _ => NeededCapability.ExternalNetwork,
            };
        }
        var site = targets.Count == 0 && BareDomain().IsMatch(text);
        if (site) needs |= NeededCapability.ExternalNetwork;
        if (browser || interact && WebThings().IsMatch(text))
        {
            needs |= NeededCapability.Browser;
            // "The page" of a named site is that site, not a page in the project.
            if (LocalWords().IsMatch(text) && !site || targets.Count == 0 && !site && !NetworkWords().IsMatch(text)) needs |= NeededCapability.LocalWeb;
        }
        if (ComputerWords().IsMatch(text))
        {
            // Mouse and keyboard in a web page work through a browser tool; the real computer tool is preferred when available.
            if ((needs & NeededCapability.Browser) != 0) prefers |= NeededCapability.ComputerControl;
            else needs |= NeededCapability.ComputerControl;
        }
        else if (interact && (needs & NeededCapability.Browser) == 0) prefers |= NeededCapability.ComputerControl;
        if (AppWords().IsMatch(text)) needs |= NeededCapability.AppControl | NeededCapability.Mcp;
        if (ChangeVerb().IsMatch(text) && Regex.IsMatch(text, @"\b(blender|freecad|openscad|inkscape|gimp|ffmpeg)\b", RegexOptions.IgnoreCase))
            needs |= NeededCapability.RunShell;
        if (NetworkWords().IsMatch(text)) needs |= NeededCapability.ExternalNetwork;
        if ((needs & NeededCapability.LocalWeb) != 0 && (needs & NeededCapability.EditProject) == 0 && Regex.IsMatch(text, @"\b(start|run|serve)\b", RegexOptions.IgnoreCase)) needs |= NeededCapability.RunShell;
        foreach (Match match in AbsolutePath().Matches(text))
        {
            var path = match.Value.TrimEnd('.', ',', ';', ')');
            if (project is null || !IsInside(project, path)) needs |= NeededCapability.OutsideFiles;
        }
        return needs;
    }

    private static bool IsInside(string project, string path)
    {
        try
        {
            if (path.StartsWith("~/", StringComparison.Ordinal)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
            var root = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return (full + Path.DirectorySeparatorChar).StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
