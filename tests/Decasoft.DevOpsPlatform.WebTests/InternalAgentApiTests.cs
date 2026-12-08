using System.Net;
using System.Net.Http.Headers;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.WebTests;

[TestClass]
public sealed class InternalAgentApiTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("the app ID URI as audience", HttpStatusCode.Unauthorized)]
    [DataRow("a v1 token for the app ID URI", HttpStatusCode.Unauthorized)]
    [DataRow("another audience", HttpStatusCode.Unauthorized)]
    [DataRow("another tenant's issuer", HttpStatusCode.Unauthorized)]
    [DataRow("another caller", HttpStatusCode.Forbidden)]
    [DataRow("no catalog role", HttpStatusCode.Forbidden)]
    [DataRow("another role", HttpStatusCode.Forbidden)]
    [DataRow("a delegated token", HttpStatusCode.Forbidden)]
    [DataRow("no token type", HttpStatusCode.Forbidden)]
    [DataRow("two token types", HttpStatusCode.Forbidden)]
    [DataRow("a development caller token", HttpStatusCode.Unauthorized)]
    [DataRow("an unsigned token", HttpStatusCode.Unauthorized)]
    public async Task InProductionTheApiRefusesEveryTokenButTheAgentsHosts(string route, HttpStatusCode expected)
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();
        var issuer = InternalAgentHost.Issuer;
        var audience = InternalAgentHost.ClientId;
        var claims = InternalAgentHost.AppClaims();
        switch (route)
        {
            case "the app ID URI as audience":
                audience = "api://" + InternalAgentHost.ClientId;
                break;
            case "a v1 token for the app ID URI":
                issuer = "https://sts.windows.net/" + WebHostFactory.TenantId + "/";
                audience = "api://" + InternalAgentHost.ClientId;
                claims["ver"] = "1.0";
                claims["appid"] = claims["azp"];
                claims.Remove("azp");
                break;
            case "another audience":
                audience = "00000003-0000-0000-c000-000000000000";
                break;
            case "another tenant's issuer":
                issuer = WebHostFactory.LoginHost + InternalAgentHost.OtherTenantId + "/v2.0";
                claims["tid"] = InternalAgentHost.OtherTenantId;
                break;
            case "another caller":
                claims["oid"] = "9f4a1b6c-3d5e-4f7a-8b9c-0d1e2f3a4b5c";
                claims["sub"] = claims["oid"];
                break;
            case "no catalog role":
                claims.Remove("roles");
                claims["scp"] = "Agents.DevCaller";
                break;
            case "another role":
                claims["roles"] = new[] { "Agents.Other" };
                break;
            case "a delegated token":
                claims["idtyp"] = "user";
                break;
            case "no token type":
                claims.Remove("idtyp");
                break;
            case "two token types":
                claims["idtyp"] = new[] { "app", "user" };
                break;
            case "a development caller token":
                audience = InternalAgentHost.DevelopmentClientId;
                claims = InternalAgentHost.DeveloperClaims();
                break;
            default:
                break;
        }

        var token = entra.CreateAccessToken(issuer, audience, claims);
        if (route == "an unsigned token")
        {
            token = token[..(token.LastIndexOf('.') + 1)];
        }

        using var response = await GetPingAsync(client, token);

        await AssertBareRefusalAsync(response, expected, route);
    }

    [TestMethod]
    public async Task InProductionTheApiAcceptsTheAgentsHostsAppToken()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();

        using var response = await GetPingAsync(client, entra.CreateAccessToken(InternalAgentHost.Issuer, InternalAgentHost.ClientId, InternalAgentHost.AppClaims()));

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        Assert.IsEmpty(await response.Content.ReadAsByteArrayAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task ACallWithoutATokenGetsABareChallenge()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();

        using var response = await GetPingAsync(client, token: null);

        await AssertBareRefusalAsync(response, HttpStatusCode.Unauthorized, "no token");
        Assert.AreEqual("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [TestMethod]
    public async Task ASessionCookieAloneDoesNotReachTheApi()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra, useCookieSignIn: true);
        using var client = factory.CreateHttpsClient();
        using (var signIn = await client.GetAsync(new Uri(CookieSignInStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken))
        {
            signIn.EnsureSuccessStatusCode();
        }

        using (var page = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken))
        {
            Assert.AreEqual(HttpStatusCode.OK, page.StatusCode, "the cookie must be a valid session for this test to mean anything");
        }

        using var response = await GetPingAsync(client, token: null);

        await AssertBareRefusalAsync(response, HttpStatusCode.Unauthorized, "a session cookie");
    }

    [TestMethod]
    public async Task TheAgentsHostsTokenSignsNobodyInOnAPage()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();
        using var anonymous = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/inventory", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", entra.CreateAccessToken(InternalAgentHost.Issuer, InternalAgentHost.ClientId, InternalAgentHost.AppClaims()));

        using var withToken = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.AreEqual(anonymous.StatusCode, withToken.StatusCode);
        Assert.StartsWith(WebHostFactory.LoginHost + WebHostFactory.TenantId + "/oauth2/v2.0/authorize?", withToken.Headers.Location!.AbsoluteUri);
    }

    [TestMethod]
    [DataRow("no token type")]
    [DataRow("a user token type")]
    public async Task InDevelopmentTheApiAcceptsTheListedDeveloperThroughAzureCli(string route)
    {
        using var entra = new LocalEntra();
        await using var factory = DevelopmentHost(entra);
        using var client = factory.CreateHttpsClient();
        var claims = InternalAgentHost.DeveloperClaims();
        if (route == "a user token type")
        {
            claims["idtyp"] = "user";
        }

        using var response = await GetPingAsync(client, entra.CreateAccessToken(InternalAgentHost.Issuer, InternalAgentHost.DevelopmentClientId, claims));

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
    }

    [TestMethod]
    [DataRow("an unlisted caller", HttpStatusCode.Forbidden)]
    [DataRow("another scope", HttpStatusCode.Forbidden)]
    [DataRow("the scope among others", HttpStatusCode.NoContent)]
    [DataRow("no scope", HttpStatusCode.Unauthorized)]
    [DataRow("another client", HttpStatusCode.Forbidden)]
    [DataRow("an app token type", HttpStatusCode.Forbidden)]
    [DataRow("the production registration as audience", HttpStatusCode.Unauthorized)]
    [DataRow("the Agents host's app token", HttpStatusCode.Unauthorized)]
    public async Task InDevelopmentTheApiRefusesEveryOtherDeveloperToken(string route, HttpStatusCode expected)
    {
        using var entra = new LocalEntra();
        await using var factory = DevelopmentHost(entra);
        using var client = factory.CreateHttpsClient();
        var audience = InternalAgentHost.DevelopmentClientId;
        var claims = InternalAgentHost.DeveloperClaims();
        switch (route)
        {
            case "an unlisted caller":
                claims["oid"] = "9f4a1b6c-3d5e-4f7a-8b9c-0d1e2f3a4b5c";
                break;
            case "another scope":
                claims["scp"] = "Agents.DevCallerX";
                break;
            case "the scope among others":
                claims["scp"] = "User.Read Agents.DevCaller";
                break;
            case "no scope":
                claims.Remove("scp");
                break;
            case "another client":
                claims["azp"] = "1950a258-227b-4e31-a9cf-717495945fc2";
                break;
            case "an app token type":
                claims["idtyp"] = "app";
                break;
            case "the production registration as audience":
                audience = InternalAgentHost.ClientId;
                break;
            default:
                audience = InternalAgentHost.ClientId;
                claims = InternalAgentHost.AppClaims();
                break;
        }

        using var response = await GetPingAsync(client, entra.CreateAccessToken(InternalAgentHost.Issuer, audience, claims));

        if (expected == HttpStatusCode.NoContent)
        {
            Assert.AreEqual(expected, response.StatusCode, route);
        }
        else
        {
            await AssertBareRefusalAsync(response, expected, route);
        }
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Development")]
    public async Task WithoutTheInternalApiSettingTheRouteIsABareNotFound(string environment)
    {
        using var entra = new LocalEntra();
        await using var factory = new WebHostFactory(environment, internalAgentKeys: entra);
        using var client = factory.CreateHttpsClient();

        using var response = await GetPingAsync(client, entra.CreateAccessToken(InternalAgentHost.Issuer, InternalAgentHost.ClientId, InternalAgentHost.AppClaims()));

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.IsNull(response.Headers.Location);
        Assert.IsEmpty(await response.Content.ReadAsByteArrayAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AnUnmappedInternalRouteIsABareNotFound()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/internal/v1/agent/other", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.IsNull(response.Headers.Location);
        Assert.IsEmpty(await response.Content.ReadAsByteArrayAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task WithTheInternalApiASessionStillOpensPages()
    {
        using var entra = new LocalEntra();
        await using var factory = ProductionHost(entra, useCookieSignIn: true);
        using var client = factory.CreateHttpsClient();
        using (var signIn = await client.GetAsync(new Uri(CookieSignInStartupFilter.Path, UriKind.Relative), TestContext.CancellationToken))
        {
            signIn.EnsureSuccessStatusCode();
        }

        using var page = await client.GetAsync(new Uri("/inventory", UriKind.Relative), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheDefaultAndFallbackPoliciesStillNeedAnAppRoleAndNameNoScheme(bool internalApi)
    {
        using var entra = new LocalEntra();
        using var factory = internalApi ? ProductionHost(entra) : new WebHostFactory("Production", internalAgentKeys: entra);
        using var client = factory.CreateHttpsClient();

        var options = factory.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        foreach (var policy in new[] { options.DefaultPolicy, options.FallbackPolicy! })
        {
            Assert.IsEmpty(policy.AuthenticationSchemes);
            Assert.ContainsSingle(policy.Requirements.OfType<DenyAnonymousAuthorizationRequirement>());
            var roles = policy.Requirements.OfType<RolesAuthorizationRequirement>().Single();
            CollectionAssert.AreEquivalent(AppRoles.All.ToList(), roles.AllowedRoles.ToList());
        }
    }

    [TestMethod]
    public void EveryInternalEndpointRequiresTheCallerPolicyAloneAndNoOtherEndpointUsesIt()
    {
        using var entra = new LocalEntra();
        using var factory = ProductionHost(entra);
        using var client = factory.CreateHttpsClient();

        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        var internalEndpoints = endpoints.Where(endpoint => IsInternal(endpoint.RoutePattern.RawText)).ToList();
        Assert.IsNotEmpty(internalEndpoints);
        foreach (var endpoint in internalEndpoints)
        {
            var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.ContainsSingle(authorize, endpoint.DisplayName);
            Assert.AreEqual(InternalAgentHost.PolicyName, authorize[0].Policy, endpoint.DisplayName);
            Assert.IsNull(authorize[0].Roles, endpoint.DisplayName);
            Assert.IsNull(authorize[0].AuthenticationSchemes, endpoint.DisplayName);
            Assert.IsEmpty(endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>(), endpoint.DisplayName);
            Assert.IsEmpty(endpoint.Metadata.GetOrderedMetadata<IAllowAnonymous>(), endpoint.DisplayName);
        }

        foreach (var endpoint in endpoints.Where(endpoint => !IsInternal(endpoint.RoutePattern.RawText)))
        {
            Assert.IsFalse(
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == InternalAgentHost.PolicyName),
                endpoint.DisplayName);
        }
    }

    internal static WebHostFactory ProductionHost(LocalEntra entra, bool useCookieSignIn = false) =>
        new("Production", internalAgentKeys: entra, useCookieSignIn: useCookieSignIn, settings: InternalAgentHost.ProductionSettings());

    private static WebHostFactory DevelopmentHost(LocalEntra entra) =>
        new("Development", internalAgentKeys: entra, settings: InternalAgentHost.DevelopmentSettings());

    private static bool IsInternal(string? pattern) =>
        pattern is not null && ("/" + pattern.TrimStart('/')).StartsWith("/internal", StringComparison.OrdinalIgnoreCase);

    private async Task<HttpResponseMessage> GetPingAsync(HttpClient client, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(InternalAgentHost.PingPath, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, TestContext.CancellationToken);
    }

    private async Task AssertBareRefusalAsync(HttpResponseMessage response, HttpStatusCode expected, string route)
    {
        Assert.AreEqual(expected, response.StatusCode, route);
        Assert.IsNull(response.Headers.Location, route);
        Assert.IsEmpty(await response.Content.ReadAsByteArrayAsync(TestContext.CancellationToken), route);
        foreach (var challenge in response.Headers.WwwAuthenticate)
        {
            Assert.DoesNotContain("error_description", challenge.ToString(), route);
        }
    }
}
