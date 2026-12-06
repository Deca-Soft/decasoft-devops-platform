using System.Globalization;
using System.Text;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// The text as a person reads it: invisible characters, combining marks and terminal escapes removed, NFKC per code point,
/// and look-alike characters folded to their ASCII skeleton (UTS #39). Keeps where each character came from.
/// </summary>
internal sealed class ReadableText
{
    private const char Escape = '\u001B';
    private const int LongestOperatingSystemCommand = 512;
    private const int MostIntermediateBytes = 4;

    private static readonly Dictionary<int, char> Skeletons = BuildSkeletons();

    private readonly int[]? _starts;
    private readonly int[]? _ends;

    private ReadableText(string text, int[]? starts, int[]? ends)
    {
        Text = text;
        _starts = starts;
        _ends = ends;
    }

    public string Text { get; }

    /// <param name="parseEscapes">False drops every control character and keeps the bytes of a terminal escape sequence as text.</param>
    public static ReadableText From(string original, bool parseEscapes = true)
    {
        if (!original.Any(NeedsWork) && !HasLoneCarriageReturn(original))
        {
            return new ReadableText(original, null, null);
        }

        var text = new StringBuilder(original.Length);
        var starts = new List<int>(original.Length);
        var ends = new List<int>(original.Length);
        var terminators = parseEscapes ? OperatingSystemCommandEnds(original) : null;

        for (var index = 0; index < original.Length;)
        {
            var character = original[index];
            if (character == Escape && terminators is not null)
            {
                index = AfterEscapeSequence(original, index, terminators);
                continue;
            }

            var width = char.IsHighSurrogate(character) && index + 1 < original.Length && char.IsLowSurrogate(original[index + 1]) ? 2 : 1;
            var codePoint = width == 2 ? char.ConvertToUtf32(character, original[index + 1]) : character;
            var end = index + width;

            if (codePoint is '\u0085' or '\u2028' or '\u2029' || (character == '\r' && (end >= original.Length || original[end] != '\n')))
            {
                Append(text, starts, ends, '\n', index, end);
            }
            else if (!IsInvisible(codePoint))
            {
                var unit = original.Substring(index, width);
                var lone = width == 1 && char.IsSurrogate(character);
                var normalized = codePoint < 0x80 || lone ? unit : unit.Normalize(NormalizationForm.FormKC);
                for (var at = 0; at < normalized.Length; at++)
                {
                    var pair = char.IsHighSurrogate(normalized[at]) && at + 1 < normalized.Length && char.IsLowSurrogate(normalized[at + 1]);
                    var folded = pair ? char.ConvertToUtf32(normalized[at], normalized[at + 1]) : normalized[at];
                    if (!IsInvisible(folded))
                    {
                        if (Skeletons.TryGetValue(folded, out var skeleton))
                        {
                            Append(text, starts, ends, skeleton, index, end);
                        }
                        else
                        {
                            Append(text, starts, ends, normalized[at], index, end);
                            if (pair)
                            {
                                Append(text, starts, ends, normalized[at + 1], index, end);
                            }
                        }
                    }

                    at += pair ? 1 : 0;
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

    // Default_Ignorable_Code_Point (Unicode DerivedCoreProperties), every Format character, combining marks, the braille
    // blank, and every control but tab, line feed and carriage return.
    public static bool IsInvisible(int codePoint) =>
        codePoint is not ('\t' or '\n' or '\r')
        && (codePoint < 0x20
            || codePoint is >= 0x7F and <= 0x9F
            || codePoint is 0x00AD or 0x034F or 0x061C or 0x2800 or 0x3164 or 0xFFA0 or 0xFEFF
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
            || (codePoint is not (>= 0xD800 and <= 0xDFFF) && CharUnicodeInfo.GetUnicodeCategory(codePoint)
                is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark));

    private static void Append(StringBuilder text, List<int> starts, List<int> ends, char character, int start, int end)
    {
        text.Append(character);
        starts.Add(start);
        ends.Add(end);
    }

    // A complete CSI (ESC [ parameters final), a terminated OSC (ESC ] ... BEL or ESC \) and any other complete sequence
    // (ESC, intermediates, final: "ESC 7", "ESC ( B") are dropped whole; otherwise only the ESC goes. A sequence that swallows
    // a letter a terminal would show is still read in the control-stripped copy.
    private static int AfterEscapeSequence(string text, int index, int[] terminators)
    {
        var next = index + 1;
        if (next < text.Length && text[next] == '[')
        {
            var at = next + 1;
            while (at < text.Length && text[at] is >= '\u0020' and <= '\u003F')
            {
                at++;
            }

            return at < text.Length && text[at] is >= '\u0040' and <= '\u007E' ? at + 1 : next;
        }

        if (next + 1 < text.Length && text[next] == ']' && terminators[next + 1] is var end and > 0 && end - index <= LongestOperatingSystemCommand)
        {
            return end;
        }

        var final = next;
        while (final < text.Length && final - next < MostIntermediateBytes && text[final] is >= '\u0020' and <= '\u002F')
        {
            final++;
        }

        return final < text.Length && text[final] is >= '\u0030' and <= '\u007E' ? final + 1 : next;
    }

    /// <summary>For each position, where the nearest OSC terminator at or after it ends, or 0: one pass, so many openings cost no more than one.</summary>
    private static int[] OperatingSystemCommandEnds(string text)
    {
        var ends = new int[text.Length + 1];
        var end = 0;
        for (var index = text.Length - 1; index >= 0; index--)
        {
            if (text[index] == '\u0007')
            {
                end = index + 1;
            }
            else if (text[index] == Escape && index + 1 < text.Length && text[index + 1] == '\\')
            {
                end = index + 2;
            }

            ends[index] = end;
        }

        return ends;
    }

    // UTS #39 maps a capital I look-alike to 'l', since the skeleton of "I" is "l"; the detectors read capitals as written.
    private static Dictionary<int, char> BuildSkeletons()
    {
        var skeletons = new Dictionary<int, char>(Confusables.Pairs.Length / 2);
        for (var index = 0; index < Confusables.Pairs.Length; index += 2)
        {
            var source = Confusables.Pairs[index];
            var target = (char)Confusables.Pairs[index + 1];
            skeletons[source] = target == 'l' && CharUnicodeInfo.GetUnicodeCategory(source) == UnicodeCategory.UppercaseLetter ? 'I' : target;
        }

        skeletons[0x2012] = '-';
        skeletons[0x2013] = '-';
        return skeletons;
    }

    private static bool HasLoneCarriageReturn(string text) => text.Select((character, at) => character == '\r' && (at + 1 >= text.Length || text[at + 1] != '\n')).Any(lone => lone);

    private static bool NeedsWork(char character) => character >= 0x7F || (character < 0x20 && character is not ('\t' or '\n' or '\r'));
}
