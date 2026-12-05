namespace Decasoft.DevOpsPlatform.Application.Security;

// The values of the Entra app roles on the app registration; role claims compare case-sensitively.
public static class AppRoles
{
    public const string Requester = "Requester";
    public const string Approver = "Approver";
    public const string BackupApprover = "BackupApprover";
    public const string Viewer = "Viewer";
    public const string Admin = "Admin";

    public static IReadOnlyList<string> All { get; } = [Requester, Approver, BackupApprover, Viewer, Admin];
}
