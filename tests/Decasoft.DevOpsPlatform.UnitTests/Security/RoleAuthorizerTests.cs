using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

[TestClass]
public sealed class RoleAuthorizerTests
{
    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    [DataRow(AppRoles.Admin)]
    public void EveryAppRoleMayReadTheInventory(string role)
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(role));

        Assert.IsTrue(authorizer.IsAllowed(AppAction.ReadInventory));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public void OnlyAnAdminMayRequestAScan(string role)
    {
        Assert.IsFalse(new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.RequestInventoryScan));
        Assert.IsTrue(new RoleAuthorizer(new FakeCurrentUser(role, AppRoles.Admin)).IsAllowed(AppAction.RequestInventoryScan));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public void OnlyAnAdminMaySearchPeople(string role)
    {
        Assert.IsFalse(new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.SearchPeople));
        Assert.ThrowsExactly<DomainException>(() => new RoleAuthorizer(new FakeCurrentUser(role)).Demand(AppAction.SearchPeople));
        Assert.IsTrue(new RoleAuthorizer(new FakeCurrentUser(role, AppRoles.Admin)).IsAllowed(AppAction.SearchPeople));
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public void OnlyAnAdminMayReadOrChangeThePlatformSettingsAndOnlyTheChangeGoesThroughTheEntraCheck(string role)
    {
        var allowed = $"{new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.ReadPlatformSettings)}|{new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.ChangePlatformSettings)}";
        var admin = $"{new RoleAuthorizer(new FakeCurrentUser(role, AppRoles.Admin)).IsAllowed(AppAction.ReadPlatformSettings)}|{new RoleAuthorizer(new FakeCurrentUser(role, AppRoles.Admin)).IsAllowed(AppAction.ChangePlatformSettings)}";

        Assert.AreEqual("False|False", allowed);
        Assert.AreEqual("True|True", admin);
        Assert.AreEqual("False|True", $"{AuthorizationTable.IsWrite(AppAction.ReadPlatformSettings)}|{AuthorizationTable.IsWrite(AppAction.ChangePlatformSettings)}");
    }

    // A read: demanded through the authorizer alone, so typing in the search box never runs the Entra check.
    [TestMethod]
    public void SearchingPeopleIsAReadAnAdminDemandsWithoutTheGuard()
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Admin));

        authorizer.Demand(AppAction.SearchPeople);

        Assert.IsFalse(AuthorizationTable.IsWrite(AppAction.SearchPeople));
        Assert.IsTrue(AuthorizationTable.IsWrite(AppAction.ManageProjects), "Adding the member stays a write.");
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public void OnlyAnAdminMayListAzureScopes(string role)
    {
        Assert.IsFalse(new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.ListAzureScopes));
        Assert.ThrowsExactly<DomainException>(() => new RoleAuthorizer(new FakeCurrentUser(role)).Demand(AppAction.ListAzureScopes));
        Assert.IsTrue(new RoleAuthorizer(new FakeCurrentUser(role, AppRoles.Admin)).IsAllowed(AppAction.ListAzureScopes));
    }

    // A read: opening Add or Edit environment never runs the Entra check.
    [TestMethod]
    public void ListingAzureScopesIsAReadAnAdminDemandsWithoutTheGuard()
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Admin));

        authorizer.Demand(AppAction.ListAzureScopes);

        Assert.IsFalse(AuthorizationTable.IsWrite(AppAction.ListAzureScopes));
    }

    [TestMethod]
    [DataRow(AppAction.ReadInventory)]
    [DataRow(AppAction.RequestInventoryScan)]
    [DataRow(AppAction.ApproveInventoryRemoval)]
    [DataRow(AppAction.SearchPeople)]
    [DataRow(AppAction.ListAzureScopes)]
    public void AUserWithoutAnAppRoleIsDenied(AppAction action)
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser("Guest", "admin", "ADMIN"));

        Assert.IsFalse(authorizer.IsAllowed(action));
    }

    [TestMethod]
    public void AnActionWithNoRowIsDeniedEvenToAnAdmin()
    {
        var admin = new FakeCurrentUser(AppRoles.Admin);
        var withoutScanRow = new Dictionary<AppAction, FrozenSet<string>>
        {
            [AppAction.ReadInventory] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal),
        };

        Assert.IsFalse(new RoleAuthorizer(admin, withoutScanRow).IsAllowed(AppAction.RequestInventoryScan));
        Assert.IsFalse(new RoleAuthorizer(admin).IsAllowed((AppAction)999));
        Assert.IsFalse(new RoleAuthorizer(admin).IsAllowed(default));
    }

    // Deny by default makes a forgotten row fail closed; this makes it fail here instead of in front of a user.
    [TestMethod]
    public void EveryActionHasARowThatNamesAtLeastOneAppRole()
    {
        foreach (var action in Enum.GetValues<AppAction>())
        {
            Assert.IsTrue(AuthorizationTable.Rows.TryGetValue(action, out var roles), $"{action} has no row.");
            Assert.IsNotEmpty(roles, $"{action} has an empty row.");
            Assert.IsTrue(roles.All(AppRoles.All.Contains), $"{action} names a role that is not an app role.");
        }
    }

    // The table's indexer initialisers let a later row with the same value silently replace an earlier one.
    [TestMethod]
    public void EveryActionHasItsOwnValue()
    {
        var values = Enum.GetValues<AppAction>().Select(action => (int)action).ToList();

        Assert.HasCount(values.Count, values.Distinct());
    }

    [TestMethod]
    public void OnlyAnAdminMayRunARequest()
    {
        Assert.IsTrue(AuthorizationTable.Rows[AppAction.RunRequest].SetEquals([AppRoles.Admin]));
    }

    // A write demanded here would skip the Entra check; failing loudly makes the service use IActionGuard.
    [TestMethod]
    public void AnAllowedWriteDemandedWithoutTheGuardThrows()
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Admin));

        Assert.ThrowsExactly<InvalidOperationException>(() => authorizer.Demand(AppAction.RequestInventoryScan));
    }

    [TestMethod]
    public void AnActionNotListedAsAReadIsAWrite()
    {
        Assert.IsFalse(AuthorizationTable.IsWrite(AppAction.ReadInventory));
        Assert.IsTrue(AuthorizationTable.IsWrite(AppAction.RequestInventoryScan));
        Assert.IsTrue(AuthorizationTable.IsWrite((AppAction)999));
    }

    [TestMethod]
    public void ADeniedDemandThrowsForbiddenWithAStableCode()
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(AppRoles.Viewer));

        var error = Assert.ThrowsExactly<DomainException>(() => authorizer.Demand(AppAction.RequestInventoryScan));

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
    }

    [TestMethod]
    [DataRow(AppRoles.Requester, true, false)]
    [DataRow(AppRoles.Approver, true, true)]
    [DataRow(AppRoles.BackupApprover, true, true)]
    [DataRow(AppRoles.Admin, true, true)]
    [DataRow(AppRoles.Viewer, false, false)]
    public void EachRoleDraftsAndDecidesOnRequestsByTheTable(string role, bool drafts, bool decides)
    {
        var authorizer = new RoleAuthorizer(new FakeCurrentUser(role));

        Assert.AreEqual(
            $"{drafts}|{decides}|True",
            $"{authorizer.IsAllowed(AppAction.DraftRequest)}|{authorizer.IsAllowed(AppAction.ApproveRequest)}|{authorizer.IsAllowed(AppAction.ReadRequests)}");
    }

    // Viewer reads requests too, so reading them is asked of every drafting role rather than kept in the all-or-none set.
    private static readonly AppAction[] FinishingARequest = [AppAction.DraftRequest, AppAction.RequestPreview, AppAction.ReadPreviews];

    public static IEnumerable<object[]> EveryAppRole => AppRoles.All.Select(role => new object[] { role });

    [TestMethod]
    [DynamicData(nameof(EveryAppRole))]
    public void ARoleMayEitherTakeEveryStepToFinishARequestOrNone(string role)
    {
        var allowed = FinishingARequest.Where(action => AuthorizationTable.Rows[action].Contains(role)).ToList();

        Assert.IsTrue(
            allowed.Count == 0 || allowed.Count == FinishingARequest.Length,
            $"{role} may {string.Join(", ", allowed)} but not {string.Join(", ", FinishingARequest.Except(allowed))}: it could start a request it can't finish.");
        Assert.IsTrue(allowed.Count == 0 || AuthorizationTable.Rows[AppAction.ReadRequests].Contains(role), $"{role} drafts requests it can't read.");
    }

    // DOP-190: whoever may download a request's scripts may mark it as run; the service still asks which of them applies.
    [TestMethod]
    [DataRow(AppRoles.Requester, true)]
    [DataRow(AppRoles.Approver, true)]
    [DataRow(AppRoles.BackupApprover, true)]
    [DataRow(AppRoles.Admin, true)]
    [DataRow(AppRoles.Viewer, false)]
    public void MarkingARequestAsRunIsAWriteForTheRolesThatDownloadItsScripts(string role, bool allowed)
    {
        Assert.AreEqual(allowed, new RoleAuthorizer(new FakeCurrentUser(role)).IsAllowed(AppAction.MarkRequestRun));
        Assert.IsTrue(AuthorizationTable.Rows[AppAction.MarkRequestRun].SetEquals(AuthorizationTable.Rows[AppAction.DownloadRequestScripts]));
        Assert.IsTrue(AuthorizationTable.IsWrite(AppAction.MarkRequestRun));
    }

    [TestMethod]
    public void DraftingAndDecidingAreWritesAndReadingRequestsIsARead()
    {
        Assert.IsTrue(AuthorizationTable.IsWrite(AppAction.DraftRequest));
        Assert.IsTrue(AuthorizationTable.IsWrite(AppAction.ApproveRequest));
        Assert.IsFalse(AuthorizationTable.IsWrite(AppAction.ReadRequests));
    }
}

internal sealed class FakeCurrentUser(params string[] roles) : ICurrentUser
{
    public int UserId => 1;

    public Guid ObjectId { get; } = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public IReadOnlyList<string> Roles => roles;
}
