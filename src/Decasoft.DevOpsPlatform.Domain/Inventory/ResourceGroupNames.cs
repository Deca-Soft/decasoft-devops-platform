namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>
/// The one rule for "the same resource group", as Azure compares names: equal ignoring case and nothing else. The key is
/// stored beside each name and compared with a binary collation, so SQL and C# agree on every name; the database's
/// default collation would also equate full-width letters, "ß" with "ss" and some letters it ignores.
/// </summary>
public static class ResourceGroupNames
{
    public static StringComparer Comparer { get; } = new KeyComparer();

    public static string KeyOf(string resourceGroup)
    {
        ArgumentNullException.ThrowIfNull(resourceGroup);
        return resourceGroup.ToUpperInvariant();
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
