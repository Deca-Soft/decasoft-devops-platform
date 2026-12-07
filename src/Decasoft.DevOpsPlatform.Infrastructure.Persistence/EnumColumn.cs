namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

internal static class EnumColumn
{
    // EF reads a name it doesn't know as 0, and the default collation would accept "draft" for "Draft".
    public static string IsOneOf<TEnum>(string column)
        where TEnum : struct, Enum =>
        $"[{column}] COLLATE {Collations.Binary} IN ({string.Join(", ", Enum.GetNames<TEnum>().Select(name => $"N'{name}'"))})";
}
