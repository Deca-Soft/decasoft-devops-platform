using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>The submit check's tokenizer and token-bounded matching (docs/23 §4.4 "Tokenizer and matching").</summary>
public static class SubmitCheckText
{
    public const int MinimumMatchLength = 4;

    /// <summary>NFKC, without control and format characters, then lower-cased with the invariant culture.</summary>
    public static string Normalize(string value) => ToolResultCurator.Normalize(value).ToLowerInvariant();

    /// <summary>Whether <paramref name="value"/> occurs in <paramref name="text"/> with a separator, or an end of the text, on both sides.</summary>
    public static bool AppearsIn(string value, string text) => AppearsInNormalized(Normalize(value), Normalize(text));

    /// <summary>Values shorter than four characters, numbers and booleans never match by text.</summary>
    public static bool IsMatchable(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalized = Normalize(value).Trim();
        return normalized.Length >= MinimumMatchLength
            && !decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            && !bool.TryParse(normalized, out _);
    }

    internal static bool AppearsInNormalized(string value, string text)
    {
        if (value.Length == 0)
        {
            return false;
        }

        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal))
        {
            if (IsBoundaryBefore(text, at) && IsBoundaryAfter(text, at + value.Length))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBoundaryBefore(string text, int index) =>
        index == 0 || Rune.DecodeLastFromUtf16(text.AsSpan(0, index), out var rune, out _) != System.Buffers.OperationStatus.Done || !IsWordRune(rune);

    private static bool IsBoundaryAfter(string text, int index) =>
        index >= text.Length || Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out _) != System.Buffers.OperationStatus.Done || !IsWordRune(rune);

    // A separator is anything that is not a letter or a digit (Unicode L or N).
    private static bool IsWordRune(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;
}
