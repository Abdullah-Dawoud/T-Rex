using Trex.Core;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

internal static class ProfessionalReviewExamples
{
    public static Control? Build(TrexCore core)
    {
        if (!File.Exists(Path.Combine(core.Platform.Paths.DataRoot, "professional-review-fixtures.json"))) return null;
        return Kit.Card(Kit.Column(8, Kit.Text("Example team cards", "subtitle"),
            Kit.Text("These three examples show the states a team card can be in. Real team cards use what is actually on this computer; nothing here was checked.", "small"),
            Kit.Wrap(Kit.Badge("Ready · example", Tone.Success), Kit.Text("Everything required and recommended is ready", "small")),
            Kit.Wrap(Kit.Badge("Partly ready · example", Tone.Warning), Kit.Text("Required items are ready; a recommended skill is missing", "small")),
            Kit.Wrap(Kit.Badge("Needs setup · example", Tone.Warning), Kit.Text("A required agent or tool is unavailable", "small"))), 14);
    }
}
