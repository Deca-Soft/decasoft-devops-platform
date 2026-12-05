using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class HttpClientResilienceTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("POST")]
    [DataRow("PUT")]
    [DataRow("PATCH")]
    [DataRow("DELETE")]
    public async Task AFactoryClientDoesNotRetryAnUnsafeMethod(string method)
    {
        var requests = 0;
        await using var factory = new WebHostFactory(configureServices: services =>
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => new UnavailableHandler(() => Interlocked.Increment(ref requests)))));
        using var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient("any-service");

        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("https://service.example.invalid/orders"));
        using var response = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public async Task AFactoryClientRetriesAGet()
    {
        var requests = 0;
        await using var factory = new WebHostFactory(configureServices: services =>
        {
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => new UnavailableHandler(() => Interlocked.Increment(ref requests))));
            services.ConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);
        });
        using var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient("any-service");

        using var response = await client.GetAsync(new Uri("https://service.example.invalid/orders"), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.IsGreaterThan(1, requests);
    }

    private sealed class UnavailableHandler(Action onRequest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
        }
    }
}
