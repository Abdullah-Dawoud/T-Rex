using System.Globalization;
using System.Text.Json;

namespace Trex.Core.Agents;

/// <summary>One nullable envelope shared by every adapter. Missing values never become zero.</summary>
public static class ProviderUsage
{
    public static string Coverage(UsageReport? usage) => usage is null ? "Not reported" : usage.IsPartialAggregate || usage.InputTokens is null || usage.OutputTokens is null ? "Partial" : "Known";
    public static string Cost(UsageReport? usage) => usage?.CostUsd is { } cost ? "$" + cost.ToString("0.######", CultureInfo.InvariantCulture) + " reported" : "Cost unavailable";
    public static string Describe(UsageReport? usage) => usage is null ? "Not reported by provider" :
        $"{Coverage(usage)} · Input {Number(usage.InputTokens)} · Output {Number(usage.OutputTokens)} · Cached {Number(usage.CachedInputTokens)} · Reasoning {Number(usage.ReasoningTokens)} · {Cost(usage)}";
    public static string Number(long? value) => value?.ToString("N0", CultureInfo.InvariantCulture) ?? "Not reported by provider";
    public static UsageReport Sanitized(this UsageReport usage) => usage with
    {
        Source = Runtime.Redactor.Redact(usage.Source.Length > 200 ? usage.Source[..200] : usage.Source),
        RawMetadata = usage.RawMetadata.Take(40).Where(pair => pair.Value.Length <= 1000)
            .ToDictionary(pair => Runtime.Redactor.Redact(pair.Key), pair => Runtime.Redactor.Redact(pair.Value)),
    };
    public static IReadOnlyDictionary<string, string> NumericMetadata(JsonElement usage) => usage.ValueKind != JsonValueKind.Object ? new Dictionary<string, string>() : usage.EnumerateObject()
        .Where(p => p.Value.ValueKind is JsonValueKind.Number or JsonValueKind.Null).Take(40).ToDictionary(p => p.Name, p => p.Value.GetRawText());
}
