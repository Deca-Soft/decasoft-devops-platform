using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class EnvironmentScopeChoicesTests
{
    private static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnAdminGetsTheSubscriptionsAndGroupsTheDirectoryLists()
    {
        var directory = new ScriptedScopes(new AzureScopeList(
            [new AzureSubscription(Development, "Decasoft Development")],
            [new AzureResourceGroup(Development, "rg-app-dev")],
            MoreThanListed: true));

        var scopes = await Choices(directory, AppRoles.Admin).ListAsync(TestContext.CancellationToken);

        Assert.AreEqual(new SubscriptionDto(Development, "Decasoft Development"), Assert.ContainsSingle(scopes.Subscriptions));
        Assert.AreEqual(new ResourceGroupDto(Development, "rg-app-dev"), Assert.ContainsSingle(scopes.ResourceGroups));
        Assert.IsTrue(scopes.MoreThanListed);
        Assert.AreEqual(1, directory.Reads);
    }

    [TestMethod]
    public async Task NoMoreThanTheCapsAreReturnedWhateverThePortAnswersAndTheCutIsSaid()
    {
        var directory = new ScriptedScopes(new AzureScopeList(
            [.. Enumerable.Range(0, IAzureScopeDirectory.MaxSubscriptions + 1).Select(i => new AzureSubscription(Guid.NewGuid(), $"sub-{i:D3}"))],
            [.. Enumerable.Range(0, IAzureScopeDirectory.MaxResourceGroups + 1).Select(i => new AzureResourceGroup(Development, $"rg-{i:D4}"))],
            MoreThanListed: false));

        var scopes = await Choices(directory, AppRoles.Admin).ListAsync(TestContext.CancellationToken);

        Assert.HasCount(IAzureScopeDirectory.MaxSubscriptions, scopes.Subscriptions);
        Assert.HasCount(IAzureScopeDirectory.MaxResourceGroups, scopes.ResourceGroups);
        Assert.IsTrue(scopes.MoreThanListed);
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.Viewer)]
    public async Task AnyoneButAnAdminIsRefusedBeforeAzureIsAsked(string role)
    {
        var directory = new ScriptedScopes(new AzureScopeList([], [], MoreThanListed: false));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => Choices(directory, role).ListAsync(TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.AreEqual(0, directory.Reads);
    }

    [TestMethod]
    public async Task TheListsAreTheirOwnActionNotReadingProjects()
    {
        var directory = new ScriptedScopes(new AzureScopeList([], [], MoreThanListed: false));
        var admin = new FakeCurrentUser(AppRoles.Admin);
        var onlyReadProjects = new Dictionary<AppAction, FrozenSet<string>> { [AppAction.ReadProjects] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal) };
        var onlyListAzureScopes = new Dictionary<AppAction, FrozenSet<string>> { [AppAction.ListAzureScopes] = new[] { AppRoles.Admin }.ToFrozenSet(StringComparer.Ordinal) };

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => new EnvironmentScopeChoices(directory, new RoleAuthorizer(admin, onlyReadProjects)).ListAsync(TestContext.CancellationToken));
        await new EnvironmentScopeChoices(directory, new RoleAuthorizer(admin, onlyListAzureScopes)).ListAsync(TestContext.CancellationToken);

        Assert.AreEqual(AuthErrorCodes.Forbidden, refused.Code);
        Assert.AreEqual(1, directory.Reads, "Read once, under ListAzureScopes.");
    }

    [TestMethod]
    public async Task AFailedReadReachesThePage()
    {
        var directory = new ScriptedScopes(new AzureScopeList([], [], MoreThanListed: false)) { Failure = new InvalidOperationException("Resource Graph is down.") };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Choices(directory, AppRoles.Admin).ListAsync(TestContext.CancellationToken));
    }

    private static EnvironmentScopeChoices Choices(ScriptedScopes directory, string role) =>
        new(directory, new RoleAuthorizer(new FakeCurrentUser(role)));

    private sealed class ScriptedScopes(AzureScopeList scopes) : IAzureScopeDirectory
    {
        public int Reads { get; private set; }

        public Exception? Failure { get; init; }

        public Task<AzureScopeList> ListAsync(CancellationToken cancellationToken)
        {
            Reads++;
            return Failure is { } failure ? Task.FromException<AzureScopeList>(failure) : Task.FromResult(scopes);
        }
    }
}
