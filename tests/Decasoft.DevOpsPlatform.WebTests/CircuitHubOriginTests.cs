using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

// CORS does not cover WebSockets, so a page on another site could open a circuit with the user's cookie.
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
    [DataRow("")]
    public void TheHostRefusesToStartWithAnAllowedOriginThatIsNotAnHttpsOrigin(string origin)
    {
        using var factory = new WebHostFactory("Production", allowedHubOrigin: origin);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateHttpsClient());

        Assert.Contains("CircuitHub:AllowedOrigins", exception.Message);
    }

    private async Task<HttpResponseMessage> NegotiateAsync(HttpClient client, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/_blazor/negotiate?negotiateVersion=1", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Origin", origin);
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
}
