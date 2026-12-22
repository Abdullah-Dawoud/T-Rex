namespace Trex.Core.Spino;

/// <summary>
/// The language the person talks to Spino in. Whisper is told it (so Arabic speech is never written out as Turkish or Portuguese),
/// the model replies in it, and the voice and dictation follow it. "auto" lets Whisper guess, for people who switch languages.
/// </summary>
public static class SpinoLanguages
{
    /// <summary>The choices, in the order the settings show them: code and its name.</summary>
    public static IReadOnlyList<(string Code, string Name)> All { get; } =
    [
        ("ar-en", "Arabic (Egyptian) with English"),
        ("ar", "Arabic"),
        ("en", "English"),
        ("auto", "Auto (detects the language)"),
        ("fr", "Français"),
        ("de", "Deutsch"),
        ("es", "Español"),
        ("it", "Italiano"),
        ("pt", "Português"),
        ("tr", "Türkçe"),
        ("ru", "Русский"),
        ("zh", "中文"),
        ("ja", "日本語"),
        ("hi", "हिन्दी"),
    ];

    /// <summary>A code from the list; anything else (or an older setting) becomes Arabic with English.</summary>
    public static string Normalize(string? code) =>
        All.Any(language => language.Code == code) ? code! : "ar-en";

    /// <summary>What Whisper is told: one language code, or null to let it guess. Arabic with English is Arabic: Whisper keeps the
    /// English words as they are said, and it never drifts into another language.</summary>
    public static string? Whisper(string code) => Normalize(code) switch
    {
        "auto" => null,
        "ar-en" => "ar",
        var single => single,
    };

    /// <summary>The line in Spino's prompt about which language to answer in.</summary>
    public static string ReplyRule(string code) => Normalize(code) switch
    {
        "auto" => "Reply in the language the person used (Egyptian Arabic for Arabic).",
        "ar-en" => "The person speaks Egyptian Arabic mixed with English words; reply in Egyptian Arabic.",
        "ar" => "Reply in Egyptian Arabic.",
        var other => "Reply in " + EnglishName(other) + ".",
    };

    /// <summary>A browser language tag for listening and the free voice ("ar-EG", "en-US", "fr-FR"…).</summary>
    public static string Culture(string code) => Normalize(code) switch
    {
        "en" => "en-US",
        "fr" => "fr-FR",
        "de" => "de-DE",
        "es" => "es-ES",
        "it" => "it-IT",
        "pt" => "pt-BR",
        "tr" => "tr-TR",
        "ru" => "ru-RU",
        "zh" => "zh-CN",
        "ja" => "ja-JP",
        "hi" => "hi-IN",
        _ => "ar-EG",
    };

    private static string EnglishName(string code) => code switch
    {
        "en" => "English",
        "fr" => "French",
        "de" => "German",
        "es" => "Spanish",
        "it" => "Italian",
        "pt" => "Portuguese",
        "tr" => "Turkish",
        "ru" => "Russian",
        "zh" => "Chinese",
        "ja" => "Japanese",
        "hi" => "Hindi",
        _ => "the person's language",
    };
}
