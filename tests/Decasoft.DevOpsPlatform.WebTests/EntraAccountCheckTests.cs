using System.Net;
using Azure.Core;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Hosts.Web.Components;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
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
        Assert.AreEqual(new EntraApplication(Guid.Parse(WebHostFactory.ServicePrincipalId), Guid.Parse(WebHostFactory.ClientId)), directory.Calls[0].Application, "The service principal of the app people sign in to.");
        Assert.AreEqual(AuthErrorCodes.SessionEnded, afterwards.Code, "Every session of the user ended, this circuit's included.");
    }

    [TestMethod]
    public async Task ARefusalEndsTheUsersOtherCircuitAtOnce()
    {
        var directory = new ScriptedDirectory { Account = new EntraAccount(AccountEnabled: false, [AppRoles.Admin]) };
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" },
            configureServices: services => Replace(services, new CountingTrigger(), directory));
        await using var acting = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        await using var other = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var signedOut = new TaskCompletionSource<AuthenticationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        other.Authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(t => signedOut.TrySetResult(t.Result), TaskScheduler.Default);

        await Assert.ThrowsExactlyAsync<DomainException>(() =>
            acting.Runner.RunAsync<InventoryScanRequests>((requests, ct) => requests.RequestScanAsync(ct), TestContext.CancellationToken));

        var state = await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.IsFalse(state.User.Identity?.IsAuthenticated ?? false);
    }

    // The refusal's own push signs the acting circuit out before the exception reaches the page, so the router speaks first.
    [TestMethod]
    public async Task ARefusedWriteOnARequestPageSaysTheAccountChangedInEntra()
    {
        var directory = new ScriptedDirectory { Account = new EntraAccount(AccountEnabled: false, [AppRoles.Requester]) };
        var inventory = new InMemoryInventory().WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId));
        var requests = new InMemoryRequests(inventory.Projects, TimeProvider.System);
        using var entra = new LocalEntra { Roles = [AppRoles.Requester] };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" },
            configureServices: services =>
            {
                Replace(services, new CountingTrigger(), directory);
                inventory.ReplaceRepositories(services);
                requests.ReplaceRepositories(services);
            });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var requesterId = (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;
        var request = new RequestSeeds(requests, inventory).Previewing(
            inventory.Projects.Projects.Single(), inventory.Projects.Environments.Single(), requesterId, "stplatform01", DateTimeOffset.UtcNow);
        await using var page = await RenderedPage.RenderAsync<Routes>(circuit, $"/requests/{request.Id}");
        Assert.Contains("Previewing v1", WebUtility.HtmlDecode(await page.HtmlAsync()), "Arranged: the request page is on screen.");

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.Runner.RunAsync<ChangeRequestDrafts>(
            (drafts, ct) => drafts.CancelAsync(new ChangeRequestStepCommand(Guid.NewGuid(), request.Id, request.Version), ct), TestContext.CancellationToken));
        await page.SettleAsync();
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, refused.Code);
        Assert.Contains(DomainErrorTranslator.AccountChanged.Text, html);
        Assert.DoesNotContain(DomainErrorTranslator.SessionEnded.Text, html);
        Assert.DoesNotContain("Previewing v1", html);
    }

    [TestMethod]
    public async Task WhenEntraCannotAnswerTheAdminIsRefusedAndStaysSignedIn()
    {
        var trigger = new CountingTrigger();
        var directory = new ScriptedDirectory { Failure = new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, 503) };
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
        var directory = new ScriptedDirectory { Failure = new EntraDirectoryException(EntraDirectoryFailure.ErrorStatus, 503) };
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
        Assert.IsNull(factory.Services.GetRequiredService<EntraCheckSettings>().Application);
    }

    [TestMethod]
    public void WithTheCheckOnTheHostRefusesToStartWithoutAnAzureCredential()
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string> { ["Azure:Credential"] = "None" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("EntraCheck:ServicePrincipalId needs Azure:Credential", exception.Message);
    }

    // A token from another tenant would find neither the app nor the account; the check would refuse every write there.
    [TestMethod]
    [DataRow("AzureCli")]
    [DataRow("CertificateFromUserStore")]
    public void WithTheCheckOnTheHostRefusesACredentialInAnotherTenant(string credential)
    {
        using var factory = new WebHostFactory(settings: new Dictionary<string, string>
        {
            ["Azure:Credential"] = credential,
            ["Azure:TenantId"] = "11111111-2222-3333-4444-555555555555",
        });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("Azure:TenantId must be AzureAd:TenantId", exception.Message);
    }

    [TestMethod]
    public void WithTheCheckOffInDevelopmentNoAzureCredentialIsNeeded()
    {
        using var factory = new WebHostFactory(
            "Development",
            settings: new Dictionary<string, string> { ["EntraCheck:ServicePrincipalId"] = string.Empty, ["Azure:Credential"] = "None" });

        using var client = factory.CreateHttpsClient();

        Assert.IsNull(factory.Services.GetRequiredService<EntraCheckSettings>().Application);
    }

    // The real adapter as Program.cs builds it, ServiceDefaults' resilience handler included, over a Graph that never answers.
    [TestMethod]
    [Timeout(60_000, CooperativeCancellation = true)]
    public async Task AGraphThatNeverAnswersIsNoAnswerOnceTheResilienceHandlerGivesUp()
    {
        await using var factory = new WebHostFactory(useGraphDirectory: true, configureServices: services =>
        {
            services.RemoveAll<TokenCredential>();
            services.AddSingleton<TokenCredential>(new FixedCredential());
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => new NeverAnswers()));
            services.ConfigureAll<HttpStandardResilienceOptions>(options =>
            {
                options.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(100);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(300);
            });
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IEntraDirectory>();
        var application = new EntraApplication(Guid.Parse(WebHostFactory.ServicePrincipalId), Guid.Parse(WebHostFactory.ClientId));

        var error = await Assert.ThrowsExactlyAsync<EntraDirectoryException>(() =>
            directory.FindAccountAsync(Guid.Parse(LocalEntra.DefaultObjectId), application, TestContext.CancellationToken));

        Assert.AreEqual(EntraDirectoryFailure.NoAnswer, error.Failure);
        Assert.IsInstanceOfType<Polly.Timeout.TimeoutRejectedException>(error.InnerException);
    }

    private static void Replace(IServiceCollection services, CountingTrigger trigger, ScriptedDirectory directory)
    {
        services.RemoveAll<IInventorySyncTrigger>();
        services.AddSingleton<IInventorySyncTrigger>(trigger);
        services.RemoveAll<InventoryConfiguredGroups>();
        services.AddSingleton(new InventoryConfiguredGroups([ResourceGroupScope.Create(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "rg-test")]));
        services.RemoveAll<IEntraDirectory>();
        services.AddSingleton<IEntraDirectory>(directory);
    }

    private sealed class FixedCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("graph-token", new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable: the delay only ends by cancellation.");
        }
    }

    private sealed class CountingTrigger : IInventorySyncTrigger
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        public void RequestScan() => Interlocked.Increment(ref _requests);
    }

    private sealed class ScriptedDirectory : IEntraDirectory
    {
        private readonly Lock _lock = new();
        private readonly List<(Guid ObjectId, EntraApplication Application)> _calls = [];

        public EntraAccount? Account { get; init; }

        public Exception? Failure { get; init; }

        public IReadOnlyList<(Guid ObjectId, EntraApplication Application)> Calls
        {
            get
            {
                lock (_lock)
                {
                    return [.. _calls];
                }
            }
        }

        public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                _calls.Add((objectId, application));
            }

            return Failure is { } failure ? Task.FromException<EntraAccount?>(failure) : Task.FromResult(Account);
        }
    }
}
