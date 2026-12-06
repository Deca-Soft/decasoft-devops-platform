using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class AnonymousEndpointTests
{
    private static readonly string[] AnonymousPages = ["/Error", "/access-denied", "/not-found", "/sign-in-failed", "/signed-out"];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task OnlyTheListedPagesAndTheStaticAssetsAllowAnonymousAccess()
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();

        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var anonymousNonAssets = endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Where(endpoint => endpoint.Metadata.GetMetadata<StaticAssetDescriptor>() is null)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var protectedAssets = endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<StaticAssetDescriptor>() is not null)
            .Count(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null);

        CollectionAssert.AreEqual(AnonymousPages.Order(StringComparer.Ordinal).ToArray(), anonymousNonAssets);
        Assert.AreEqual(0, protectedAssets);
    }

    [TestMethod]
    [DataRow("/Error")]
    [DataRow("/access-denied")]
    [DataRow("/not-found")]
    [DataRow("/sign-in-failed")]
    [DataRow("/signed-out")]
    [DataRow("/app.css")]
    [DataRow("/_framework/blazor.web.js")]
    public async Task AnAnonymousEndpointAnswersWithoutASession(string path)
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [TestMethod]
    [DataRow("GET", "/")]
    [DataRow("GET", "/inventory")]
    [DataRow("GET", "/does-not-exist")]
    [DataRow("POST", "/_blazor/negotiate?negotiateVersion=1")]
    [DataRow("POST", "/authentication/sign-out")]
    public async Task AnyOtherEndpointRedirectsToSignInWithoutASession(string method, string path)
    {
        await using var factory = new WebHostFactory();
        using var client = factory.CreateHttpsClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));

        using var response = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            response.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    [DataRow("/health")]
    [DataRow("/alive")]
    public async Task HealthEndpointsMappedInDevelopmentRedirectToSignInWithoutASession(string path)
    {
        await using var factory = new WebHostFactory("Development");
        using var client = factory.CreateHttpsClient();
        var mapped = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Any(endpoint => endpoint.RoutePattern.RawText == path);

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.CancellationToken);

        Assert.IsTrue(mapped, $"{path} is not mapped in Development, so this test would prove nothing.");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(
            WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?",
            response.Headers.Location!.AbsoluteUri);
    }
}
