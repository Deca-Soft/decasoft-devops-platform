using System.Globalization;
using System.Net;
using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// HtmlRenderer never runs OnAfterRenderAsync, so each test runs it as Blazor does after the page's first render in a circuit.
[TestClass]
public sealed class InventoryTimeZonePageTests
{
    private const string Resource = "app-visible-only-with-access";
    private const string BuenosAires = "America/UTC/Buenos_Aires";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WhenTheZoneArrivesTheRowsShowInIt()
    {
        var zone = new ArrivingTimeZone(BuenosAires, new TimeZoneRead(BecameKnown: true, FailedWith: null));
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, Member().WithResource(Resource), zone, new LogRecorder());
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;

        await page.InvokeAsync(() => AfterFirstRenderAsync(inventoryPage));
        var html = WebUtility.HtmlDecode(await page.HtmlAsync());

        Assert.Contains("title=\"2026-12-05 10:00:00 UTC\">Dec 5, 07:00</time>", html);
        Assert.DoesNotContain("10:00 UTC</time>", html);
    }

    [TestMethod]
    public async Task AFailedZoneReadIsLoggedWithItsExceptionTypeOnly()
    {
        var log = new LogRecorder();
        var zone = new ArrivingTimeZone(zoneId: null, new TimeZoneRead(BecameKnown: false, FailedWith: "JSDisconnectedException"));
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, Member().WithResource(Resource), zone, log);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;

        await page.InvokeAsync(() => AfterFirstRenderAsync(inventoryPage));

        var line = Assert.ContainsSingle(line => line.EventName == "InventoryTimeZoneReadFailed", log.Lines);
        Assert.AreEqual(LogLevel.Information, line.Level);
        Assert.Contains("JSDisconnectedException", line.Message);
        Assert.IsTrue(line.Values.All(value => value.StartsWith("ErrorType=", StringComparison.Ordinal) || value.StartsWith("{OriginalFormat}=", StringComparison.Ordinal)),
            string.Join(", ", line.Values));
    }

    [TestMethod]
    public async Task AZoneArrivingAfterTheGridWasRefusedReadsNothingMore()
    {
        var log = new LogRecorder();
        var inventory = Member().WithResource(Resource);
        var zone = new ArrivingTimeZone(BuenosAires, new TimeZoneRead(BecameKnown: true, FailedWith: null));
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, inventory, zone, log);
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var userId = int.Parse((await circuit.Authentication.GetAuthenticationStateAsync()).User.FindFirst("platform_user_id")!.Value, CultureInfo.InvariantCulture);
        // The user signs out elsewhere while the grid counts: the grid was rendered, then its read refused.
        inventory.DuringFirstCount = () => factory.Services.GetRequiredService<IBackgroundOperationRunner>()
            .RunAsync<UserSessions>((sessions, ct) => sessions.RevokeAllAsync(userId, SessionEndReason.SignedOut, ct), TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        await using var rendered = page;
        var refusedBefore = Refusals(log);
        Assert.IsGreaterThan(0, refusedBefore, "Arranged: the grid's read was refused.");

        await page.InvokeAsync(() => AfterFirstRenderAsync(inventoryPage));

        Assert.AreEqual(refusedBefore, Refusals(log), "The page stays blocked: no read after the refusal.");
        Assert.Contains("Your session ended. Sign in again.", WebUtility.HtmlDecode(await page.HtmlAsync()));
    }

    [TestMethod]
    public async Task AZoneArrivingAfterThePageClosedReadsNothing()
    {
        var arrival = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inventory = Member().WithResource(Resource);
        var zone = new ArrivingTimeZone(BuenosAires, new TimeZoneRead(BecameKnown: true, FailedWith: null), arrival.Task);
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = CreateFactory(entra, inventory, zone, new LogRecorder());
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var (page, inventoryPage) = await RenderedPage.RenderWithComponentAsync<Inventory>(circuit, "/inventory");
        var afterRender = page.InvokeAsync(() => AfterFirstRenderAsync(inventoryPage));
        var pagesBefore = inventory.PageRequests.Count;

        await page.DisposeAsync();
        arrival.SetResult();
        await afterRender.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

        Assert.HasCount(pagesBefore, inventory.PageRequests, "A closed page reads no page of the grid.");
    }

    private static int Refusals(LogRecorder log) => log.Lines.Count(line => line.EventName == "InventoryRefused");

    private static Task AfterFirstRenderAsync(Inventory page) =>
        (Task)typeof(Inventory).GetMethod("OnAfterRenderAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, [true])!;

    private static InMemoryInventory Member() =>
        new InMemoryInventory().WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId));

    private static WebHostFactory CreateFactory(LocalEntra entra, InMemoryInventory inventory, IUserTimeZone zone, LogRecorder log) =>
        new(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            services.AddSingleton<ILoggerProvider>(log);
            services.RemoveAll<IUserTimeZone>();
            services.AddScoped(_ => zone);
        });

    private sealed class ArrivingTimeZone(string? zoneId, TimeZoneRead read, Task? arrival = null) : IUserTimeZone
    {
        public string? TimeZoneId { get; private set; }

        public async Task<TimeZoneRead> ReadAsync()
        {
            if (arrival is not null)
            {
                await arrival;
            }

            TimeZoneId = zoneId;
            return read;
        }
    }
}
