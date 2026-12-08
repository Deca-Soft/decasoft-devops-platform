using System.Collections;
using System.Reflection;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

internal sealed record LocalOidcUser(string Key, Guid ObjectId, string Name, string UserName, IReadOnlyList<string> Roles);

/// <summary>
/// The people of tools/LocalOidc's user picker, read from its own list (internal to the provider, so read by reflection):
/// a user added or a role changed there reaches the people search and the role matrix without an edit here.
/// </summary>
internal static class LocalOidcUsers
{
    public static IReadOnlyList<LocalOidcUser> All { get; } = Read();

    public static LocalOidcUser Get(string key) =>
        All.SingleOrDefault(user => user.Key == key) ?? throw new InvalidOperationException($"tools/LocalOidc has no user '{key}'.");

    /// <summary>The provider's user who holds exactly this one role; null when none does.</summary>
    public static LocalOidcUser? WithOnly(string role) =>
        All.FirstOrDefault(user => user.Roles.Count == 1 && user.Roles[0] == role);

    private static List<LocalOidcUser> Read()
    {
        const string TypeName = "Decasoft.DevOpsPlatform.Tools.LocalOidc.TestUsers";
        var list = typeof(Tools.LocalOidc.Program).Assembly.GetType(TypeName, throwOnError: true)!
            .GetProperty("All", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as IEnumerable
            ?? throw new InvalidOperationException($"{TypeName}.All is no longer a static list.");
        return [.. list.Cast<object>().Select(user => new LocalOidcUser(
            Text(user, "Key"),
            Guid.Parse(Text(user, "ObjectId")),
            Text(user, "Name"),
            Text(user, "UserName"),
            (IReadOnlyList<string>)Value(user, "Roles")))];
    }

    private static string Text(object user, string property) => (string)Value(user, property);

    private static object Value(object user, string property) =>
        user.GetType().GetProperty(property)?.GetValue(user) ?? throw new InvalidOperationException($"A LocalOidc test user has no {property}.");
}
