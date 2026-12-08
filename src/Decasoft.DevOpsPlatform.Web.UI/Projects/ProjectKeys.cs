using System.Globalization;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

public static class ProjectKeys
{
    public const string Hint = "A short id used in URLs and scripts. Leave it empty to use the one made from the name. It can't be changed later.";

    /// <summary>
    /// The key made from a new project's name when the key is left empty: lower case, accents dropped, every other character
    /// outside a-z and 0-9 a single hyphen, cut to <see cref="Project.KeyMaxLength"/>.
    /// </summary>
    /// <returns>Empty when fewer than 2 characters are left, as for a name in Cyrillic or Han.</returns>
    public static string FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        // Rebuilt from runes so an unpaired surrogate becomes U+FFFD: Normalize throws on one.
        var text = string.Concat(name.EnumerateRunes().Select(rune => rune.ToString())).ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var key = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            {
                key.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && key.Length > 0 && key[^1] != '-')
            {
                key.Append('-');
            }
        }

        var slug = key.ToString();
        slug = (slug.Length > Project.KeyMaxLength ? slug[..Project.KeyMaxLength] : slug).TrimEnd('-');
        return slug.Length < 2 ? string.Empty : slug;
    }
}
