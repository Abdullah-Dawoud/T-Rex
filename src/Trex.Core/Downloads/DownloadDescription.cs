namespace Trex.Core.Downloads;

/// <summary>Publisher-provided setup context; it does not establish license clearance or transfer integrity.</summary>
public sealed record DownloadDescription(string Name, string Purpose, string Publisher, string? License);
