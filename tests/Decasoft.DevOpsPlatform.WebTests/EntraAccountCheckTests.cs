using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

// The check before a write, reached the way a page reaches it: the real callback, Program.cs and the circuit runner.
[TestClass]
public sealed class EntraAccountCheckTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnAdminWhoseRoleWasRemovedInEntraIsRefusedAndTheSessionEnds()
    {
        var trigger = new CountingTrigger();
        var directory = new ScriptedDirectory { Account = new EntraAccount(AccountEnabled: true, [AppRoles.Viewer]) };
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => Replace(services, trigger, directory));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken));
        var afterwards = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryScanRequests, InventoryScanAccess>((requests, ct) => requests.GetAccessAsync(ct), TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, refused.Code);
        Assert.AreEqual(0, trigger.Requests);
        Assert.AreEqual(Guid.Parse(LocalEntra.DefaultObjectId), Assert.ContainsSingle(directory.Calls).ObjectId);
        Assert.AreEqual(Guid.Parse(WebHostFactory.ServicePrincipalId), directory.Calls[0].ServicePrincipalId);
        Assert.AreEqual(AuthErrorCodes.SessionEnded, afterwards.Code, "Every session of the user ended, this circuit's included.");
    }

    [TestMethod]
    public async Task WhenEntraCannotAnswerTheAdminIsRefusedAndStaysSignedIn()
    {
        var trigger = new CountingTrigger();
        var directory = new ScriptedDirectory { Failure = new EntraDirectoryException(503) };
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => Replace(services, trigger, directory));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken));
        var access = await circuit.Runner.RunAsync<InventoryScanRequests, InventoryScanAccess>((requests, ct) => requests.GetAccessAsync(ct), TestContext.CancellationToken);

        Assert.AreEqual(AuthErrorCodes.AccountUnverified, refused.Code);
        Assert.AreEqual(0, trigger.Requests);
        Assert.IsTrue(access.CanRequest, "The session is still open and still the Admin's.");
    }

    [TestMethod]
    public async Task AnAdminStillAssignedInEntraReachesTheTrigger()
    {
        var trigger = new CountingTrigger();
        var directory = new ScriptedDirectory { Account = new EntraAccount(AccountEnabled: true, [AppRoles.Admin]) };
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => Replace(services, trigger, directory));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        await circuit.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken);

        Assert.AreEqual(1, trigger.Requests);
    }

    [TestMethod]
    public async Task ReadingTheInventoryNeverAsksEntra()
    {
        var directory = new ScriptedDirectory { Failure = new EntraDirectoryException(503) };
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services => Replace(services, new CountingTrigger(), directory));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);

        var access = await circuit.Runner.RunAsync<InventoryScanRequests, InventoryScanAccess>((requests, ct) => requests.GetAccessAsync(ct), TestContext.CancellationToken);

        Assert.IsTrue(access.CanRequest, "Showing the Scan now button is a read: the click is checked.");
        Assert.IsEmpty(directory.Calls);
    }

    [TestMethod]
    [DataRow(WebHostFactory.TestingEnvironment)]
    [DataRow("Production")]
    public void OutsideDevelopmentTheHostRefusesToStartWithoutTheServicePrincipal(string environment)
    {
        using var factory = new WebHostFactory(environment, settings: new Dictionary<string, string> { ["EntraCheck:ServicePrincipalId"] = string.Empty });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("EntraCheck:ServicePrincipalId is required outside Development", exception.Message);
    }

    [TestMethod]
    [DataRow(WebHostFactory.TestingEnvironment)]
    [DataRow("Development")]
    public void AnEmptyServicePrincipalIdIsRefusedEverywhere(string environment)
    {
        using var factory = new WebHostFactory(environment, settings: new Dictionary<string, string> { ["EntraCheck:ServicePrincipalId"] = Guid.Empty.ToString() });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("EntraCheck:ServicePrincipalId must be the object ID of the app's service principal", exception.Message);
    }

    [TestMethod]
    public void InDevelopmentWithoutTheServicePrincipalTheHostStartsAndSaysTheCheckIsOff()
    {
        var log = new LogRecorder();
        using var factory = new WebHostFactory(
            "Development",
            settings: new Dictionary<string, string> { ["EntraCheck:ServicePrincipalId"] = string.Empty },
            configureServices: services => services.AddSingleton<ILoggerProvider>(log));

        using var client = factory.CreateHttpsClient();

        var line = Assert.ContainsSingle(log.Lines.Where(l => l.Message.Contains("Entra ID account check", StringComparison.Ordinal)));
        Assert.AreEqual(LogLevel.Information, line.Level);
        Assert.IsNull(factory.Services.GetRequiredService<EntraCheckSettings>().ServicePrincipalId);
    }

    private static void Replace(IServiceCollection services, CountingTrigger trigger, ScriptedDirectory directory)
    {
        services.RemoveAll<IInventorySyncTrigger>();
        services.AddSingleton<IInventorySyncTrigger>(trigger);
        services.RemoveAll<IEntraDirectory>();
        services.AddSingleton<IEntraDirectory>(directory);
    }

    private sealed class CountingTrigger : IInventorySyncTrigger
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public bool IsConfigured => true;

        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups { get; } = [ResourceGroupScope.Create(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test")];

        public void RequestScan() => Interlocked.Increment(ref _requests);
    }

    private sealed class ScriptedDirectory : IEntraDirectory
    {
        private readonly Lock _lock = new();
        private readonly List<(Guid ObjectId, Guid ServicePrincipalId)> _calls = [];

        public EntraAccount? Account { get; init; }

        public Exception? Failure { get; init; }

        public IReadOnlyList<(Guid ObjectId, Guid ServicePrincipalId)> Calls
        {
            get
            {
                lock (_lock)
                {
                    return [.. _calls];
                }
            }
        }

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, Guid servicePrincipalId, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                _calls.Add((objectId, servicePrincipalId));
            }

            return Failure is { } failure ? Task.FromException<EntraAccount?>(failure) : Task.FromResult(Account);
        }
    }
}
