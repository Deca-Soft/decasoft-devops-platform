namespace Decasoft.DevOpsPlatform.Tools.LocalOidc;

internal sealed record TestUser(string Key, string ObjectId, string Name, string UserName, IReadOnlyList<string> Roles);

// Role values must match src/Decasoft.DevOpsPlatform.Application/Security/AppRoles.cs; the oids are fixed so each user keeps one platform row.
internal static class TestUsers
{
    public static IReadOnlyList<TestUser> All { get; } =
    [
        new("admin", "10000000-0000-0000-0000-000000000001", "Local Admin", "admin@local-oidc.invalid", ["Admin"]),
        new("approver", "10000000-0000-0000-0000-000000000002", "Local Approver", "approver@local-oidc.invalid", ["Approver"]),
        new("requester", "10000000-0000-0000-0000-000000000003", "Local Requester", "requester@local-oidc.invalid", ["Requester"]),
        new("viewer", "10000000-0000-0000-0000-000000000004", "Local Viewer", "viewer@local-oidc.invalid", ["Viewer"]),
        new("roleless", "10000000-0000-0000-0000-000000000005", "Local Roleless", "roleless@local-oidc.invalid", []),
        new("backup", "10000000-0000-0000-0000-000000000006", "Local Backup Approver", "backup@local-oidc.invalid", ["BackupApprover"]),
        new("sebs", "10000000-0000-0000-0000-000000000007", "Local All Roles", "sebs@local-oidc.invalid", ["Requester", "Approver", "BackupApprover", "Viewer", "Admin"]),
    ];

    public static TestUser? Find(string? key) =>
        All.FirstOrDefault(user => string.Equals(user.Key, key, StringComparison.Ordinal));
}
