using System.Globalization;

namespace Decasoft.DevOpsPlatform.Web.UI;

public static class PersonaInitials
{
    /// <summary>The first and last words' first characters as a reader sees them, so an emoji or an accent built from two code points stays whole.</summary>
    public static string Of(string? name)
    {
        var words = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length switch
        {
            0 => "?",
            1 => First(words[0]),
            _ => First(words[0]) + First(words[^1]),
        };
    }

    private static string First(string word) =>
        StringInfo.GetNextTextElement(word).ToUpperInvariant();
}
