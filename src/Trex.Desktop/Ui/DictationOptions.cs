namespace Trex.Desktop.Ui;

/// <summary>Dictation settings shared by the recognizers and the dictation bar.</summary>
public static class DictationOptions
{
    /// <summary>
    /// Spoken language: "ar" or "en". Arabic is the default: leaving the language on automatic made short phrases come back in the
    /// wrong language, which reads as bad hearing rather than a wrong guess.
    /// </summary>
    public static volatile string Language = "ar";

    public static readonly IReadOnlyList<(string Code, string Label)> Languages = [("ar", "Arabic"), ("en", "English")];

    public static string Next(string current)
    {
        var index = 0;
        for (var i = 0; i < Languages.Count; i++) if (Languages[i].Code == current) index = i;
        return Languages[(index + 1) % Languages.Count].Code;
    }

    public static string LabelOf(string code) => Languages.FirstOrDefault(item => item.Code == code).Label ?? "Arabic";
}
