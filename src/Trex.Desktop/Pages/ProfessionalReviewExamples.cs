using Trex.Core;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

internal static class ProfessionalReviewExamples
{
    public static Control? Build(TrexCore core)
    {
        if (!File.Exists(Path.Combine(core.Platform.Paths.DataRoot, "professional-review-fixtures.json"))) return null;
        return Kit.Card(Kit.Column(8, Kit.Text("Synthetic readiness examples", "subtitle"),
            Kit.Text("These examples show the three states. Real team cards use what is actually on this computer. No AI ran for these examples.", "small"),
            Kit.Wrap(Kit.Badge("Ready · simulation", Tone.Success), Kit.Text("All required and recommended capabilities satisfied", "small")),
            Kit.Wrap(Kit.Badge("Partially ready · simulation", Tone.Warning), Kit.Text("Required capabilities available; recommended skill missing", "small")),
            Kit.Wrap(Kit.Badge("Needs setup · simulation", Tone.Warning), Kit.Text("A required AI or tool is unavailable", "small"))), 14);
    }
}
