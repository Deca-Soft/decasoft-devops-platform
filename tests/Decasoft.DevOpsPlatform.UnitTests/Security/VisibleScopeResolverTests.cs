using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

[TestClass]
public sealed class VisibleScopeResolverTests
{
    [TestMethod]
    [DataRow(AppRoles.Admin, InventoryScopeKind.All)]
    [DataRow(AppRoles.Approver, InventoryScopeKind.Mapped)]
    [DataRow(AppRoles.BackupApprover, InventoryScopeKind.Mapped)]
    [DataRow(AppRoles.Requester, InventoryScopeKind.Member)]
    [DataRow(AppRoles.Viewer, InventoryScopeKind.Member)]
    public void EachRoleSeesItsRowOfTheTable(string role, InventoryScopeKind expected)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(role)).Resolve();

        Assert.AreEqual(expected, scope.Kind);
    }

    [TestMethod]
    public void AMemberScopeIsTheSignedInPersonsOwn()
    {
        var user = new FakeCurrentUser(AppRoles.Requester);

        var scope = new VisibleScopeResolver(user).Resolve();

        Assert.AreEqual(user.ObjectId, scope.MemberObjectId);
    }

    [TestMethod]
    [DataRow(new[] { AppRoles.Viewer, AppRoles.Approver }, InventoryScopeKind.Mapped)]
    [DataRow(new[] { AppRoles.Approver, AppRoles.Requester }, InventoryScopeKind.Mapped)]
    [DataRow(new[] { AppRoles.Requester, AppRoles.Admin, AppRoles.Viewer }, InventoryScopeKind.All)]
    [DataRow(new[] { AppRoles.Requester, AppRoles.Viewer }, InventoryScopeKind.Member)]
    public void SeveralRolesSeeTheUnionOfTheirScopes(string[] roles, InventoryScopeKind expected)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(roles)).Resolve();

        Assert.AreEqual(expected, scope.Kind);
    }

    [TestMethod]
    [DataRow(new string[0])]
    [DataRow(new[] { "admin" })]
    [DataRow(new[] { "Auditor" })]
    public void ARoleOutsideTheTableSeesNothing(string[] roles)
    {
        var scope = new VisibleScopeResolver(new FakeCurrentUser(roles)).Resolve();

        Assert.AreEqual(InventoryScope.None, scope);
    }

    [TestMethod]
    public void EveryAppRoleHasARowSoNoneIsLeftSeeingNothingByMistake() =>
        CollectionAssert.AreEquivalent(AppRoles.All.ToArray(), VisibilityTable.Rows.Keys.ToArray());

    [TestMethod]
    public void TwoPeoplesMemberScopesAreNeverJoined() =>
        Assert.ThrowsExactly<ArgumentException>(() => InventoryScope.Member(Guid.NewGuid()).Union(InventoryScope.Member(Guid.NewGuid())));
}
