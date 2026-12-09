using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>Where an action's entry point is drawn.</summary>
internal enum EntryOn
{
    /// <summary>A page of its own, at <see cref="EntryPoint.Path"/>.</summary>
    Page,

    /// <summary>The page of another person's request, submitted and not yet decided.</summary>
    OthersRequest,

    /// <summary>The page of the person's own request, checked once it is approved, with the <see cref="OwnApprovedRequest"/> entries.</summary>
    OwnRequest,

    /// <summary>The page of the person's own approved request.</summary>
    OwnApprovedRequest,
}

/// <param name="TestId">What the person is offered: a link, a button or the content the action reads.</param>
/// <param name="Path">The page, for <see cref="EntryOn.Page"/>; a request's entry is on that request's page.</param>
/// <param name="DirectPath">
/// The action's own address, which a refused person opens directly; <c>{request}</c> is the request's ID. Null when the action
/// has no address of its own: its entry is a button or a part of a page that another action opens, or, for Download, an
/// address that refuses every role alike (see <see cref="RoleMatrix.EntryPoints"/>).
/// </param>
/// <param name="EntryOnly">Checked for the entry point and the direct address only: finishing it needs the inventory reader, which these tests refuse, or a step-up verification.</param>
internal sealed record EntryPoint(EntryOn On, string TestId, string? Path = null, string? DirectPath = null, bool EntryOnly = false);

/// <summary>
/// The role matrix's one hand-written list: each action of <see cref="AuthorizationTable.Rows"/> and where a person is offered
/// it, or why nothing in the UI offers it. Who should be offered what is never written here: it comes from the table, the
/// roles of the provider's users and <see cref="VisibilityTable.RequestRows"/> at run time.
/// </summary>
internal static class RoleMatrix
{
    public static IReadOnlyDictionary<AppAction, EntryPoint> EntryPoints { get; } = new Dictionary<AppAction, EntryPoint>
    {
        [AppAction.ReadInventory] = new(EntryOn.Page, TestIds.InventoryTitle, "/inventory", DirectPath: "/inventory", EntryOnly: true),
        [AppAction.RequestInventoryScan] = new(EntryOn.Page, TestIds.InventoryScanNow, "/inventory", EntryOnly: true),
        [AppAction.ReadProjects] = new(EntryOn.Page, TestIds.ProjectsTitle, "/projects", DirectPath: "/projects"),
        [AppAction.ManageProjects] = new(EntryOn.Page, TestIds.ProjectsNew, "/projects"),
        [AppAction.SearchPeople] = new(EntryOn.Page, TestIds.ProjectAddMember, "/projects"),
        [AppAction.ListAzureScopes] = new(EntryOn.Page, TestIds.ProjectAddEnvironment, "/projects"),
        [AppAction.DraftRequest] = new(EntryOn.Page, TestIds.MyRequestsNew, "/requests", DirectPath: "/requests/new"),
        [AppAction.RequestPreview] = new(EntryOn.Page, TestIds.NewRequestCreate, "/requests/new"),
        [AppAction.ReadRequests] = new(EntryOn.OthersRequest, TestIds.RequestHeader, DirectPath: "/requests/{request}"),
        [AppAction.ReadAnyRequestPreview] = new(EntryOn.OthersRequest, TestIds.RequestChanges),
        [AppAction.ApproveRequest] = new(EntryOn.OthersRequest, TestIds.RequestApprove, DirectPath: "/approvals"),
        [AppAction.ReadPreviews] = new(EntryOn.OwnRequest, TestIds.RequestChanges),
        // No direct address: the download needs a one-time token the page hands only to a person it offers Download, so a
        // made-up token is refused for every role and tells none apart. RequestScriptsEndpointTests covers the endpoint's refusals.
        [AppAction.DownloadRequestScripts] = new(EntryOn.OwnApprovedRequest, TestIds.RequestDownload),
        // No direct address: it is a command on the request's page. Checked after Download, which needs the request still approved.
        [AppAction.MarkRequestRun] = new(EntryOn.OwnApprovedRequest, TestIds.RequestMarkRun),
        [AppAction.ReadPlatformSettings] = new(EntryOn.Page, TestIds.SettingsExecution, "/settings", DirectPath: "/settings", EntryOnly: true),
        // Entry only: a change sends the Admin to the provider for a step-up verification, which RequestFlowTests (E2E) follows.
        [AppAction.ChangePlatformSettings] = new(EntryOn.Page, TestIds.SettingsExecutionToggle, "/settings", EntryOnly: true),
    };

    /// <summary>Actions nothing in the UI offers, each with the reason.</summary>
    public static IReadOnlyDictionary<AppAction, string> NoEntryPoint { get; } = new Dictionary<AppAction, string>
    {
        [AppAction.ApproveInventoryRemoval] = "Approve removal shows only on a refused removal of a finished scan, and a scan needs the inventory reader, which these tests refuse.",
        [AppAction.ReadOwnConversations] = "Only the New request page's chat column shows a conversation, and the matrix's host serves no Internal Agent API, so the chat is never offered there; AgentChatOfferTests checks who is offered it and ServiceRoleCheckTests the role checks.",
        [AppAction.Chat] = "Only the New request page's chat column sends a message or stops an answer, and the matrix's host never offers the chat (see ReadOwnConversations).",
        [AppAction.ListOwnProjects] = "Only the internal tool-call API runs it, for the agent's projects_list_mine_v1; no page does.",
        [AppAction.ListBlueprints] = "Only the internal tool-call API runs it, for the agent's blueprints_list_v1; no page does.",
        [AppAction.ListInventoryResources] = "Only the internal tool-call API runs it, for the agent's inventory tools; no page does.",
        [AppAction.ProposeDraft] = "Only the internal tool-call API runs it, for the agent's drafts_propose_* tools; no page does.",
        [AppAction.ReadOwnDraft] = "The agent's drafts_get_v1 runs it, and on the New request page the chat column's draft panel, which the matrix's host never shows (see ReadOwnConversations); ServiceRoleCheckTests checks its role check.",
        [AppAction.RunRequest] = "Run shows only while platform execution is on, and the matrix runs with it off; the unit, component and SQL tests of DOP-170 check who is offered it.",
    };

    /// <summary>The table's answer for a person holding <paramref name="roles"/>.</summary>
    public static bool Allows(AppAction action, IReadOnlyList<string> roles) =>
        AuthorizationTable.Rows.TryGetValue(action, out var allowed) && roles.Any(allowed.Contains);

    /// <summary>Whether any of <paramref name="roles"/> has a request scope; a member-scoped role is a member of the matrix's project.</summary>
    public static bool SeesRequests(IReadOnlyList<string> roles) => roles.Any(VisibilityTable.RequestRows.ContainsKey);

    /// <summary>The person is offered the action: the table allows it and, on a request's page, the person can see the request.</summary>
    public static bool Offered(AppAction action, EntryPoint entry, IReadOnlyList<string> roles) =>
        Allows(action, roles) && (entry.On == EntryOn.Page || SeesRequests(roles));
}
