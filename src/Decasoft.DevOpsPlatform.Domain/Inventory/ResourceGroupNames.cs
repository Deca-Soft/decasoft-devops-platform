namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>
/// The one rule for "the same resource group": ASCII a-z fold to A-Z, every other character is compared by code point as
/// it is. SQL computes the same key (TRANSLATE under a binary collation), so SQL and C# can never disagree; full Unicode
/// upper-casing differs between them (SQL turns "ı" into "I", .NET leaves it). A group whose name differs from another
/// only in a non-ASCII letter's case is then a different group: at worst it reads as unmapped, never as someone else's.
/// </summary>
public static class ResourceGroupNames
{
    public static StringComparer Comparer { get; } = new KeyComparer();

    public static string KeyOf(string resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(resourceGroup);
        return string.Create(resourceGroup.Length, resourceGroup, static (key, name) =>
        {
            for (var i = 0; i < name.Length; i++)
            {
                key[i] = name[i] is >= 'a' and <= 'z' ? (char)(name[i] - ('a' - 'A')) : name[i];
            }
        });
    }

    public static bool Same(string? x, string? y) => Comparer.Equals(x, y);

    private sealed class KeyComparer : StringComparer
    {
        public override int Compare(string? x, string? y) =>
            x is null || y is null ? Comparer<string?>.Default.Compare(x, y) : string.CompareOrdinal(KeyOf(x), KeyOf(y));

        public override bool Equals(string? x, string? y) =>
            x is null || y is null ? x is null && y is null : string.Equals(KeyOf(x), KeyOf(y), StringComparison.Ordinal);

        public override int GetHashCode(string obj) => KeyOf(obj).GetHashCode(StringComparison.Ordinal);
    }
}
