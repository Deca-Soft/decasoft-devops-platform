using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>The roles of the request pages and their nav entries, as the authorization table grants DraftRequest and ApproveRequest.</summary>
public static class RequestRoles
{
    public const string Drafting = AppRoles.Requester + "," + AppRoles.Approver + "," + AppRoles.BackupApprover + "," + AppRoles.Admin;

    public const string Deciding = AppRoles.Approver + "," + AppRoles.BackupApprover + "," + AppRoles.Admin;
}
