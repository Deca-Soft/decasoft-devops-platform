namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

internal static class Collations
{
    /// <summary>Code-point comparison for the normalized key columns, so SQL matches exactly what C# matches.</summary>
    public const string Binary = "Latin1_General_100_BIN2";
}
