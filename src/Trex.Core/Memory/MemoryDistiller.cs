using System.Text.RegularExpressions;
using Trex.Core.Sessions;

namespace Trex.Core.Memory;

/// <summary>
/// Turns a finished run into two or three plain, human-readable facts for the Memory page (the company or brand, the target format and language,
/// the main output). It reads only what the person wrote in the request and the files the run produced. Nothing is sent anywhere, no model is called,
/// and the person can edit, pin or delete every fact.
/// </summary>
public static partial class MemoryDistiller
{
    public sealed record Fact(MemoryKind Kind, string Text);

    public static IReadOnlyList<Fact> Facts(Session session)
    {
        var request = session.Request ?? "";
        var facts = new List<Fact>();
        if (Company(request) is { } company) facts.Add(new(MemoryKind.Terminology, "Company: " + company));
        if (Format(request) is { } format) facts.Add(new(MemoryKind.DeveloperPreference, "Target format: " + format));
        string[] outputs;
        lock (session)
            outputs = session.Artifacts.Where(item => !item.Intermediate && item.Kind == ArtifactKind.File && item.Path.Length > 0 && item.Operation != "deleted" && !ArtifactDelivery.IsNoise(item.Path, session.Project))
                .Select(item => System.IO.Path.GetFileName(item.Path)).Where(name => name.Length > 0 && !name.StartsWith('.')).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (outputs.Length > 0) facts.Add(new(MemoryKind.Workflow, "Latest result: " + string.Join(", ", outputs)));
        return facts.Take(3).ToList();
    }

    /// <summary>Saves the facts for the project, skipping any the person already has. Returns how many were added.</summary>
    public static int Capture(MemoryStore store, string projectPath, Session session)
    {
        if (projectPath.Length == 0) return 0;
        var facts = Facts(session);
        if (facts.Count == 0) return 0;
        var project = store.Project(projectPath);
        var grant = MemoryGrant.User(project.Id);
        var known = store.Search(grant with { ReadGlobal = false }, "", 100, includeHistory: true).Select(hit => hit.Record.Content).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var fact in facts)
        {
            if (known.Contains(fact.Text)) continue;
            // "Latest result" replaces the previous latest result instead of piling up.
            if (fact.Text.StartsWith("Latest result: ", StringComparison.Ordinal))
                foreach (var old in store.Search(grant with { ReadGlobal = false }, "", 100).Select(hit => hit.Record)
                    .Where(item => item.Content.StartsWith("Latest result: ", StringComparison.Ordinal) && item.Source.Type == "session").ToList())
                    store.Delete(grant, old.Id);
            try
            {
                store.Record(grant, new MemoryRecord { Kind = fact.Kind, Content = fact.Text, Scope = MemoryScope.Project,
                    Source = new("session", session.Id, "Learned from a run") });
                added++;
            }
            catch (ArgumentException) { }
        }
        return added;
    }

    private static string? Company(string request)
    {
        foreach (var pattern in new[] { CompanyLabelled(), CompanyFor() })
            if (pattern.Match(request) is { Success: true } match && Clean(match.Groups["name"].Value) is { Length: >= 3 } name) return name;
        if (ArabicCompany().Match(request) is { Success: true } arabic && Clean(arabic.Groups["name"].Value) is { Length: >= 3 } arabicName) return arabicName;
        return null;
    }

    private static string Clean(string value)
    {
        var text = value.Trim().Trim('"', '\'', '“', '”', ':', ' ').TrimEnd('.', ',');
        // A name like "Emaar Middle Delta (إعمار وسط الدلتا)" keeps its pair of brackets; a stray one is dropped.
        if (text.Count(c => c == '(') != text.Count(c => c == ')')) text = text.Trim('(', ')', ' ');
        return text;
    }

    private static string? Format(string request)
    {
        var ratio = AspectRatio().Match(request).Value;
        var platform = Platform().Match(request).Value;
        var language = Language().Match(request).Value;
        var kind = Kind().Match(request).Value.ToLowerInvariant();
        var seconds = Duration().Match(request) is { Success: true } time ? time.Groups["n"].Value + " seconds" : "";
        var core = string.Join(' ', new[] { ratio, platform, kind }.Where(part => part.Length > 0));
        // At least two specifics, so a casual "make a video" does not become a memory.
        if (new[] { ratio, platform, kind, seconds, language }.Count(part => part.Length > 0) < 2) return null;
        return string.Join(", ", new[] { core, seconds, language }.Where(part => part.Length > 0));
    }

    [GeneratedRegex(@"(?:company|brand|client|business)(?:\s+name)?\s*(?:is|:|=|called|named)\s*[""“]?(?<name>[^\n.;,،""”]{3,70})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompanyLabelled();

    [GeneratedRegex(@"\bfor\s+(?:the\s+)?(?:company|brand|client)\s+[""“]?(?<name>[^\n.;,""”]{3,70})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompanyFor();

    [GeneratedRegex(@"(?:شركة|شركه)\s+(?<name>[؀-ۿ\s]{3,40}?)(?=[\n.,;،]|\s+في\s|\s+و\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex ArabicCompany();

    [GeneratedRegex(@"\b(?:9:16|16:9|1:1|4:5)\b")]
    private static partial Regex AspectRatio();

    [GeneratedRegex(@"\b(?:TikTok|Instagram Reels|Reels|YouTube Shorts|Shorts|YouTube|Instagram|Facebook|LinkedIn)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Platform();

    [GeneratedRegex(@"\b(?:Egyptian Arabic|Gulf Arabic|Arabic|English|French|Spanish|German)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Language();

    [GeneratedRegex(@"\b(?:video ad|ad video|ad|advert|video|poster|logo|landing page|website|presentation)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Kind();

    [GeneratedRegex(@"(?<n>\d{1,3})\s*(?:s|sec|secs|second|seconds)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Duration();
}
