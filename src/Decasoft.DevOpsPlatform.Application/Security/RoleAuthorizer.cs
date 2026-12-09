using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>The roles each action needs: holding any one of them is enough.</summary>
public static class AuthorizationTable
{
    public static FrozenDictionary<AppAction, FrozenSet<string>> Rows { get; } = new Dictionary<AppAction, FrozenSet<string>>
    {
        [AppAction.ReadInventory] = AppRoles.All.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.RequestInventoryScan] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ApproveInventoryRemoval] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ReadProjects] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ManageProjects] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.SearchPeople] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ListAzureScopes] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ReadPreviews] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ReadAnyRequestPreview] = new[] { AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        // The requester-capable roles of docs/23 §4.2.
        [AppAction.DraftRequest] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.RequestPreview] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ApproveRequest] = new[] { AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        // A Viewer passes, and its request scope is empty: a request reads as not found to it, as to a non-member.
        [AppAction.ReadRequests] = AppRoles.All.ToFrozenSet(StringComparer.Ordinal),

        // The requester-capable roles and those that read any request's previews; the service still asks which one applies.
        [AppAction.DownloadRequestScripts] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        // Whoever may download the request's scripts (DOP-190); the service asks which of the two it is, as for the download.
        [AppAction.MarkRequestRun] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        // The chat roles of docs/23 §4.2: a Viewer may not chat. Ownership is the repository's filter, never a role.
        [AppAction.ReadOwnConversations] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.Chat] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ListOwnProjects] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ListBlueprints] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ListInventoryResources] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        [AppAction.ReadPlatformSettings] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ChangePlatformSettings] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ProposeDraft] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        [AppAction.ReadOwnDraft] = new[] { AppRoles.Requester, AppRoles.Approver, AppRoles.BackupApprover, AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),

        // Only an Admin presses Run (DOP-170); the service also asks that they approved the version.
        [AppAction.RunRequest] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
    }.ToFrozenDictionary();

    /// <summary>Every other action is a write, so a new action left off this list gets the Entra check (fails closed).</summary>
    public static FrozenSet<AppAction> Reads { get; } =
        new[]
        {
            AppAction.ReadInventory, AppAction.ReadProjects, AppAction.SearchPeople, AppAction.ListAzureScopes, AppAction.ReadPreviews, AppAction.ReadAnyRequestPreview,
            AppAction.ReadRequests, AppAction.ReadOwnConversations, AppAction.ListOwnProjects, AppAction.ListBlueprints, AppAction.ListInventoryResources, AppAction.ReadPlatformSettings,
            AppAction.ReadOwnDraft,
        }.ToFrozenSet();

    public static bool IsWrite(AppAction action) => !Reads.Contains(action);
}

public sealed class RoleAuthorizer : IAuthorizer
{
    private readonly ICurrentUser _user;
    private readonly IReadOnlyDictionary<AppAction, FrozenSet<string>> _rows;

    public RoleAuthorizer(ICurrentUser user)
        : this(user, AuthorizationTable.Rows)
    {
    }

    internal RoleAuthorizer(ICurrentUser user, IReadOnlyDictionary<AppAction, FrozenSet<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(rows);
        _user = user;
        _rows = rows;
    }

    public bool IsAllowed(AppAction action) =>
        _rows.TryGetValue(action, out var roles) && _user.Roles.Any(roles.Contains);

    public void Demand(AppAction action)
    {
        if (!IsAllowed(action))
        {
            throw Forbidden();
        }

        if (AuthorizationTable.IsWrite(action))
        {
            throw new InvalidOperationException($"{action} is a write action: demand it through IActionGuard.DemandAsync, which checks the account in Entra ID.");
        }
    }

    internal static DomainException Forbidden() =>
        new(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "The current user's roles do not allow this action.");
}
