using System.Net;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

// My requests and the approval inbox in a circuit of the real host, told by the host's request notifier when a request changed (DOP-133).
[TestClass]
public sealed class RequestListPushTests
{
    private static readonly DateTimeOffset SeededAt = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    // The notifier is a Singleton holding each open page's handler: a page that didn't let go would leak its circuit.
    [TestMethod]
    public async Task AClosedMyRequestsPageLetsGoOfTheNotifier()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var notifier = factory.Services.GetRequiredService<RequestEventNotifier>();
        var before = notifier.SubscriberCount;

        var page = await RenderedPage.RenderAsync<MyRequests>(circuit, "/requests");
        var whileOpen = notifier.SubscriberCount;
        await page.DisposeAsync();

        Assert.AreEqual(before + 1, whileOpen, "The open page listens for request events.");
        Assert.AreEqual(before, notifier.SubscriberCount);
    }

    [TestMethod]
    public async Task AClosedInboxLetsGoOfTheNotifier()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = ["Approver"] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var notifier = factory.Services.GetRequiredService<RequestEventNotifier>();
        var before = notifier.SubscriberCount;

        var page = await RenderedPage.RenderAsync<Approvals>(circuit, "/approvals");
        var whileOpen = notifier.SubscriberCount;
        var html = await page.HtmlAsync();
        await page.DisposeAsync();

        Assert.Contains("Nothing waits for your decision.", html, "Arranged: no request is open beside the list, so only the list listens.");
        Assert.AreEqual(before + 1, whileOpen, "The open inbox listens for request events.");
        Assert.AreEqual(before, notifier.SubscriberCount);
    }

    [TestMethod]
    public async Task AnApprovalHeardFromTheHostsNotifierShowsOnTheOpenMyRequestsPage()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var requesterId = await SignedInUserIdAsync(factory);
        var dev = DevEnvironment(inventory);
        var seeds = new RequestSeeds(requests, inventory);
        var request = seeds.Submitted(inventory.Projects.Projects.Single(), dev, requesterId, "stlistpush01", SeededAt);
        await using var page = await RenderedPage.RenderAsync<MyRequests>(circuit, "/requests");
        var before = await page.HtmlAsync();

        seeds.Approve(request, dev, approverUserId: requesterId + 1, SeededAt.AddMinutes(5));
        factory.Services.GetRequiredService<IRequestEventPublisher>().PublishRequestChanged(request.Id, request.Version, request.RequesterUserId);
        await page.SettleAsync();
        var after = await page.HtmlAsync();

        Assert.Contains("Awaiting approval", before, "Arranged: the request waits for a decision.");
        Assert.Contains("Approved", after);
        Assert.DoesNotContain("Awaiting approval", after);
    }

    [TestMethod]
    public async Task ARequestSubmittedElsewhereAppearsInTheOpenInboxThroughTheHostsNotifier()
    {
        var (inventory, requests) = Repositories();
        using var entra = new LocalEntra { Roles = ["Approver"] };
        await using var factory = CreateFactory(entra, inventory, requests);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var approverId = await SignedInUserIdAsync(factory);
        await using var page = await RenderedPage.RenderAsync<Approvals>(circuit, "/approvals");
        var before = await page.HtmlAsync();

        var request = new RequestSeeds(requests, inventory).Submitted(inventory.Projects.Projects.Single(), DevEnvironment(inventory), approverId + 1, "stlistpush02", SeededAt);
        factory.Services.GetRequiredService<IRequestEventPublisher>().PublishRequestChanged(request.Id, request.Version, request.RequesterUserId);
        await page.SettleAsync();
        var after = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("Nothing waits for your decision.", before, "Arranged: the inbox was empty.");
        Assert.Contains($"/approvals?request={request.Id}", after);
        Assert.DoesNotContain("Nothing waits for your decision.", after);
    }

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

    private static ProjectEnvironment DevEnvironment(InMemoryInventory inventory) =>
        inventory.Projects.AddEnvironment(inventory.Projects.Projects.Single(), "dev", InMemoryInventory.Subscription, "rg-platform-dev", EnvironmentKind.Dev, isProduction: false);

    private async Task<int> SignedInUserIdAsync(WebHostFactory factory) =>
        await factory.Services.GetRequiredService<IUserRepository>().FindByObjectIdAsync(Guid.Parse(LocalEntra.DefaultObjectId), u => u.Id, TestContext.CancellationToken);
}
