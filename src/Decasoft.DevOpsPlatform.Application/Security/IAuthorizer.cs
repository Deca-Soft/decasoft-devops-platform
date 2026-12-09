namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>What a service may be asked to do on behalf of the current user; each one needs a row in the authorizer's table.</summary>
public enum AppAction
{
    ReadInventory = 1,
    RequestInventoryScan = 2,
    ApproveInventoryRemoval = 3,
    ReadProjects = 4,
    ManageProjects = 5,
    SearchPeople = 6,
    ListAzureScopes = 7,
    RequestPreview = 8,
    ReadPreviews = 9,

    /// <summary>Read the previews of a request the user didn't make.</summary>
    ReadAnyRequestPreview = 10,

    /// <summary>Create a change request, add its versions, submit it or cancel it.</summary>
    DraftRequest = 11,

    /// <summary>Approve or reject a change request.</summary>
    ApproveRequest = 12,

    ReadRequests = 13,

    /// <summary>Download an approved request's scripts: written to the audit ledger before a byte leaves.</summary>
    DownloadRequestScripts = 14,

    /// <summary>Read one's own agent conversations; no action reads another person's, approvers and Admin included (docs/23 D10).</summary>
    ReadOwnConversations = 15,

    /// <summary>Record that an approved request's version was run by hand.</summary>
    MarkRequestRun = 16,

    /// <summary>Send a message to the agent, or stop its answer, in one's own conversation.</summary>
    Chat = 17,

    /// <summary>The agent's <c>projects_list_mine_v1</c>: the projects the person sees, with their environments.</summary>
    ListOwnProjects = 18,

    /// <summary>The agent's <c>blueprints_list_v1</c>: the blueprints a requester may draft.</summary>
    ListBlueprints = 19,

    /// <summary>The agent's inventory tools: list, get, resolve names of and compare the resources the person sees.</summary>
    ListInventoryResources = 20,

    ReadPlatformSettings = 21,

    /// <summary>Change a platform setting, with a reason the audit ledger keeps (docs/10 "Rules for settings").</summary>
    ChangePlatformSettings = 22,

    /// <summary>Run an approved request by the platform (DOP-170): an Admin who approved its version, with a step-up verification.</summary>
    RunRequest = 23,

    /// <summary>The agent's <c>drafts_propose_*</c>: a new version of the conversation's own draft, never a request.</summary>
    ProposeDraft = 24,

    /// <summary>The agent's <c>drafts_get_v1</c>: the conversation's own draft.</summary>
    ReadOwnDraft = 25,
}

/// <summary>Decides for the operation's current user. Deny by default: an action with no row, or a user with no listed role, is refused.</summary>
public interface IAuthorizer
{
    bool IsAllowed(AppAction action);

    /// <exception cref="Domain.Common.DomainException">Kind Forbidden, code <see cref="AuthErrorCodes.Forbidden"/>, when not allowed.</exception>
    /// <exception cref="InvalidOperationException">An allowed write action: those go through <see cref="IActionGuard.DemandAsync"/>.</exception>
    void Demand(AppAction action);
}

/// <summary>
/// Demands a write action: the token's roles first, then Entra ID is asked whether the account still exists, is enabled and
/// holds a role the action needs. Reads never reach Entra ID. Enforced: <see cref="IAuthorizer.Demand"/> throws for an allowed
/// write, and WriteActionGuardTests checks the Application sources for writes named as AppAction literals.
/// </summary>
public interface IActionGuard
{
    /// <summary>Call it first, before anything the method reads or writes: a refusal saves the user's revocation.</summary>
    /// <returns>
    /// The roles the command may act on: the token's roles that Entra ID still assigns; the token's alone for a read, or when
    /// the check is off in Development. A scope resolved from them doesn't outlive a role Entra ID removed.
    /// </returns>
    /// <exception cref="Domain.Common.DomainException">
    /// <see cref="AuthErrorCodes.Forbidden"/> when the token's roles don't allow it; <see cref="AuthErrorCodes.AccountRevoked"/>
    /// (Forbidden, every session of the user being ended) when Entra ID no longer does; <see cref="AuthErrorCodes.AccountUnverified"/>
    /// (Conflict) when Entra ID couldn't be asked or its answer can't be trusted.
    /// </exception>
    Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken);

    /// <summary>
    /// As <see cref="DemandAsync(AppAction, CancellationToken)"/>, after the roles and before Entra ID is asked: the session must carry
    /// a step-up verification for this action and <paramref name="stepUp"/>, under five minutes old and with a second factor
    /// (docs/12 "Sign-in and step-up verification").
    /// </summary>
    /// <exception cref="Domain.Common.DomainException">
    /// As the other overload; also Forbidden with <see cref="AuthErrorCodes.StepUpRequired"/>, <see cref="AuthErrorCodes.StepUpExpired"/>
    /// or <see cref="AuthErrorCodes.StepUpWithoutMfa"/>.
    /// </exception>
    // Throws by default, so a guard that can't check a verification refuses instead of skipping it.
    Task<IReadOnlyList<string>> DemandAsync(AppAction action, StepUpSubject stepUp, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This guard can't check a step-up verification.");
}
