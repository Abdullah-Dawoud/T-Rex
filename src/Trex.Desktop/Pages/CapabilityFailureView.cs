using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public static class CapabilityFailureView
{
    public static Control Build(Exception error, string stage)
    {
        var failure = error as SkillException;
        var repair = failure?.NextAction is { Length: > 0 } next ? next : error is IOException or UnauthorizedAccessException
            ? "Close programs using the skill files, check this profile's folder access, then retry. Existing files are retained."
            : "Review source, prerequisites and permissions, correct the blocker, then retry setup.";
        return Kit.Column(12,
            Kit.Text("Setup paused · " + (failure?.Stage is { Length: > 0 } recorded ? recorded : stage), "subtitle"),
            Kit.Selectable(Redactor.Redact(error.Message), "body"),
            Kit.Selectable("Repair · " + repair, "small"),
            Kit.Text(failure?.Retryable == true ? "Retry is safe after correction; the previous verified installation is retained." : "Review the blocker before retrying. The original request and conversation are preserved.", "caption"),
            new Expander { Header = "Diagnostic details", Content = new ScrollViewer { MaxHeight = 260, Content = Kit.Selectable(Redactor.Redact(error.ToString())[..Math.Min(Redactor.Redact(error.ToString()).Length, 4000)], "mono") } });
    }
}
