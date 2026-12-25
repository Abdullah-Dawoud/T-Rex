using System.Text.Json;

namespace Trex.Core.Spino;

/// <summary>
/// How Spino does its steps, as the person chose it: the quickest way (behind the scenes wherever there is one), or by hand, with its
/// pointer and the keyboard, so they can watch it work. The tools read it from the file; the models hear it with each request, so a
/// change counts from the next one without starting anything again.
/// </summary>
public static class SpinoWorkStyle
{
    public const string FileName = "work-style.json";

    public static bool ByHand { get; private set; }

    /// <summary>Said with each request while the person watches; empty otherwise.</summary>
    public static string Note => ByHand
        ? "(The person chose to watch you work: do it in the apps themselves with the pointer, and the keyboard for text and shortcuts. Press "
          + "every button, menu and tool that shows with click_control or mouse_click, draw with draw_strokes in the app's own colours and tools. No blender_python or revit_code; run_command and write_file only for what no app "
          + "window can do. Still quick: many steps in one do_steps.)"
        : "";

    public static void Set(bool byHand, string? folder = null)
    {
        ByHand = byHand;
        folder ??= SpinoData.DefaultFolder();
        var file = Path.Combine(folder, FileName);
        if (!byHand && !File.Exists(file)) return;
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, JsonSerializer.Serialize(new { by_hand = byHand }));
    }
}
