using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Users;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The real web host (Program.cs, the /signin-oidc callback with LocalEntra, the circuit runner) over a throwaway
/// database on the <see cref="TestSqlServer"/> server.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class UserSignInTests
{
    private static string? s_connectionString;
    private static ServiceProvider? s_services;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task CreateDatabaseAsync(TestContext context)
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_SQL_TESTS") != "1")
        {
            return;
        }

        var server = TestSqlServer.ConnectionString;
        s_connectionString = $"{server};Database=DevopsAppTest_{Guid.NewGuid():N}";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence(s_connectionString);
        services.AddScoped<ICurrentUser, NoUser>();
        s_services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await using var scope = s_services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync(context.CancellationToken);
    }

    [ClassCleanup]
    public static async Task DropDatabaseAsync()
    {
        if (s_services is null)
        {
            return;
        }

        await using (var scope = s_services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.EnsureDeletedAsync();
        }

        await s_services.DisposeAsync();
    }

    [TestMethod]
    public async Task SigningInThroughTheCallbackStoresTheTokensObjectId()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using var client = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        var sessionUser = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);

        var row = Assert.ContainsSingle(await RowsAsync(objectId));
        Assert.AreEqual(row.Id.ToString(CultureInfo.InvariantCulture), sessionUser.FindFirst("platform_user_id")?.Value);
    }

    [TestMethod]
    public async Task SigningInAgainReusesTheRow()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using var first = factory.CreateHttpsClient();
        using var second = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(first, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(second, TestContext.CancellationToken);

        Assert.ContainsSingle(await RowsAsync(objectId));
        Assert.AreEqual(
            (await EntraSignIn.ReadSessionUserAsync(first, TestContext.CancellationToken)).FindFirst("platform_user_id")?.Value,
            (await EntraSignIn.ReadSessionUserAsync(second, TestContext.CancellationToken)).FindFirst("platform_user_id")?.Value);
    }

    [TestMethod]
    public async Task TwoSimultaneousSignInsOfTheSameObjectIdLeaveOneRowAndNeitherFails()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using var first = factory.CreateHttpsClient();
        using var second = factory.CreateHttpsClient();

        var callbacks = await Task.WhenAll(
            EntraSignIn.PostCallbackAsync(first, TestContext.CancellationToken),
            EntraSignIn.PostCallbackAsync(second, TestContext.CancellationToken));

        foreach (var callback in callbacks)
        {
            using (callback)
            {
                Assert.AreEqual(HttpStatusCode.Redirect, callback.StatusCode, await callback.Content.ReadAsStringAsync(TestContext.CancellationToken));
                Assert.AreEqual("/inventory", callback.Headers.Location!.OriginalString);
            }
        }

        var row = Assert.ContainsSingle(await RowsAsync(objectId));
        foreach (var client in new[] { first, second })
        {
            var sessionUser = await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken);
            Assert.AreEqual(row.Id.ToString(CultureInfo.InvariantCulture), sessionUser.FindFirst("platform_user_id")?.Value);
        }
    }

    [TestMethod]
    public async Task RegistrationsRacingInSeparateScopesStoreOneRowAndAllGetItsId()
    {
        RequireDatabase();
        var objectId = Guid.NewGuid();

        var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var scope = s_services!.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<UserRegistration>().RegisterAsync(objectId, [], TestContext.CancellationToken);
        }));

        var row = Assert.ContainsSingle(await RowsAsync(objectId));
        Assert.IsTrue(ids.All(id => id == row.Id), $"Ids returned: {string.Join(", ", ids)}; row: {row.Id}.");
    }

    [TestMethod]
    public async Task ACircuitOperationReceivesTheRowsUserIdItsObjectIdAndTheViewerRole()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Viewer"], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);

        var seen = await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);

        var row = Assert.ContainsSingle(await RowsAsync(objectId));
        Assert.AreEqual(row.Id, seen.UserId);
        Assert.AreEqual(objectId, seen.ObjectId);
        Assert.AreEqual("Viewer", Assert.ContainsSingle(seen.Roles));
    }

    [TestMethod]
    public async Task SigningOutEndsTheUsersOtherSessions()
    {
        var connectionString = RequireDatabase();
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = Guid.NewGuid().ToString() };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            sqlConnectionString: connectionString,
            settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "00:00:00.200" });
        using var signsOut = factory.CreateHttpsClient();
        using var stays = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(signsOut, TestContext.CancellationToken);
        await EntraSignIn.SignInThroughTheCallbackAsync(stays, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(stays, TestContext.CancellationToken), TestContext.CancellationToken);
        await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken);
        var signedOut = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        circuit.Authentication.AuthenticationStateChanged += state =>
            _ = state.ContinueWith(t => signedOut.TrySetResult(t.Result.User.Identity?.IsAuthenticated ?? false), TaskScheduler.Default);

        await EntraSignIn.SignOutAsync(signsOut, TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<Domain.Common.DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));
        Assert.AreEqual("auth.session_ended", error.Code);
        Assert.IsFalse(await signedOut.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The sign-out left the other browser's circuit signed in.");
        using var page = await stays.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, page.StatusCode, "The other browser's cookie still opened a page.");
    }

    // A revocation no push reached (another process, or a save that committed and then threw): only the runner's read sees it.
    [TestMethod]
    public async Task ASessionEndedWithoutAPushRefusesTheCircuitsNextOperation()
    {
        var connectionString = RequireDatabase();
        using var entra = new LocalEntra { Roles = ["Viewer"], ObjectId = Guid.NewGuid().ToString() };
        await using var factory = new WebHostFactory(
            localEntra: entra,
            sqlConnectionString: connectionString,
            settings: new Dictionary<string, string> { ["Session:RevalidationInterval"] = "01:00:00" });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var userId = (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;

        await TestCircuit.RevokeWithoutPushAsync(factory.Services, userId, TestContext.CancellationToken);

        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false, "Arranged: nothing told the circuit.");
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken));
        Assert.AreEqual("auth.session_ended", error.Code);
    }

    [TestMethod]
    public async Task AnIdleCircuitSendsNoSqlToCheckItsSession()
    {
        var connectionString = RequireDatabase();
        using var entra = new LocalEntra { Roles = ["Viewer"], ObjectId = Guid.NewGuid().ToString() };
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(
            localEntra: entra,
            sqlConnectionString: connectionString,
            settings: new Dictionary<string, string>
            {
                ["Session:RevalidationInterval"] = "00:00:00.100",
                ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Information",
            },
            configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
        await using var circuit = await TestCircuit.OpenAsync(factory.Services, await EntraSignIn.ReadSessionUserAsync(client, TestContext.CancellationToken), TestContext.CancellationToken);
        var before = UsersCommands(log);

        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.CancellationToken);

        var during = UsersCommands(log) - before;
        TestContext.WriteLine($"SQL commands on Users from about 20 idle revalidations in 2 s: {during}.");
        Assert.AreEqual(0, during);
        Assert.IsTrue((await circuit.Authentication.GetAuthenticationStateAsync()).User.Identity?.IsAuthenticated ?? false);
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(5)]
    public async Task SimultaneousSignOutsAllRevokeRedirectToEntraAndClearTheCookie(int browsers)
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Requester"], ObjectId = objectId.ToString() };
        var allLoaded = new SignOutsLoadTogether(browsers);
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString, configureServices: allLoaded.Replace);
        var clients = Enumerable.Range(0, browsers).Select(_ => factory.CreateHttpsClient()).ToList();
        var forms = new List<FormUrlEncodedContent>();
        foreach (var client in clients)
        {
            await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);
            forms.Add(await EntraSignIn.SignOutFormAsync(client, TestContext.CancellationToken));
        }

        var signOuts = await Task.WhenAll(clients.Select((client, i) => EntraSignIn.PostSignOutAsync(client, forms[i], TestContext.CancellationToken)));

        foreach (var signOut in signOuts)
        {
            using (signOut)
            {
                Assert.AreEqual(HttpStatusCode.Redirect, signOut.StatusCode, await signOut.Content.ReadAsStringAsync(TestContext.CancellationToken));
                Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/logout?", signOut.Headers.Location!.AbsoluteUri);
                Assert.IsTrue(EntraSignIn.ClearsTheSessionCookie(signOut), "Sign-out did not clear the session cookie.");
            }
        }

        Assert.AreEqual(browsers, await VersionAsync(objectId), "Every sign-out's revoke must have been saved, not only answered.");
        clients.ForEach(client => client.Dispose());
        forms.ForEach(form => form.Dispose());
    }

    [TestMethod]
    public async Task SavingAUserChangedSinceItWasLoadedIsAConcurrencyConflictAndTheUnitOfWorkRecovers()
    {
        RequireDatabase();
        var services = s_services!;
        int userId;
        await using (var registering = services.CreateAsyncScope())
        {
            userId = await registering.ServiceProvider.GetRequiredService<UserRegistration>().RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken);
        }

        await using var stale = services.CreateAsyncScope();
        var staleUser = await stale.ServiceProvider.GetRequiredService<IUserRepository>().GetForUpdateAsync(userId, TestContext.CancellationToken);
        await using (var other = services.CreateAsyncScope())
        {
            await other.ServiceProvider.GetRequiredService<UserSessions>().RevokeAllAsync(userId, SessionEndReason.SignedOut, TestContext.CancellationToken);
        }

        staleUser!.RevokeSessions(DateTimeOffset.UtcNow);
        var unitOfWork = stale.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => unitOfWork.SaveAsync(TestContext.CancellationToken));

        Assert.AreEqual(PersistenceErrorCodes.ConcurrencyConflict, error.Code);
        Assert.AreEqual(DomainErrorKind.Conflict, error.Kind);
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
    }

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleStoresNoRow()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = [], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using var client = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(client, TestContext.CancellationToken);

        Assert.IsEmpty(await RowsAsync(objectId));
    }

    [TestMethod]
    public async Task ASignInWithoutAnAppRoleClearsTheRolesAnEarlierSignInStored()
    {
        var connectionString = RequireDatabase();
        var objectId = Guid.NewGuid();
        using var entra = new LocalEntra { Roles = ["Approver"], ObjectId = objectId.ToString() };
        await using var factory = new WebHostFactory(localEntra: entra, sqlConnectionString: connectionString);
        using (var approver = factory.CreateHttpsClient())
        {
            await EntraSignIn.SignInThroughTheCallbackAsync(approver, TestContext.CancellationToken);
        }

        var stored = await RolesAsync(objectId);
        entra.Roles = [];
        using var roleless = factory.CreateHttpsClient();

        await EntraSignIn.SignInThroughTheCallbackAsync(roleless, TestContext.CancellationToken);

        Assert.AreEqual(UserRoles.Approver, stored, "Arranged: the first sign-in stored its role.");
        Assert.AreEqual(UserRoles.None, await RolesAsync(objectId));
    }

    private async Task<UserRoles> RolesAsync(Guid objectId)
    {
        await using var scope = s_services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<User>()
            .Where(u => u.ObjectId == objectId)
            .Select(u => u.RolesAtLastSignIn)
            .SingleAsync(TestContext.CancellationToken);
    }

    private async Task<IReadOnlyList<(int Id, Guid ObjectId)>> RowsAsync(Guid objectId)
    {
        await using var scope = s_services!.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<User>()
            .Where(u => u.ObjectId == objectId)
            .Select(u => new { u.Id, u.ObjectId })
            .ToListAsync(TestContext.CancellationToken);
        return [.. rows.Select(r => (r.Id, r.ObjectId))];
    }

    private async Task<int> VersionAsync(Guid objectId)
    {
        await using var scope = s_services!.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Set<User>()
            .Where(u => u.ObjectId == objectId)
            .Select(u => u.Version)
            .SingleAsync(TestContext.CancellationToken);
    }

    private static int UsersCommands(LogRecorder log) =>
        log.Lines.Count(line => line.EventName == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted"
            && line.Message.Contains("[Users]", StringComparison.Ordinal));

    private static string RequireDatabase()
    {
        if (s_connectionString is null)
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        return s_connectionString;
    }

    /// <summary>Holds each of the first <paramref name="count"/> loads for update until all of them have read the row.</summary>
    private sealed class SignOutsLoadTogether(int count)
    {
        private readonly TaskCompletionSource _allLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loads;

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IUserRepository>();
            services.AddScoped<UserRepository>();
            services.AddScoped<IUserRepository>(sp => new Repository(sp.GetRequiredService<UserRepository>(), this));
        }

        private async Task<User?> ArriveAsync(User? user, CancellationToken cancellationToken)
        {
            var arrived = Interlocked.Increment(ref _loads);
            if (arrived > count)
            {
                return user;
            }

            if (arrived == count)
            {
                _allLoaded.TrySetResult();
            }

            await _allLoaded.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return user;
        }

        private sealed class Repository(IUserRepository inner, SignOutsLoadTogether barrier) : IUserRepository
        {
            public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
                inner.FindByObjectIdAsync(objectId, selector, cancellationToken);

            public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
                inner.FindByIdAsync(userId, selector, cancellationToken);

            public async Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) =>
                await barrier.ArriveAsync(await inner.GetForUpdateAsync(userId, cancellationToken), cancellationToken);

            public void Add(User user) => inner.Add(user);

            public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) =>
                inner.ListIdsSignedInWithAnyAsync(roles, maxCount, cancellationToken);
        }
    }

    /// <summary>Registration runs before anyone is signed in: nothing on that path may read the user.</summary>
    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw new InvalidOperationException("User registration must not need a signed-in user.");

        public Guid ObjectId => throw new InvalidOperationException("User registration must not need a signed-in user.");

        public IReadOnlyList<string> Roles => throw new InvalidOperationException("User registration must not need a signed-in user.");
    }
}
