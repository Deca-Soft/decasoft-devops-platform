using System.Net;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// The Home page in a circuit of the real host: its sections read through the runner with the services' own authorization (DOP-147).
[TestClass]
public sealed class HomePageTests
{
    private static readonly DateTimeOffset SeededAt = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("")]
    [DataRow("Guest")]
    public async Task ASignedInUserWithoutAnAppRoleIsSentFromHomeToAccessDenied(string role)
    {
        string[] roles = role.Length == 0 ? [] : [role];
        await using var factory = new WebHostFactory(useTestAuthentication: true, testRoles: roles);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.AreEqual("/access-denied", response.Headers.Location!.AbsolutePath);
    }

    // A section read by a role its service refuses would show an error: each role's sections must match the services' rules.
    [TestMethod]
    [DataRow(AppRoles.Requester, true)]
    [DataRow(AppRoles.Approver, true)]
    [DataRow(AppRoles.BackupApprover, true)]
    [DataRow(AppRoles.Admin, true)]
    [DataRow(AppRoles.Viewer, false)]
    public async Task EachRolesHomeReadsOnlyWhatItsServicesAllow(string role, bool showsRequestSections)
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = [role], Name = "Ana Lopez" };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var project = inventory.Projects.Projects.Single();
        var dev = inventory.Projects.AddEnvironment(project, "dev", InMemoryInventory.Subscription, "rg-platform-dev", EnvironmentKind.Dev, isProduction: false);
        new RequestSeeds(requests, inventory).Previewed(project, dev, await SignedInUserIdAsync(factory), "sthomeroles01", SeededAt);

        await using var page = await RenderedPage.RenderAsync<Home>(circuit, "/");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Hello, Ana", html);
        Assert.DoesNotContain("couldn't be loaded", html);
        Assert.DoesNotContain("permission", html);
        Assert.AreEqual(showsRequestSections, html.Contains("Waiting for you", StringComparison.Ordinal));
        Assert.AreEqual(showsRequestSections, html.Contains("Recent activity", StringComparison.Ordinal));
        Assert.AreEqual(showsRequestSections, html.Contains("Not submitted", StringComparison.Ordinal), "The person's own draft is labelled through the preview read.");
    }

    [TestMethod]
    public async Task ARequestSubmittedElsewhereAppearsOnAnApproversOpenHomeThroughTheHostsNotifier()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = [AppRoles.Approver] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var approverId = await SignedInUserIdAsync(factory);
        await using var page = await RenderedPage.RenderAsync<Home>(circuit, "/");
        var before = await page.HtmlAsync();

        var dev = inventory.Projects.AddEnvironment(inventory.Projects.Projects.Single(), "dev", InMemoryInventory.Subscription, "rg-platform-dev", EnvironmentKind.Dev, isProduction: false);
        var request = new RequestSeeds(requests, inventory).Submitted(inventory.Projects.Projects.Single(), dev, approverId + 1, "sthomepush01", SeededAt);
        factory.Services.GetRequiredService<IRequestEventPublisher>().PublishRequestChanged(request.Id, request.Version, request.RequesterUserId);
        await page.SettleAsync();
        var after = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Nothing waits for you right now.", before, "Arranged: nothing waited.");
        Assert.Contains($"/requests/{request.Id}", after);
        Assert.DoesNotContain("Nothing waits for you right now.", after);
    }

    // The label's read goes through the preview service and its own authorization, as a Requester's circuit runs it.
    [TestMethod]
    public async Task ARequestersDraftWhosePreviewFailedIsLabelledSoAndTheirOtherDraftNotSubmitted()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = [AppRoles.Requester] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var requesterId = await SignedInUserIdAsync(factory);
        var project = inventory.Projects.Projects.Single();
        var dev = inventory.Projects.AddEnvironment(project, "dev", InMemoryInventory.Subscription, "rg-platform-dev", EnvironmentKind.Dev, isProduction: false);
        var seeds = new RequestSeeds(requests, inventory);
        var previewed = seeds.Previewed(project, dev, requesterId, "sthomedraft01", SeededAt);
        var failed = seeds.PreviewFailed(project, dev, requesterId, "sthomedraft02", SeededAt);

        await using var page = await RenderedPage.RenderAsync<Home>(circuit, "/");
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.DoesNotContain("couldn't be loaded", html);
        Assert.AreEqual(1, Occurrences(html, "Preview failed"));
        Assert.AreEqual(1, Occurrences(html, "Not submitted"));
        int[] order = [At(html, $"/requests/{failed.Id}\""), At(html, "Preview failed"), At(html, $"/requests/{previewed.Id}\""), At(html, "Not submitted")];
        Assert.AreEqual(string.Join(',', order.Order()), string.Join(',', order), "The newer draft comes first, each with its own label.");
    }

    private static int At(string html, string text) => html.IndexOf(text, StringComparison.Ordinal);

    private static int Occurrences(string html, string text) => (html.Length - html.Replace(text, string.Empty, StringComparison.Ordinal).Length) / text.Length;

    private static (InMemoryInventory Inventory, InMemoryRequests Requests) Repositories()
    {
        var inventory = new InMemoryInventory().WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId));
        return (inventory, new InMemoryRequests(inventory.Projects, TimeProvider.System));
    }

    private static WebHostFactory CreateFactory(LocalEntra entra, InMemoryInventory inventory, InMemoryRequests requests) =>
        new(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            requests.ReplaceRepositories(services);
        });

    private async Task<int> SignedInUserIdAsync(WebHostFactory factory) =>
        await factory.Services.GetRequiredService<IUserRepository>().FindByObjectIdAsync(Guid.Parse(LocalEntra.DefaultObjectId), u => u.Id, TestContext.CancellationToken);
}
