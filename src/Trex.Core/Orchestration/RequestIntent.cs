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

    /// <summary>
    /// Classifies a request for the given composer mode. Only structure is read from the message: URLs, site names, absolute paths and
    /// attachments (data parsing). No word list decides the kind of request, a capability, a team, a skill, a tool or an install:
    /// in Auto the planner reads the request and decides whether to answer directly or plan tasks, and which skills, tools and programs each
    /// task needs. The composer mode the user picked (Ask, Plan, Build) is a structured choice and is used as picked. The safety patterns
    /// (payments, messages to other people, bulk deletion, account and secret changes, publishing) only make T-Rex ask or block.
    /// </summary>
    /// <param name="project">The active project, used to tell project paths from paths outside it.</param>
    public static RequestIntent Classify(string request, ChatMode mode = ChatMode.Auto, string? project = null, bool hasAttachments = false)
    {
        var text = (request ?? "").Trim();
        // A very long message is parsed from its opening only, so a pasted document never makes a pattern time out.
        if (text.Length > 6000) text = text[..6000];
        NeededCapability needs;
        List<(Uri, TargetKind)> targets;
        try { needs = Structure(text, project, out targets); }
        catch (RegexMatchTimeoutException) { needs = NeededCapability.None; targets = []; }
        List<string> sensitive;
        try
        {
            sensitive = SensitivePatterns.Where(item => item.Pattern.IsMatch(text)).Select(item => item.Label).ToList();
            foreach (var item in SensitivePatterns.Where(item => item.Pattern.IsMatch(text))) needs |= item.Capability;
        }
        catch (RegexMatchTimeoutException) { sensitive = []; }

        RequestKind kind;
        string why;
        switch (mode)
        {
            case ChatMode.Ask:
                kind = RequestKind.Question;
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
                (kind, why) = text.Length == 0 && !hasAttachments
                    ? (RequestKind.Chat, "Empty request.")
                    : (RequestKind.Build, "Auto: the planner reads the request and decides whether to answer directly or plan tasks.");
                break;
        }
        if (kind is RequestKind.Question or RequestKind.Plan or RequestKind.Build) needs |= NeededCapability.ReadProject;
        if (kind == RequestKind.Chat) needs = NeededCapability.None;
        if (kind != RequestKind.Build) needs &= ~(NeededCapability.EditProject | NeededCapability.RunShell | NeededCapability.ComputerControl | NeededCapability.Destructive | NeededCapability.ExternalCommunication);
        return new RequestIntent(kind, needs, why)
        {
            // Whether the work changes files, runs commands or uses a browser is the planner's decision: offered, never required up front.
            Prefers = kind == RequestKind.Build ? (NeededCapability.EditProject | NeededCapability.RunShell) & ~needs : NeededCapability.None,
            Sensitive = kind == RequestKind.Build ? sensitive : [],
            Targets = targets,
        };
    }

    /// <summary>Structure only: URLs (and whether they are local), site names and absolute paths. Never the meaning of the words.</summary>
    private static NeededCapability Structure(string text, string? project, out List<(Uri, TargetKind)> targets)
    {
        var needs = NeededCapability.None;
        targets = [];
        foreach (Match match in UrlPattern().Matches(text))
        {
            if (!Uri.TryCreate(match.Value.TrimEnd('.', ',', ';'), UriKind.Absolute, out var uri)) continue;
            var kind = LocalTargets.Classify(uri);
            targets.Add((uri, kind));
            needs |= kind switch
            {
                TargetKind.Loopback or TargetKind.LocalFile => NeededCapability.LocalWeb,
                _ => NeededCapability.ExternalNetwork,
            };
        }
        if (targets.Count == 0 && BareDomain().IsMatch(text)) needs |= NeededCapability.ExternalNetwork;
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
