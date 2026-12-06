using System.Text;

namespace Decasoft.DevOpsPlatform.Domain.Projects;

/// <summary>
/// Whether a name's letters come from one script, or from a mix Unicode's "highly restrictive" profile allows (UTS #39,
/// section 5.2): Latin with Han and the Japanese kana, with Han and Bopomofo, or with Han and Hangul. Any other mix, such
/// as a Cyrillic letter that looks Latin inside a Latin name, can make two different names look the same. Digits,
/// punctuation and combining marks are not letters and count for no script.
/// </summary>
internal static class NameScripts
{
    // U+02BC is a letter for Unicode but an apostrophe to the reader ("Hawai'i"), and its script is Common.
    private const int ModifierApostrophe = 0x02BC;

    private static readonly string[][] AllowedMixes =
    [
        ["Latin", "Han", "Hiragana", "Katakana"],
        ["Latin", "Han", "Bopomofo"],
        ["Latin", "Han", "Hangul"],
    ];

    // The scripts whose letters are confused with Latin or with each other, and those of the allowed mixes. Any other
    // letter counts as the script of its 128-character block, which can only make a mix stricter.
    private static readonly (int First, int Last, string Script)[] Ranges =
    [
        (0x0041, 0x005A, "Latin"), (0x0061, 0x007A, "Latin"), (0x00AA, 0x00AA, "Latin"), (0x00BA, 0x00BA, "Latin"),
        (0x00C0, 0x02FF, "Latin"),
        (0x1D00, 0x1D25, "Latin"), (0x1D26, 0x1D2A, "Greek"), (0x1D2B, 0x1D2B, "Cyrillic"), (0x1D2C, 0x1D5C, "Latin"),
        (0x1D5D, 0x1D61, "Greek"), (0x1D62, 0x1D65, "Latin"), (0x1D66, 0x1D6A, "Greek"), (0x1D6B, 0x1D77, "Latin"),
        (0x1D78, 0x1D78, "Cyrillic"), (0x1D79, 0x1DBE, "Latin"), (0x1DBF, 0x1DBF, "Greek"), (0x1E00, 0x1EFF, "Latin"), (0x2071, 0x207F, "Latin"),
        (0x2090, 0x209C, "Latin"), (0x2C60, 0x2C7F, "Latin"), (0xA720, 0xA7FF, "Latin"),
        (0xAB30, 0xAB64, "Latin"), (0xAB65, 0xAB65, "Greek"), (0xAB66, 0xAB6F, "Latin"),
        (0xFB00, 0xFB06, "Latin"), (0xFF21, 0xFF3A, "Latin"), (0xFF41, 0xFF5A, "Latin"), (0x10780, 0x107BF, "Latin"),
        (0x1DF00, 0x1DFFF, "Latin"),
        (0x0370, 0x03FF, "Greek"), (0x1F00, 0x1FFF, "Greek"),
        (0x0400, 0x052F, "Cyrillic"), (0x1C80, 0x1C8F, "Cyrillic"), (0x2DE0, 0x2DFF, "Cyrillic"), (0xA640, 0xA69F, "Cyrillic"),
        (0x0530, 0x058F, "Armenian"), (0xFB13, 0xFB17, "Armenian"),
        (0x0590, 0x05FF, "Hebrew"), (0xFB1D, 0xFB4F, "Hebrew"),
        (0x0600, 0x06FF, "Arabic"), (0x0750, 0x077F, "Arabic"), (0x0870, 0x08FF, "Arabic"), (0xFB50, 0xFDFF, "Arabic"), (0xFE70, 0xFEFF, "Arabic"),
        (0x10A0, 0x10FF, "Georgian"), (0x1C90, 0x1CBF, "Georgian"), (0x2D00, 0x2D2F, "Georgian"),
        (0x1100, 0x11FF, "Hangul"), (0x3130, 0x318F, "Hangul"), (0xA960, 0xA97F, "Hangul"), (0xAC00, 0xD7FF, "Hangul"), (0xFFA0, 0xFFDC, "Hangul"),
        (0x3040, 0x309F, "Hiragana"),
        (0x30A0, 0x30FF, "Katakana"), (0x31F0, 0x31FF, "Katakana"), (0xFF66, 0xFF9F, "Katakana"),
        (0x3100, 0x312F, "Bopomofo"), (0x31A0, 0x31BF, "Bopomofo"),
        (0x2E80, 0x2FDF, "Han"), (0x3005, 0x3007, "Han"), (0x3021, 0x3029, "Han"), (0x3038, 0x303B, "Han"), (0x3400, 0x4DBF, "Han"),
        (0x4E00, 0x9FFF, "Han"), (0xF900, 0xFAFF, "Han"), (0x20000, 0x3FFFF, "Han"),
    ];

    public static bool IsSingleScript(string name)
    {
        var scripts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rune in name.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && rune.Value != ModifierApostrophe)
            {
                scripts.Add(ScriptOf(rune.Value));
            }
        }

        return scripts.Count <= 1 || AllowedMixes.Any(scripts.IsSubsetOf);
    }

    private static string ScriptOf(int codePoint)
    {
        foreach (var (first, last, script) in Ranges)
        {
            if (codePoint >= first && codePoint <= last)
            {
                return script;
            }
        }

        return $"Block {codePoint >> 7:X}";
    }
}
