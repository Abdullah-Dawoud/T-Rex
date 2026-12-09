using Trex.Core.Sessions;

namespace Trex.Desktop.Pages;

/// <summary>
/// What a saved outcome says now. A chat stores the words it was saved with, so a sentence fixed in the source never reaches it; the line
/// a person reads is derived from the state, and the stored text stays as evidence.
/// </summary>
public static class OutcomeText
{
    public static string Reason(Session session, string stored)
    {
        if (stored.Length == 0) return stored;
        // A provider writes colour codes into its output and they were being saved and shown as "[93m[1m[0m". Nothing a person reads here
        // carries terminal control characters.
        stored = Trex.Core.Runtime.Redactor.Redact(stored);
        if (stored.Contains("Select an agent with enforced read-only access", StringComparison.Ordinal))
        {
            var blocked = session.RecoveryCheckpoints.Any(item => item.BlocksWrites || item.WriteInspectionRequired);
            return blocked
                ? "This chat recorded changes that were never checked, so its next message is saved instead of run."
                : "This message was saved and never ran. Nothing is running now.";
        }
        // A sentence may not claim a check when the run recorded none.
        if (stored.Contains("File checks were performed during execution", StringComparison.Ordinal)
            && !session.Tasks.SelectMany(task => task.ArtifactChecks).Any())
            return stored.Replace("File checks were performed during execution.", "No file check was recorded for this run.");
        return stored;
    }
}
