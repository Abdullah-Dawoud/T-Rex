using System.Text.RegularExpressions;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Core.Memory;

/// <summary>Classifies observed command evidence only; model text never becomes a test result.</summary>
public static class MemoryTestEvidence
{
    public static bool IsTest(string command) => Regex.IsMatch(command,
        @"\b(dotnet test|pytest|vitest|jest|npm test|npm run test|cargo test|go test|ctest)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static string Describe(SessionCommandEvidence item)
    {
        var status = item.Finished ? "exit code " + (item.ExitCode?.ToString() ?? "unknown") : "completion not observed";
        var safe = Redactor.Redact(RuntimeEvents.SourceLabel(item.Source) + " command: " + item.Command + " | " + status + " | " + item.Output);
        return safe.Length > 700 ? safe[..700] : safe;
    }
}
