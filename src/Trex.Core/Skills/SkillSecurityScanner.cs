using System.Text.Json;
using Trex.Core.Connections;
using Trex.Core.Runtime;

namespace Trex.Core.Skills;

public sealed record SkillScanFinding(string Severity, string Title, string File, string Recommendation);
public sealed record SkillScanReport(IReadOnlyList<SkillScanFinding> Findings);
public delegate Task<bool> ReviewStagedSkill(string folder, CancellationToken cancellationToken);

public interface ISkillSecurityScanner
{
    Task<SkillScanReport> ScanAsync(string folder, CancellationToken cancellationToken);
}

public sealed class CiscoSkillScanner(ManagedPackages packages, ProcessRunner runner) : ISkillSecurityScanner
{
    public const string Id = "cisco-skill-scanner";
    public const string Version = "2.3.2";
    private readonly SemaphoreSlim _operation = new(1);
    public ManagedInstall? Installed => packages.Installed(Id);

    public async Task InstallAsync(CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try { await packages.InstallAsync(Id, new("pypi", "cisco-ai-skill-scanner", Version, "skill-scanner", []), null, token, "Cisco Skill Scanner").ConfigureAwait(false); }
        finally { _operation.Release(); }
    }

    public async Task UninstallAsync(CancellationToken token)
    {
        await _operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!packages.Remove(Id)) throw new IOException("The scanner could not be removed.");
        }
        finally { _operation.Release(); }
    }

    public async Task<SkillScanReport> ScanAsync(string folder, CancellationToken cancellationToken)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var install = Installed ?? throw new InvalidOperationException("Install Cisco Skill Scanner from Tools first.");
            var result = await runner.RunAsync(new()
            {
                FileName = install.Command,
                Arguments = ["scan", Path.GetFullPath(folder), "--format", "json", "--use-behavioral"],
                WorkingDirectory = packages.Location(Id),
                Environment = packages.IsolatedToolEnvironment(Id),
                Timeout = TimeSpan.FromMinutes(2), MaxCaptureChars = 1024 * 1024,
                HideCommandArguments = true, Label = "Skill security scan",
            }, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.Succeeded || result.OutputTruncated)
                throw new IOException($"Skill scan incomplete ({result.Outcome}). {Redactor.Redact(result.Stderr)}");
            return ParseReport(result.Stdout);
        }
        finally { _operation.Release(); }
    }

    public static SkillScanReport ParseReport(string json)
    {
        using var report = JsonDocument.Parse(json);
        if (!report.RootElement.TryGetProperty("findings", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The scanner returned an incomplete report.");
        return new(items.EnumerateArray().Select(item => new SkillScanFinding(
            Field(item, "severity"), Field(item, "title"), Field(item, "file_path"), Field(item, "remediation"))).ToArray());
    }

    private static string Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? Redactor.Redact(value.GetString() ?? "") : "";
}
