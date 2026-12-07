using System.IO.Compression;
using System.Linq.Expressions;
using System.Net;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// GET /requests/{id}/download (DOP-101): the zip of a request's scripts, behind ReadRequests and the request's visibility.
[TestClass]
public sealed class RequestScriptsEndpointTests
{
    // CookieSignInStartupFilter's user: a Requester.
    private static readonly Guid SignedInObjectId = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid SomeoneElse = Guid.Parse("00000000-0000-0000-0000-0000000000e1");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheRequesterGetsTheFourFilesAndTheDownloadIsAuditedOnceForItsKey()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var request = host.Seeds.Submitted(host.Project, host.Environment, host.UserId, "stbilling01", At);
        var key = Guid.NewGuid();

        using var first = await host.GetAsync($"/requests/{request.Id}/download?key={key}");
        using var again = await host.GetAsync($"/requests/{request.Id}/download?key={key}");

        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        Assert.AreEqual("application/zip", first.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual($"CR-{request.Id}-v1-scripts.zip", first.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.IsTrue(first.Headers.CacheControl?.NoStore, "Scripts name a project's resources: no cache keeps them.");
        using var zip = new ZipArchive(await first.Content.ReadAsStreamAsync(TestContext.CancellationToken));
        Assert.AreEqual("deploy.sh,deploy.ps1,template.json,params.json", string.Join(",", zip.Entries.Select(e => e.FullName)));
        Assert.AreEqual(HttpStatusCode.OK, again.StatusCode);
        var downloads = host.Inventory.Audit.Where(a => a.Action == AuditEntry.ChangeRequestScriptDownloaded).ToList();
        Assert.AreEqual($"{key}|{host.UserId}|{request.Id}", $"{Assert.ContainsSingle(downloads).CreationKey}|{downloads[0].ActorUserId}|{downloads[0].ChangeRequestId}");
    }

    [TestMethod]
    public async Task AnUnknownRequestIsNotFoundAndNothingIsAudited()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var auditBefore = host.Inventory.Audit.Count;

        using var response = await host.GetAsync($"/requests/999/download?key={Guid.NewGuid()}");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.HasCount(auditBefore, host.Inventory.Audit);
    }

    [TestMethod]
    public async Task ARequestOutsideTheUsersProjectsReadsAsNotFoundLikeAnUnknownOne()
    {
        await using var host = await Host.StartAsync(TestContext, member: false);
        var request = host.Seeds.Submitted(host.Project, host.Environment, requesterUserId: 77, "stbilling01", At);
        var auditBefore = host.Inventory.Audit.Count;

        using var response = await host.GetAsync($"/requests/{request.Id}/download?key={Guid.NewGuid()}");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.HasCount(auditBefore, host.Inventory.Audit);
    }

    [TestMethod]
    public async Task AMemberWhoDidNotMakeTheRequestIsForbiddenAndNothingIsAudited()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        host.Inventory.Projects.AddMember(host.Project, SomeoneElse);
        var request = host.Seeds.Submitted(host.Project, host.Environment, requesterUserId: 77, "stbilling01", At);
        var auditBefore = host.Inventory.Audit.Count;

        using var response = await host.GetAsync($"/requests/{request.Id}/download?key={Guid.NewGuid()}");

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.HasCount(auditBefore, host.Inventory.Audit);
    }

    [TestMethod]
    public async Task WhenTheAuditRowCannotBeWrittenNoScriptLeaves()
    {
        await using var host = await Host.StartAsync(TestContext, member: true, failAuditWrites: true);
        var request = host.Seeds.Submitted(host.Project, host.Environment, host.UserId, "stbilling01", At);

        using var response = await host.GetAsync($"/requests/{request.Id}/download?key={Guid.NewGuid()}");
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.AreNotEqual("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.IsFalse(body.AsSpan().StartsWith("PK"u8), "A zip was sent although its download was never recorded.");
    }

    [TestMethod]
    public async Task ALinkWithoutAKeyIsRefused()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var request = host.Seeds.Submitted(host.Project, host.Environment, host.UserId, "stbilling01", At);

        using var response = await host.GetAsync($"/requests/{request.Id}/download");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task AnAccountWithoutAnAppRoleIsForbiddenBeforeTheServiceRuns()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: []);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri($"/requests/1/download?key={Guid.NewGuid()}", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.AreNotEqual("application/zip", response.Content.Headers.ContentType?.MediaType);
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly WebHostFactory _factory;
        private readonly HttpClient _client;
        private readonly TestContext _test;

        private Host(WebHostFactory factory, HttpClient client, TestContext test, InMemoryInventory inventory, InMemoryRequests requests, Project project, int userId)
        {
            _factory = factory;
            _client = client;
            _test = test;
            Inventory = inventory;
            Project = project;
            Environment = inventory.Projects.Environments.Single(e => e.ProjectId == project.Id);
            Seeds = new RequestSeeds(requests, inventory);
            UserId = userId;
        }

        public InMemoryInventory Inventory { get; }

        public Project Project { get; }

        public ProjectEnvironment Environment { get; }

        public RequestSeeds Seeds { get; }

        public int UserId { get; }

        public static async Task<Host> StartAsync(TestContext test, bool member, bool failAuditWrites = false)
        {
            var inventory = new InMemoryInventory();
            var project = inventory.Projects.Seed("billing", new InventoryGroupKey(InMemoryInventory.Subscription, "rg-billing"));
            if (member)
            {
                inventory.Projects.AddMember(project, SignedInObjectId);
            }

            var requests = new InMemoryRequests(inventory.Projects, TimeProvider.System);
            var factory = new WebHostFactory(useCookieSignIn: true, configureServices: services =>
            {
                inventory.ReplaceRepositories(services);
                requests.ReplaceRepositories(services);
                InMemoryInventory.ReplaceUnitOfWork(services);
                if (failAuditWrites)
                {
                    services.RemoveAll<IAuditEntryRepository>();
                    services.AddSingleton<IAuditEntryRepository>(new UnwritableAudit(inventory));
                }
            });
            var client = factory.CreateHttpsClient();
            using (var signIn = await client.GetAsync(new Uri(CookieSignInStartupFilter.Path, UriKind.Relative), test.CancellationToken))
            {
                Assert.AreEqual(HttpStatusCode.OK, signIn.StatusCode);
            }

            var userId = await factory.Services.GetRequiredService<IUserRepository>().FindByObjectIdAsync(SignedInObjectId, u => u.Id, test.CancellationToken);
            return new Host(factory, client, test, inventory, requests, project, userId);
        }

        public Task<HttpResponseMessage> GetAsync(string path) => _client.GetAsync(new Uri(path, UriKind.Relative), _test.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _factory.DisposeAsync();
        }
    }

    // Reads go through; the write fails as a database that refused the row would.
    private sealed class UnwritableAudit(InMemoryInventory inner) : IAuditEntryRepository
    {
        public void Add(AuditEntry entry) => throw new InvalidOperationException("The audit table refused the row.");

        public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) => inner.ExistsAsync(creationKey, cancellationToken);

        public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetByCreationKeyAsync(creationKey, selector, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListForChangeRequestAsync(changeRequestId, selector, cancellationToken);
    }
}
