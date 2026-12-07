using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

[TestClass]
public sealed class RequestScopeResolverTests
{
    [TestMethod]
    [DataRow(AppRoles.Admin, RequestScopeKind.All)]
    [DataRow(AppRoles.Approver, RequestScopeKind.All)]
    [DataRow(AppRoles.BackupApprover, RequestScopeKind.All)]
    [DataRow(AppRoles.Requester, RequestScopeKind.Member)]
    [DataRow(AppRoles.Viewer, RequestScopeKind.None)]
    public void EachRoleSeesItsRowOfTheRequestTable(string role, RequestScopeKind expected)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(role)).ResolveRequests();

        Assert.AreEqual(expected, scope.Kind);
    }

    [TestMethod]
    public void ARequestersScopeIsTheSignedInPersonsOwnMemberships()
    {
        var user = new FakeCurrentUser(AppRoles.Requester);

        var scope = new VisibleScopeResolver(user).ResolveRequests();

        Assert.AreEqual(user.ObjectId, scope.MemberObjectId);
    }

    [TestMethod]
    [DataRow(new[] { AppRoles.Viewer, AppRoles.Requester }, RequestScopeKind.Member)]
    [DataRow(new[] { AppRoles.Requester, AppRoles.Approver }, RequestScopeKind.All)]
    [DataRow(new[] { AppRoles.Viewer }, RequestScopeKind.None)]
    public void SeveralRolesSeeTheUnionOfTheirRequestScopes(string[] roles, RequestScopeKind expected)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(roles)).ResolveRequests();

        Assert.AreEqual(expected, scope.Kind);
    }

    [TestMethod]
    [DataRow(new string[0])]
    [DataRow(new[] { "requester" })]
    [DataRow(new[] { "Auditor" })]
    public void ARoleOutsideTheRequestTableSeesNoRequest(string[] roles)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(roles)).ResolveRequests();

        Assert.AreEqual(RequestScope.None, scope);
    }

    [TestMethod]
    public void ACommandsScopeComesFromTheRolesItWasGivenNotFromTheToken()
    {
        var user = new FakeCurrentUser(AppRoles.Admin);

        var scope = new VisibleScopeResolver(user).ResolveRequests([AppRoles.Requester]);

        Assert.AreEqual(RequestScope.Member(user.ObjectId), scope);
    }

    [TestMethod]
    public void EveryAppRoleButTheViewerHasARequestRow() =>
        CollectionAssert.AreEquivalent(AppRoles.All.Where(role => role != AppRoles.Viewer).ToArray(), VisibilityTable.RequestRows.Keys.ToArray());

    [TestMethod]
    public void TwoPeoplesRequestScopesAreNeverJoined() =>
        Assert.ThrowsExactly<ArgumentException>(() => RequestScope.Member(Guid.NewGuid()).Union(RequestScope.Member(Guid.NewGuid())));
}
