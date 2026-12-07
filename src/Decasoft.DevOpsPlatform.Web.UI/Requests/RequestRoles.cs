using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// The roles of the request pages and their nav entries: an attribute needs a constant, so these repeat the authorization
/// table's DraftRequest and ApproveRequest rows, and RequestRolesTests (architecture) fails when they differ.
/// </summary>
public static class RequestRoles
{
    public const string Drafting = AppRoles.Requester + "," + AppRoles.Approver + "," + AppRoles.BackupApprover + "," + AppRoles.Admin;

    public const string Deciding = AppRoles.Approver + "," + AppRoles.BackupApprover + "," + AppRoles.Admin;
}
