using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// CORS does not cover WebSockets. SameSite=Lax keeps the cookie from other sites, not from another origin of the same site
// (a sibling subdomain) nor from a browser that ignores SameSite; the hub refuses those itself.
[TestClass]
public sealed class CircuitHubOriginTests
{
    private const string AppOrigin = "https://localhost";
    private const string ForeignOrigin = "https://attacker.example.invalid";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(ForeignOrigin)]
    [DataRow("http://localhost")]
    [DataRow("https://localhost:8443")]
    [DataRow("null")]
    [DataRow("not an origin")]
    public async Task ANegotiateFromAnotherOriginIsRefused(string origin)
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        using var negotiate = await NegotiateAsync(client, origin);

        Assert.AreEqual(HttpStatusCode.Forbidden, negotiate.StatusCode);
    }

    [TestMethod]
    public async Task AWebSocketHandshakeFromAnotherOriginIsRefused()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();
        var connectionToken = await ConnectionTokenAsync(client, AppOrigin);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectAsync(factory, connectionToken, ForeignOrigin));

        Assert.Contains("403", error.Message);
    }

    [TestMethod]
    public async Task ANegotiateAndAWebSocketHandshakeFromTheAppsOwnOriginAreAccepted()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        var connectionToken = await ConnectionTokenAsync(client, AppOrigin);
        using var socket = await ConnectAsync(factory, connectionToken, AppOrigin);

        Assert.AreEqual(WebSocketState.Open, socket.State);
    }

    // Origin is case-insensitive in scheme and host, so the browser's own spelling is the same origin.
    [TestMethod]
    public async Task ANegotiateFromTheAppsOwnOriginInOtherCaseIsAccepted()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        using var negotiate = await NegotiateAsync(client, "HTTPS://LocalHost");

        Assert.AreEqual(HttpStatusCode.OK, negotiate.StatusCode);
    }

    [TestMethod]
    public async Task ARefusedHubRequestLeavesOneWarningWithoutTheOrigin()
    {
        var log = new LogRecorder();
        await using var factory = new WebHostFactory(useTestAuthentication: true, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();

        using var negotiate = await NegotiateAsync(client, ForeignOrigin);

        Assert.AreEqual(HttpStatusCode.Forbidden, negotiate.StatusCode);
        var warning = Assert.ContainsSingle(log.WarningsFromTheApp);
        Assert.AreEqual("CircuitHubOriginRefused", warning.EventName);
        Assert.AreEqual(LogLevel.Warning, warning.Level);
        foreach (var line in log.Lines)
        {
            Assert.DoesNotContain("attacker.example.invalid", line.Everything, $"{line.Category} logged the refused origin.");
        }
    }

    // Outside Testing no test sign-in is allowed, so the own origin shows by reaching the sign-in challenge; the E2E tests open real circuits this way.
    [TestMethod]
    public async Task InDevelopmentWithoutAllowedOriginsTheRequestsOwnOriginReachesSignInAndAnotherIsRefused()
    {
        await using var factory = new WebHostFactory("Development", allowedHubOrigin: null);
        using var client = factory.CreateHttpsClient();

        using var own = await NegotiateAsync(client, AppOrigin);
        using var foreign = await NegotiateAsync(client, "https://localhost:8443");

        Assert.AreEqual(HttpStatusCode.Redirect, own.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost, own.Headers.Location!.AbsoluteUri);
        Assert.AreEqual(HttpStatusCode.Forbidden, foreign.StatusCode);
    }

    [TestMethod]
    [DataRow("Testing")]
    [DataRow("Production")]
    public void TheHostRefusesToStartOutsideDevelopmentWithoutAllowedOrigins(string environment)
    {
        using var factory = new WebHostFactory(environment, allowedHubOrigin: null);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins", exception.Message);
    }

    [TestMethod]
    [DataRow("http://app.example.invalid")]
    [DataRow("https://app.example.invalid/path")]
    [DataRow("https://app.example.invalid?query=1")]
    [DataRow("https://user@app.example.invalid")]
    [DataRow("https://*.example.invalid")]
    [DataRow("app.example.invalid")]
    public void TheHostRefusesToStartWithAnAllowedOriginThatIsNotAnHttpsOrigin(string origin)
    {
        using var factory = new WebHostFactory("Production", allowedHubOrigin: origin);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins:0 must be an https origin", exception.Message);
    }

    [TestMethod]
    public void TheHostRefusesToStartWithAnEmptyAllowedOrigin()
    {
        using var factory = new WebHostFactory("Production", allowedHubOrigin: string.Empty);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins:0 is empty", exception.Message);
    }

    // Browsers leave the default port out of Origin, so the entry would never match.
    [TestMethod]
    public void TheHostRefusesToStartWithAnAllowedOriginNamingTheDefaultPortAndSaysToLeaveItOut()
    {
        using var factory = new WebHostFactory("Production", allowedHubOrigin: "https://app.example.invalid:443");

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins:0 names the default port 443: write https://app.example.invalid", exception.Message);
    }

    // Browsers send an internationalized host in its punycode form, so the Unicode entry would never match.
    [TestMethod]
    public void TheHostRefusesToStartWithANonAsciiAllowedOriginAndGivesItsPunycodeForm()
    {
        using var factory = new WebHostFactory("Production", allowedHubOrigin: "https://bücher.example");

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins:0 is not ASCII: write https://xn--bcher-kva.example", exception.Message);
    }

    [TestMethod]
    public async Task ANegotiateFromAnAllowedPunycodeOriginIsAccepted()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true, allowedHubOrigin: "https://xn--bcher-kva.example");
        using var client = factory.CreateHttpsClient();

        using var negotiate = await NegotiateAsync(client, "https://xn--bcher-kva.example");

        Assert.AreEqual(HttpStatusCode.OK, negotiate.StatusCode);
    }

    [TestMethod]
    public async Task ARequestWithTwoOriginHeadersIsRefusedEvenWhenBothAreAllowed()
    {
        await using var factory = new WebHostFactory(useTestAuthentication: true);
        using var client = factory.CreateHttpsClient();

        using var negotiate = await NegotiateAsync(client, AppOrigin, AppOrigin);

        Assert.AreEqual(HttpStatusCode.Forbidden, negotiate.StatusCode);
    }

    [TestMethod]
    public async Task EveryOriginOfATwoEntryListIsAcceptedAndNoOther()
    {
        await using var factory = new WebHostFactory(
            useTestAuthentication: true,
            settings: new Dictionary<string, string> { ["CircuitHub:AllowedOrigins:1"] = "https://second.example.invalid" });
        using var client = factory.CreateHttpsClient();

        using var first = await NegotiateAsync(client, AppOrigin);
        using var second = await NegotiateAsync(client, "https://second.example.invalid");
        using var other = await NegotiateAsync(client, "https://third.example.invalid");

        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, second.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, other.StatusCode);
    }

    [TestMethod]
    public async Task InDevelopmentAConfiguredListTurnsTheOwnOriginFallbackOff()
    {
        await using var factory = new WebHostFactory("Development", allowedHubOrigin: "https://app.example.invalid");
        using var client = factory.CreateHttpsClient();

        using var own = await NegotiateAsync(client, AppOrigin);

        Assert.AreEqual(HttpStatusCode.Forbidden, own.StatusCode);
    }

    [TestMethod]
    public async Task RefusalsLeaveAtMostOneWarningAMinuteCountingTheOnesInBetween()
    {
        var log = new LogRecorder();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-07T10:00:00Z", CultureInfo.InvariantCulture));
        await using var factory = new WebHostFactory(
            useTestAuthentication: true, timeProvider: time, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();

        for (var i = 0; i < 3; i++)
        {
            using var refused = await NegotiateAsync(client, ForeignOrigin);
        }

        var afterThree = log.WarningsFromTheApp.Count;
        time.Advance(TimeSpan.FromMinutes(1));
        using var later = await NegotiateAsync(client, ForeignOrigin);

        Assert.AreEqual(1, afterThree);
        Assert.HasCount(2, log.WarningsFromTheApp);
        Assert.Contains("RefusedSinceLastWarning=0", log.WarningsFromTheApp[0].Values);
        Assert.Contains("RefusedSinceLastWarning=2", log.WarningsFromTheApp[1].Values);
    }

    [TestMethod]
    public async Task AWallClockSetBackDoesNotSilenceTheNextMinutesWarning()
    {
        var log = new LogRecorder();
        var time = new WallClockSetBack(new FakeTimeProvider(DateTimeOffset.Parse("2026-12-07T10:00:00Z", CultureInfo.InvariantCulture)));
        await using var factory = new WebHostFactory(
            useTestAuthentication: true, timeProvider: time, configureServices: services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateHttpsClient();
        using var first = await NegotiateAsync(client, ForeignOrigin);

        time.SetBackBy = TimeSpan.FromHours(1);
        time.Fake.Advance(TimeSpan.FromMinutes(1));
        using var later = await NegotiateAsync(client, ForeignOrigin);

        Assert.HasCount(2, log.WarningsFromTheApp);
    }

    private async Task<HttpResponseMessage> NegotiateAsync(HttpClient client, params string[] origins)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/_blazor/negotiate?negotiateVersion=1", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Origin", origins);
        return await client.SendAsync(request, TestContext.CancellationToken);
    }

    private async Task<string> ConnectionTokenAsync(HttpClient client, string origin)
    {
        using var negotiate = await NegotiateAsync(client, origin);
        Assert.AreEqual(HttpStatusCode.OK, negotiate.StatusCode);
        using var json = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync(TestContext.CancellationToken));
        return json.RootElement.GetProperty("connectionToken").GetString()!;
    }

    private Task<WebSocket> ConnectAsync(WebHostFactory factory, string connectionToken, string origin)
    {
        var sockets = factory.Server.CreateWebSocketClient();
        sockets.ConfigureRequest = request => request.Headers.Origin = origin;
        return sockets.ConnectAsync(new Uri("wss://localhost/_blazor?id=" + Uri.EscapeDataString(connectionToken)), TestContext.CancellationToken);
    }

    // FakeTimeProvider refuses to move back; this moves only the wall clock back, as a clock correction does, while timestamps go on.
    private sealed class WallClockSetBack(FakeTimeProvider fake) : TimeProvider
    {
        public FakeTimeProvider Fake { get; } = fake;

        public TimeSpan SetBackBy { get; set; }

        public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow() - SetBackBy;

        public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

        public override long TimestampFrequency => Fake.TimestampFrequency;

        public override long GetTimestamp() => Fake.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            Fake.CreateTimer(callback, state, dueTime, period);
    }
}
