using System.Globalization;
using System.Text;

namespace Decasoft.DevOpsPlatform.Application.Secrets;

/// <summary>
/// The text as a person reads it: hidden format characters (zero-width, bidi controls, tag characters) removed and
/// full-width ASCII folded, so neither splits or disguises a secret. Keeps where each character came from.
/// </summary>
internal sealed class ReadableText
{
    private readonly int[]? _origins;

    private ReadableText(string text, int[]? origins)
    {
        Text = text;
        _origins = origins;
    }

    public string Text { get; }

    public static ReadableText From(string original)
    {
        if (!original.Any(NeedsFolding))
        {
            return new ReadableText(original, null);
        }

        var text = new StringBuilder(original.Length);
        var origins = new List<int>(original.Length);

        for (var index = 0; index < original.Length; index++)
        {
            if (char.IsHighSurrogate(original[index]) && index + 1 < original.Length && char.IsLowSurrogate(original[index + 1]))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(char.ConvertToUtf32(original[index], original[index + 1])) != UnicodeCategory.Format)
                {
                    text.Append(original[index]).Append(original[index + 1]);
                    origins.Add(index);
                    origins.Add(index + 1);
                }

                index++;
                continue;
            }

            if (CharUnicodeInfo.GetUnicodeCategory(original[index]) == UnicodeCategory.Format)
            {
                continue;
            }

            text.Append(Fold(original[index]));
            origins.Add(index);
        }

        return new ReadableText(text.ToString(), [.. origins]);
    }

    /// <summary>The place in the original text of a stretch of this one, hidden characters inside it included.</summary>
    public (int Start, int Length) Original(int start, int length)
    {
        if (_origins is null || length == 0)
        {
            return (start, length);
        }

        var first = _origins[start];
        var last = _origins[start + length - 1];
        return (first, last - first + 1);
    }

    public static char Fold(char character) =>
        character switch
        {
            >= '\uFF01' and <= '\uFF5E' => (char)(character - 0xFEE0),
            '\u3000' => ' ',
            _ => character,
        };

    private static bool NeedsFolding(char character) =>
        char.IsSurrogate(character)
        || CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.Format
        || Fold(character) != character;
}
