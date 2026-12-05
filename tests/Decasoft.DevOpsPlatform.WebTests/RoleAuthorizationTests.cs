using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// Role checks in the services, reached the way a page reaches them: the real callback, Program.cs and the circuit runner.
[TestClass]
public sealed class RoleAuthorizationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnInventoryReadFromACircuitWithoutAnAppRoleIsForbiddenAndReadsNothing()
    {
        var inventory = new InMemoryInventory().WithResource("app-one");
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: inventory.ReplaceRepositories);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryQueries, int>((queries, ct) => queries.CountAsync(new InventoryItemFilter(), ct), TestContext.CancellationToken));

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.AreEqual(0, inventory.Reads);
    }

    [TestMethod]
    [DataRow(AppRoles.Viewer)]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    public async Task AScanRequestedByAnyRoleButAdminIsForbiddenAndNeverReachesTheTrigger(string role)
    {
        var trigger = new RecordingSyncTrigger();
        using var entra = new LocalEntra { Roles = [role] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: trigger.Replace);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken));
        var access = await circuit.Runner.RunAsync<InventoryScanRequests, InventoryScanAccess>((requests, ct) => requests.GetAccessAsync(ct), TestContext.CancellationToken);

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(0, trigger.Requests);
        Assert.IsFalse(access.CanRequest);
    }

    [TestMethod]
    public async Task AnAdminsScanRequestReachesTheTrigger()
    {
        var trigger = new RecordingSyncTrigger();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: trigger.Replace);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var access = await circuit.Runner.RunAsync<InventoryScanRequests, InventoryScanAccess>((requests, ct) => requests.GetAccessAsync(ct), TestContext.CancellationToken);
        await circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken);

        Assert.IsTrue(access.CanRequest);
        Assert.AreEqual(1, trigger.Requests);
    }

    [TestMethod]
    public async Task AScanRequestFromACircuitWithoutAnAppRoleIsForbidden()
    {
        var trigger = new RecordingSyncTrigger();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: trigger.Replace);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken));

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(0, trigger.Requests);
    }

    [TestMethod]
    public void TheHostDoesNotStartWithoutTheAuthorizer()
    {
        using var factory = new WebHostFactory(configureServices: services => services.RemoveAll<IAuthorizer>());

        var error = Assert.Throws<AggregateException>(() => factory.Services);

        Assert.Contains(nameof(IAuthorizer), error.Message);
    }

    private sealed class RecordingSyncTrigger : IInventorySyncTrigger
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public bool IsConfigured => true;

        public void RequestScan() => Interlocked.Increment(ref _requests);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IInventorySyncTrigger>();
            services.AddSingleton<IInventorySyncTrigger>(this);
        }
    }
}
