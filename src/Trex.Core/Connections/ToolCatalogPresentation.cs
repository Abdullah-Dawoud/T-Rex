using Trex.Core.Skills;

namespace Trex.Core.Connections;

public sealed record ToolCatalogInfo(string Quota, string Trust, bool Featured, string Requirements, string InstallType);

/// <summary>Human-facing facts layered over the existing versioned catalog, never an execution authorization.</summary>
public static class ToolCatalogPresentation
{
    public static ToolCatalogInfo For(SkillManifest manifest)
    {
        var quota = manifest.Id switch
        {
            "repomix" => "Local processing · no external API quota. Optional remote Git hosts may impose limits.",
            "playwright-mcp" or "chrome-devtools-mcp" => "Local browser · no T-Rex credits. Websites and external services may impose limits.",
            "github-mcp" => "Open-source adapter · GitHub account and API limits apply.",
            "context7" => "Open-source adapter · documentation service limits apply; higher limits may require an account.",
            "aws-docs" => "Open-source adapter · public documentation service limits may apply; no paid API key required.",
            _ when manifest.Cost is "paid" or "free-tier" || manifest.RequiresAccount => "External service · account, pricing and quotas apply. Check the provider's terms.",
            _ when manifest.Kind == SkillKind.Instructions => "Local instructions · the selected AI's own limits apply.",
            _ => "Unknown service limits · verify upstream terms before connecting. T-Rex adds no usage credits."
        };
        var trust = manifest.Trust is SkillTrust.Verified or SkillTrust.Curated
            ? "Catalog-reviewed source and version · not a sandbox or a full dependency audit."
            : "Not reviewed · GitHub hosting is not trust. Permission review is required; not a sandbox.";
        var requirements = manifest.RequiredTools.Count == 0 ? "No additional runtime listed" : string.Join(", ", manifest.RequiredTools.Select(t => SkillManager.Tool(t).Label));
        requirements += manifest.Id switch { "repomix" => " (Node.js 22 or newer)", "playwright-mcp" => " (Node.js 18 or newer; browser may be needed)", _ => "" };
        return new(quota, trust, manifest.Id is "playwright-mcp" or "repomix" or "aws-docs",
            requirements, manifest.Mcp?.Transport == "http" ? "Hosted connection" : "Pinned local package");
    }
}
