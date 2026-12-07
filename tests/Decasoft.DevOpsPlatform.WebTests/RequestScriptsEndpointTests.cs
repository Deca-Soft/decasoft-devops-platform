using System.IO.Compression;
using System.Net;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// GET /requests/{id}/download?token= (DOP-101): an approved request's scripts as a zip, for a token the request page prepared.
// The seeded environment is production, so a request is approved by two approvers. The tokens here are issued as
// ChangeRequestDownloads.PrepareDownloadAsync issues them once the audit row is written; the preparing itself, and its row,
// are covered by the unit and SQL tests.
[TestClass]
public sealed class RequestScriptsEndpointTests
{
    // CookieSignInStartupFilter's user: a Requester.
    private static readonly Guid SignedInObjectId = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid SomeoneElse = Guid.Parse("00000000-0000-0000-0000-0000000000e1");
    private static readonly DateTimeOffset At = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private const int Approver = 77;
    private const int SecondApprover = 78;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ATokenHandsOutTheApprovedVersionsFourFilesOnceAndTheFetchWritesNoFurtherRow()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var request = host.Approved(host.UserId);
        var token = host.Issue(host.UserId, request);
        var auditBefore = host.Inventory.Audit.Count;

        using var first = await host.GetAsync($"/requests/{request.Id}/download?token={token}");
        using var again = await host.GetAsync($"/requests/{request.Id}/download?token={token}");

        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        Assert.AreEqual("application/zip", first.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual($"CR-{request.Id}-v1-scripts.zip", first.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.IsTrue(first.Headers.CacheControl?.NoStore, "Scripts name a project's resources: no cache keeps them.");
        using var zip = new ZipArchive(await first.Content.ReadAsStreamAsync(TestContext.CancellationToken));
        Assert.AreEqual("deploy.sh,deploy.ps1,template.json,params.json", string.Join(",", zip.Entries.Select(e => e.FullName)));
        Assert.AreEqual(HttpStatusCode.Forbidden, again.StatusCode, "A token is used once.");
        Assert.AreNotEqual("application/zip", again.Content.Headers.ContentType?.MediaType);
        Assert.HasCount(auditBefore, host.Inventory.Audit);
    }

    [TestMethod]
    public async Task ATokenPreparedForOneVersionHandsOutNothingOnceANewVersionIsSaved()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var request = host.Approved(host.UserId);
        var token = host.Issue(host.UserId, request);
        host.Seeds.PreviewedVersion(request, host.Project, host.Environment, host.UserId, "stbilling01", "Standard_ZRS", At);
        var auditBefore = host.Inventory.Audit.Count;

        using var response = await host.GetAsync($"/requests/{request.Id}/download?token={token}");

        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        Assert.AreNotEqual("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.HasCount(auditBefore, host.Inventory.Audit);
    }

    [TestMethod]
    public async Task AnotherUsersTokenAForgedOneAMissingOneAndAnExpiredOneAreForbidden()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await Host.StartAsync(TestContext, member: true, time: time);
        var request = host.Approved(host.UserId);
        var anotherUsers = host.Issue(host.UserId + 1, request);
        var expiring = host.Issue(host.UserId, request);

        using var otherUser = await host.GetAsync($"/requests/{request.Id}/download?token={anotherUsers}");
        using var forged = await host.GetAsync($"/requests/{request.Id}/download?token=bm90LWEtdG9rZW4tdGhlLXBsYXRmb3JtLWlzc3VlZA");
        using var missing = await host.GetAsync($"/requests/{request.Id}/download");
        time.Advance(ScriptDownloadTokens.Lifetime);
        using var expired = await host.GetAsync($"/requests/{request.Id}/download?token={expiring}");

        Assert.AreEqual(
            "Forbidden|Forbidden|Forbidden|Forbidden",
            string.Join('|', new[] { otherUser, forged, missing, expired }.Select(r => r.StatusCode)));
    }

    [TestMethod]
    public async Task ACrossSiteRequestIsRefusedBeforeTheTokenIsSpent()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var request = host.Approved(host.UserId);
        var token = host.Issue(host.UserId, request);
        using var crossSite = new HttpRequestMessage(HttpMethod.Get, new Uri($"/requests/{request.Id}/download?token={token}", UriKind.Relative));
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var refused = await host.SendAsync(crossSite);
        using var sameSite = await host.GetAsync($"/requests/{request.Id}/download?token={token}");

        Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, sameSite.StatusCode, "The refused request did not use the token up.");
    }

    [TestMethod]
    public async Task AnUnknownRequestIsNotFound()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        var token = host.Tokens.Issue(host.UserId, 999, 1, new string('a', 64));

        using var response = await host.GetAsync($"/requests/999/download?token={token}");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task ARequestOutsideTheUsersProjectsReadsAsNotFoundLikeAnUnknownOne()
    {
        await using var host = await Host.StartAsync(TestContext, member: false);
        var request = host.Approved(requesterUserId: 76);
        var token = host.Issue(host.UserId, request);

        using var response = await host.GetAsync($"/requests/{request.Id}/download?token={token}");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task AMemberWhoDidNotMakeTheRequestIsForbidden()
    {
        await using var host = await Host.StartAsync(TestContext, member: true);
        host.Inventory.Projects.AddMember(host.Project, SomeoneElse);
        var request = host.Approved(requesterUserId: 76);
        var token = host.Issue(host.UserId, request);

        using var response = await host.GetAsync($"/requests/{request.Id}/download?token={token}");

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [TestMethod]
    public async Task AnAccountWithoutAnAppRoleIsForbiddenBeforeTheServiceRuns()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: []);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/requests/1/download?token=dG9rZW4", UriKind.Relative), TestContext.CancellationToken);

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

        public ScriptDownloadTokens Tokens => _factory.Services.GetRequiredService<ScriptDownloadTokens>();

        public static async Task<Host> StartAsync(TestContext test, bool member, TimeProvider? time = null)
        {
            var inventory = new InMemoryInventory();
            var project = inventory.Projects.Seed("billing", new InventoryGroupKey(InMemoryInventory.Subscription, "rg-billing"));
            if (member)
            {
                inventory.Projects.AddMember(project, SignedInObjectId);
            }

            var requests = new InMemoryRequests(inventory.Projects, time ?? TimeProvider.System);
            var factory = new WebHostFactory(useCookieSignIn: true, timeProvider: time, configureServices: services =>
            {
                inventory.ReplaceRepositories(services);
                requests.ReplaceRepositories(services);
                InMemoryInventory.ReplaceUnitOfWork(services);
            });
            var client = factory.CreateHttpsClient();
            using (var signIn = await client.GetAsync(new Uri(CookieSignInStartupFilter.Path, UriKind.Relative), test.CancellationToken))
            {
                Assert.AreEqual(HttpStatusCode.OK, signIn.StatusCode);
            }

            var userId = await factory.Services.GetRequiredService<IUserRepository>().FindByObjectIdAsync(SignedInObjectId, u => u.Id, test.CancellationToken);
            return new Host(factory, client, test, inventory, requests, project, userId);
        }

        public ChangeRequest Approved(int requesterUserId)
        {
            var request = Seeds.Submitted(Project, Environment, requesterUserId, "stbilling01", At);
            Seeds.Approve(request, Environment, Approver, At);
            Seeds.Approve(request, Environment, SecondApprover, At);
            return request;
        }

        public string Issue(int userId, ChangeRequest request) => Tokens.Issue(userId, request.Id, request.VersionCount, request.LatestBundleHash!);

        public Task<HttpResponseMessage> GetAsync(string path) => _client.GetAsync(new Uri(path, UriKind.Relative), _test.CancellationToken);

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) => _client.SendAsync(request, _test.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _factory.DisposeAsync();
        }
    }
}
