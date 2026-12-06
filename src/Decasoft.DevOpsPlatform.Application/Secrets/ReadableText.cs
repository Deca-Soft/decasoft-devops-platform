using System.Globalization;
using System.Text;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// The text as a person reads it: invisible characters and terminal escapes removed, NFKC per code point, look-alike
/// letters and hyphens folded to ASCII. Keeps where each character came from.
/// </summary>
internal sealed class ReadableText
{
    private const char Escape = '\u001B';

    // Cyrillic, Greek, Armenian and Latin look-alikes of the letters in the token prefixes the detectors know (UTS #39 skeletons).
    private static readonly Dictionary<char, char> LookAlikes = new()
    {
        ['\u0430'] = 'a', ['\u0435'] = 'e', ['\u043E'] = 'o', ['\u0440'] = 'p', ['\u0441'] = 'c', ['\u0443'] = 'y',
        ['\u0445'] = 'x', ['\u0456'] = 'i', ['\u0455'] = 's', ['\u0458'] = 'j', ['\u04BB'] = 'h', ['\u051B'] = 'q',
        ['\u051D'] = 'w', ['\u043A'] = 'k', ['\u0410'] = 'A', ['\u0412'] = 'B', ['\u0415'] = 'E', ['\u041A'] = 'K',
        ['\u041C'] = 'M', ['\u041D'] = 'H', ['\u041E'] = 'O', ['\u0420'] = 'P', ['\u0421'] = 'C', ['\u0422'] = 'T',
        ['\u0425'] = 'X', ['\u0406'] = 'I', ['\u0405'] = 'S', ['\u0408'] = 'J', ['\u0391'] = 'A', ['\u0392'] = 'B',
        ['\u0395'] = 'E', ['\u0396'] = 'Z', ['\u0397'] = 'H', ['\u0399'] = 'I', ['\u039A'] = 'K', ['\u039C'] = 'M',
        ['\u039D'] = 'N', ['\u039F'] = 'O', ['\u03A1'] = 'P', ['\u03A4'] = 'T', ['\u03A5'] = 'Y', ['\u03A7'] = 'X',
        ['\u03B1'] = 'a', ['\u03B9'] = 'i', ['\u03BA'] = 'k', ['\u03BD'] = 'v', ['\u03BF'] = 'o', ['\u03C1'] = 'p',
        ['\u03C5'] = 'u', ['\u0131'] = 'i', ['\u0261'] = 'g', ['\u0585'] = 'o', ['\u057D'] = 'u', ['\u0570'] = 'h',
        ['\u0581'] = 'g', ['\u2010'] = '-', ['\u2011'] = '-', ['\u2012'] = '-', ['\u2013'] = '-', ['\u2212'] = '-',
    };

    private readonly int[]? _starts;
    private readonly int[]? _ends;

    private ReadableText(string text, int[]? starts, int[]? ends)
    {
        Text = text;
        _starts = starts;
        _ends = ends;
    }

    public string Text { get; }

    public static ReadableText From(string original)
    {
        if (!original.Any(NeedsWork))
        {
            return new ReadableText(original, null, null);
        }

        var text = new StringBuilder(original.Length);
        var starts = new List<int>(original.Length);
        var ends = new List<int>(original.Length);

        for (var index = 0; index < original.Length;)
        {
            var character = original[index];
            if (character == Escape)
            {
                index = AfterEscapeSequence(original, index);
                continue;
            }

            var width = char.IsHighSurrogate(character) && index + 1 < original.Length && char.IsLowSurrogate(original[index + 1]) ? 2 : 1;
            var codePoint = width == 2 ? char.ConvertToUtf32(character, original[index + 1]) : character;
            var end = index + width;

            if (codePoint == '\u0085')
            {
                Append(text, starts, ends, '\n', index, end);
            }
            else if (!IsInvisible(codePoint))
            {
                var unit = original.Substring(index, width);
                var lone = width == 1 && char.IsSurrogate(character);
                foreach (var folded in codePoint < 0x80 || lone ? unit : unit.Normalize(NormalizationForm.FormKC))
                {
                    if (!IsInvisible(folded))
                    {
                        Append(text, starts, ends, LookAlikes.GetValueOrDefault(folded, folded), index, end);
                    }
                }
            }

            index = end;
        }

        return new ReadableText(text.ToString(), [.. starts], [.. ends]);
    }

    /// <summary>The place in the original text of a stretch of this one, hidden characters inside it included.</summary>
    public (int Start, int Length) Original(int start, int length)
    {
        if (_starts is null || _ends is null || length == 0)
        {
            return (start, length);
        }

        var first = _starts[start];
        return (first, _ends[start + length - 1] - first);
    }

    // Every Default_Ignorable_Code_Point (Unicode DerivedCoreProperties) and every control but tab, line feed and carriage return.
    public static bool IsInvisible(int codePoint) =>
        codePoint is not ('\t' or '\n' or '\r')
        && (codePoint < 0x20
            || codePoint is >= 0x7F and <= 0x9F
            || codePoint is 0x00AD or 0x034F or 0x061C or 0x3164 or 0xFFA0 or 0xFEFF
            || codePoint is >= 0x115F and <= 0x1160
            || codePoint is >= 0x17B4 and <= 0x17B5
            || codePoint is >= 0x180B and <= 0x180F
            || codePoint is >= 0x200B and <= 0x200F
            || codePoint is >= 0x202A and <= 0x202E
            || codePoint is >= 0x2060 and <= 0x206F
            || codePoint is >= 0xFE00 and <= 0xFE0F
            || codePoint is >= 0xFFF0 and <= 0xFFF8
            || codePoint is >= 0x1BCA0 and <= 0x1BCA3
            || codePoint is >= 0x1D173 and <= 0x1D17A
            || codePoint is >= 0xE0000 and <= 0xE0FFF
            || (codePoint is <= 0xFFFF and not (>= 0xD800 and <= 0xDFFF) && CharUnicodeInfo.GetUnicodeCategory((char)codePoint) == UnicodeCategory.Format));

    private static void Append(StringBuilder text, List<int> starts, List<int> ends, char character, int start, int end)
    {
        text.Append(character);
        starts.Add(start);
        ends.Add(end);
    }

    // CSI (ESC [ ... final byte) and OSC (ESC ] ... BEL or ESC \) are dropped whole; any other escape drops ESC and the next character.
    private static int AfterEscapeSequence(string text, int index)
    {
        var next = index + 1;
        if (next >= text.Length)
        {
            return next;
        }

        if (text[next] == '[')
        {
            var at = next + 1;
            while (at < text.Length && text[at] is >= ' ' and <= '?')
            {
                at++;
            }

            return at < text.Length && text[at] is >= '@' and <= '~' ? at + 1 : at;
        }

        if (text[next] == ']')
        {
            for (var at = next + 1; at < text.Length; at++)
            {
                if (text[at] == '\u0007')
                {
                    return at + 1;
                }

                if (text[at] == Escape && at + 1 < text.Length && text[at + 1] == '\\')
                {
                    return at + 2;
                }
            }

            return text.Length;
        }

        return next + 1;
    }

    private static bool NeedsWork(char character) => character >= 0x7F || (character < 0x20 && character is not ('\t' or '\n' or '\r'));
}
