using System.Text;
using System.Text.Json;

namespace Trex.Core.Orchestration;

public enum CapabilityKind { Skill, Tool }

/// <summary>One thing T-Rex has registered: a skill or a connected tool, with the facts the validator needs.</summary>
/// <param name="DeniedReason">Empty when the user's permissions and the project policy allow it; otherwise a short reason.</param>
public sealed record RegisteredCapability(CapabilityKind Kind, string Id, string Name, string Description, bool Enabled = true, string DeniedReason = "");

/// <summary>A capability the planning model may choose. A suggestion (a team or department pin) is a hint, never a limit.</summary>
public sealed record CapabilityCandidate(CapabilityKind Kind, string Id, string Name, string Description, bool Suggested);

/// <summary>Why one chosen id was refused. Codes: unknown_capability, disabled, not_permitted, project_policy.</summary>
public sealed record SelectionError(string Id, string Code, string Message);

/// <summary>
/// The model-driven selection contract. T-Rex builds the candidate set from what is registered, enabled and permitted,
/// shows it to the planning model, lets the model choose per task, and then only validates the choice.
/// This type never chooses: no keyword, pattern or default capability is applied on the model's behalf.
/// </summary>
public sealed class CapabilityCandidateSet
{
    public const int MaximumRetries = 2;
    private const int DescriptionLimit = 240;

    private readonly Dictionary<string, CapabilityCandidate> _candidates;
    private readonly Dictionary<string, SelectionError> _excluded;

    private CapabilityCandidateSet(Dictionary<string, CapabilityCandidate> candidates, Dictionary<string, SelectionError> excluded)
    {
        _candidates = candidates;
        _excluded = excluded;
    }

    public static CapabilityCandidateSet Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));

    public IReadOnlyList<CapabilityCandidate> Candidates => _candidates.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
    public IReadOnlyCollection<SelectionError> Excluded => _excluded.Values;
    public bool Any => _candidates.Count > 0;
    public bool Contains(string id) => _candidates.ContainsKey(id);

    /// <param name="registered">Everything registered, with enablement and permission already evaluated by its owner.</param>
    /// <param name="projectAllowList">Project policy: when not null, only these ids may be used. Null means no project restriction.</param>
    /// <param name="suggestions">Team and department pins. They only mark candidates as suggested.</param>
    public static CapabilityCandidateSet Build(IEnumerable<RegisteredCapability> registered, IReadOnlyCollection<string>? projectAllowList = null,
        IReadOnlyCollection<string>? suggestions = null)
    {
        var candidates = new Dictionary<string, CapabilityCandidate>(StringComparer.OrdinalIgnoreCase);
        var excluded = new Dictionary<string, SelectionError>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in registered)
        {
            if (item.Id.Length == 0 || candidates.ContainsKey(item.Id) || excluded.ContainsKey(item.Id)) continue;
            if (!item.Enabled) excluded[item.Id] = new(item.Id, "disabled", $"'{item.Id}' is registered but turned off.");
            else if (item.DeniedReason.Length > 0) excluded[item.Id] = new(item.Id, "not_permitted", $"'{item.Id}' is not permitted: {item.DeniedReason}");
            else if (projectAllowList is not null && !projectAllowList.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
                excluded[item.Id] = new(item.Id, "project_policy", $"'{item.Id}' is not allowed by this project's policy.");
            else candidates[item.Id] = new(item.Kind, item.Id, item.Name.Length > 0 ? item.Name : item.Id, item.Description, suggestions?.Contains(item.Id, StringComparer.OrdinalIgnoreCase) == true);
        }
        return new(candidates, excluded);
    }

    /// <summary>Validation only. Returns one structured error per refused id; an empty list means every choice is acceptable.</summary>
    public IReadOnlyList<SelectionError> Validate(IEnumerable<string> chosen)
    {
        var errors = new List<SelectionError>();
        foreach (var id in chosen.Select(value => (value ?? "").Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_candidates.ContainsKey(id)) continue;
            errors.Add(_excluded.TryGetValue(id, out var known) ? known : new(id, "unknown_capability", $"'{id}' is not a registered capability."));
        }
        return errors;
    }

    /// <summary>Canonical ids for a validated choice (the registered spelling), in the order chosen.</summary>
    public IReadOnlyList<string> Canonical(IEnumerable<string> chosen) =>
        chosen.Select(value => (value ?? "").Trim()).Where(_candidates.ContainsKey).Select(id => _candidates[id].Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The structured error the planning model receives so it can choose again.</summary>
    public static string ErrorMessage(string taskLabel, IReadOnlyList<SelectionError> errors) =>
        $"Capability choice refused for task '{taskLabel}': " + JsonSerializer.Serialize(errors.Select(error => new { id = error.Id, code = error.Code, message = error.Message }))
        + ". Choose again from the candidate list. T-Rex never substitutes a capability for you; an empty list is allowed.";

    /// <summary>The candidate list shown to the planning model. Nothing in it is required.</summary>
    public string PromptSection()
    {
        if (_candidates.Count == 0) return "";
        var builder = new StringBuilder();
        builder.AppendLine("T-REX LIBRARY: AN OPEN TOOLBOX (skills, connected tools/MCP servers and workflows, registered, enabled and permitted). "
            + "You may choose freely from all of it to give the best result. Per task, list in \"capabilities\" only the ids that step really needs, and say why in \"capability_reason\". "
            + "T-Rex hands each chosen id to that task's agent only: a skill's instructions, a tool's live connection. Nothing is forced. None is required; an empty list is valid when no entry helps. "
            + "When an agent lacks an ability natively (for example generating images or video, reading mail, searching the web), look here first: an entry often supplies it. "
            + "T-Rex rejects ids that are not on this list.");
        foreach (var candidate in Candidates)
        {
            var description = candidate.Description.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (description.Length > DescriptionLimit) description = description[..DescriptionLimit].TrimEnd() + "...";
            builder.AppendLine($"- {candidate.Id} ({(candidate.Kind == CapabilityKind.Tool ? "tool" : "skill")}): {description}{(candidate.Suggested ? " [suggested by the team]" : "")}");
        }
        return builder.ToString();
    }
}

/// <summary>A choice the model made for a plan that still fails validation after the bounded retries.</summary>
public sealed class CapabilitySelectionException(string message) : PlanException(message);
