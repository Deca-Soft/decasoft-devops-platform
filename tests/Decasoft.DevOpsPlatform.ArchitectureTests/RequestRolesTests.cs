using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Web.UI.Requests;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// The request pages' [Authorize(Roles)] lists are constants, so they can't be read from the authorization table; a page that
/// let in a role its service refuses would show a broken page, and one that kept out a role the service allows would hide one.
/// </summary>
[TestClass]
public sealed class RequestRolesTests
{
    [TestMethod]
    [DataRow(RequestRoles.Drafting, AppAction.DraftRequest)]
    [DataRow(RequestRoles.Drafting, AppAction.RequestPreview)]
    [DataRow(RequestRoles.Deciding, AppAction.ApproveRequest)]
    [DataRow(RequestRoles.Reading, AppAction.ReadRequests)]
    public void EachPageRoleListIsExactlyItsActionsRow(string roles, AppAction action) =>
        CollectionAssert.AreEquivalent(AuthorizationTable.Rows[action].ToArray(), roles.Split(','));

    [TestMethod]
    public void TheScopedRoleListIsExactlyTheRolesWhoseRequestScopeSeesRequests() =>
        CollectionAssert.AreEquivalent(VisibilityTable.RequestRows.Keys.ToArray(), RequestRoles.Scoped.Split(','));
}
