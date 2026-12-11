namespace Trex.Core.Orchestration;

/// <summary>
/// The script a request is written in, named for the agents. Only scripts a model can misread are named; Latin-script text is left alone,
/// because its language cannot be told from the letters and models read it reliably.
/// </summary>
public static class RequestLanguage
{
    private static readonly (string Name, Func<char, bool> Letter)[] Scripts =
    [
        ("Arabic", letter => letter is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻿'),
        ("Hebrew", letter => letter is >= '֐' and <= '׿'),
        ("Cyrillic script", letter => letter is >= 'Ѐ' and <= 'ӿ'),
        ("Greek", letter => letter is >= 'Ͱ' and <= 'Ͽ'),
        ("Devanagari script", letter => letter is >= 'ऀ' and <= 'ॿ'),
        ("Thai", letter => letter is >= '฀' and <= '๿'),
        ("Korean", letter => letter is >= '가' and <= '힯' or >= 'ᄀ' and <= 'ᇿ'),
        ("Japanese", letter => letter is >= '぀' and <= 'ヿ'),
        ("Chinese", letter => letter is >= '一' and <= '鿿'),
    ];

    /// <summary>The script's name when most letters of the request are in it, otherwise empty.</summary>
    public static string Of(string request)
    {
        var letters = request.Where(char.IsLetter).ToList();
        if (letters.Count == 0) return "";
        foreach (var (name, letter) in Scripts)
            if (letters.Count(letter) * 2 > letters.Count) return name;
        // Japanese mixes kana with Chinese characters: any kana among mostly CJK text is Japanese.
        if (letters.Any(Scripts[7].Letter) && letters.Count(item => Scripts[7].Letter(item) || Scripts[8].Letter(item)) * 2 > letters.Count) return "Japanese";
        return "";
    }
}
