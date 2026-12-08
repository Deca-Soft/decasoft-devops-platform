using System.Globalization;
using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class SessionPushTests
{
    private static readonly Dictionary<string, string> NoRevalidationDuringTheTest = new() { ["Session:RevalidationInterval"] = "01:00:00" };

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task SigningOutEndsTheUsersOtherCircuitAtOnce()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var signsOut = factory.CreateHttpsClient();
        using var stays = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(stays, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(stays, TestContext.CancellationToken), TestContext.CancellationToken);
        var signedOut = WhenStateChanges(circuit.Authentication);

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        var state = await signedOut.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.IsFalse(state.User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task SigningOutLeavesAnotherUsersCircuitOpen()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var signsOut = factory.CreateHttpsClient();
        using var other = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        entra.ObjectId = "00000000-0000-0000-0000-000000000004";
        await EntraSignIn.SignInThroughTheCallbackAsync(other, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(other, TestContext.CancellationToken), TestContext.CancellationToken);
        var changed = WhenStateChanges(circuit.Authentication);

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.CancellationToken);

        Assert.IsFalse(changed.IsCompleted, "Another user's sign-out ended this circuit.");
        var seen = await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);
        Assert.AreEqual(Guid.Parse("00000000-0000-0000-0000-000000000004"), seen.ObjectId);
    }

    [TestMethod]
    public async Task ARevocationOlderThanTheSessionLeavesTheCircuitOpen()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        var signedInBefore = DateTimeOffset.UtcNow.AddMinutes(-1);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var changed = WhenStateChanges(circuit.Authentication);

        factory.Services.GetRequiredService<SessionEndNotifier>().Publish(new SessionsRevoked(await UserIdAsync(circuit), signedInBefore, SessionEndReason.SignedOut));

        Assert.IsFalse(changed.IsCompleted, "A sign-out before this session began does not end it.");
        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task ARevocationHeardBeforeTheCircuitHasItsUserEndsItAtRevalidation()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "00:00:00.100" });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        var userId = int.Parse(user.FindFirst("platform_user_id")!.Value, CultureInfo.InvariantCulture);
        await using var scope = factory.Services.CreateAsyncScope();
        var authentication = scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        factory.Services.GetRequiredService<SessionEndNotifier>().Publish(new SessionsRevoked(userId, DateTimeOffset.UtcNow, SessionEndReason.SignedOut));
        var readsBefore = users.ReadsById;
        var signedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(
            t =>
            {
                if (!(t.Result.User.Identity?.IsAuthenticated ?? false))
                {
                    signedOut.TrySetResult();
                }
            },
            TaskScheduler.Default);

        ((IHostEnvironmentAuthenticationStateProvider)authentication).SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

        await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreEqual(readsBefore, users.ReadsById, "The user's row still says the session is open; only the revocation heard can end it.");
    }

    [TestMethod]
    public async Task ARevocationHeardBeforeTheCircuitHasItsUserEndsItAtOnce()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        var userId = int.Parse(user.FindFirst("platform_user_id")!.Value, CultureInfo.InvariantCulture);
        await using var scope = factory.Services.CreateAsyncScope();
        var authentication = scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        factory.Services.GetRequiredService<SessionEndNotifier>().Publish(new SessionsRevoked(userId, DateTimeOffset.UtcNow, SessionEndReason.SignedOut));

        ((IHostEnvironmentAuthenticationStateProvider)authentication).SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

        Assert.IsFalse((await authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    // The cookie check of the request that opens the circuit ran before the circuit's provider subscribed: the push reaches nobody.
    [TestMethod]
    public async Task ASignOutBetweenTheCookieCheckAndTheCircuitOpeningEndsTheCircuitAsItOpens()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        var userId = int.Parse(user.FindFirst("platform_user_id")!.Value, CultureInfo.InvariantCulture);
        await factory.Services.GetRequiredService<IBackgroundOperationRunner>()
            .RunAsync<UserSessions>((sessions, ct) => sessions.RevokeAllAsync(userId, SessionEndReason.SignedOut, ct), TestContext.CancellationToken);

        await using var circuit = await TestCircuit.OpenAsync(factory.Services, user, TestContext.CancellationToken);

        Assert.IsFalse((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task OpeningACircuitReadsItsSessionOnce()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;

        await using var circuit = await TestCircuit.OpenAsync(factory.Services, user, TestContext.CancellationToken);

        Assert.AreEqual(1, users.ReadsById - before);
        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    public async Task AReconnectingCircuitWhoseSessionEndedUnheardIsSignedOut()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, user, TestContext.CancellationToken);
        await TestCircuit.RevokeWithoutPushAsync(factory.Services, await UserIdAsync(circuit), TestContext.CancellationToken);
        var users = (InMemoryUserRepository)factory.Services.GetRequiredService<IUserRepository>();
        var before = users.ReadsById;
        var signedOut = WhenSignedOut(circuit.Authentication);

        circuit.Reconnect(user);

        await signedOut.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreEqual(1, users.ReadsById - before, "One read for the reconnection.");
    }

    [TestMethod]
    public async Task ACircuitWhoseSessionCannotBeReadWhenItOpensStaysSignedInAndSaysWhy()
    {
        var users = new FailingReadsById();
        var log = new LogRecorder();
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest, configureServices: services =>
        {
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(users);
            services.AddSingleton<ILoggerProvider>(log);
        });
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var user = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
        users.Failing = true;

        await using var circuit = await TestCircuit.OpenAsync(factory.Services, user, TestContext.CancellationToken);

        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.Contains(nameof(TimeoutException), warning.Message);
        Assert.DoesNotContain("users-detail", warning.Everything);
    }

    [TestMethod]
    public async Task AClosedCircuitLetsGoOfTheNotifier()
    {
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, settings: NoRevalidationDuringTheTest);
        var notifier = factory.Services.GetRequiredService<SessionEndNotifier>();
        var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var whileOpen = notifier.SubscriberCount;

        await circuit.DisposeAsync();

        Assert.AreEqual(whileOpen - 1, notifier.SubscriberCount);
    }

    private async Task<int> UserIdAsync(TestCircuit circuit) =>
        (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;

    private static Task<AuthenticationState> WhenStateChanges(AuthenticationStateProvider authentication)
    {
        var changed = new TaskCompletionSource<AuthenticationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(t => changed.TrySetResult(t.Result), TaskScheduler.Default);
        return changed.Task;
    }

    private sealed class FailingReadsById : IUserRepository
    {
        private readonly InMemoryUserRepository _users = new();

        public bool Failing { get; set; }

        public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            _users.FindByObjectIdAsync(objectId, selector, cancellationToken);

        public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
            Failing ? Task.FromException<TResult?>(new TimeoutException("users-detail")) : _users.FindByIdAsync(userId, selector, cancellationToken);

        public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => _users.GetForUpdateAsync(userId, cancellationToken);

        public void Add(User user) => _users.Add(user);

        public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
            _users.ListIdsSignedInWithAnyAsync(roles, maxCount, cancellationToken);
    }

    private static Task WhenSignedOut(AuthenticationStateProvider authentication)
    {
        var signedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        authentication.AuthenticationStateChanged += state => _ = state.ContinueWith(
            t =>
            {
                if (!(t.Result.User.Identity?.IsAuthenticated ?? false))
                {
                    signedOut.TrySetResult();
                }
            },
            TaskScheduler.Default);
        return signedOut.Task;
    }
}
