using System.Net;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>tools/LocalOidc on Kestrel, so the browser reaches its user picker and the web host its token endpoint. Linked into the functional tests.</summary>
internal sealed class LocalOidcServer : WebApplicationFactory<Tools.LocalOidc.Program>
{
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-aaaaaaaaaaaa";

    private readonly TimeProvider _authenticationClock;

    /// <param name="authenticationClock">
    /// The web host's clock, which the provider stamps <c>auth_time</c> with: a step-up verification is as fresh to the host as at the pick.
    /// </param>
    public LocalOidcServer(TimeProvider authenticationClock)
    {
        _authenticationClock = authenticationClock;
        Port = LoopbackPorts.Free();
        // 127.0.0.1 while the web host is on localhost: two sites, so the form_post back to /signin-oidc is cross-site
        // as it is from Entra, and the correlation and nonce cookies must survive SameSite rules.
        UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://127.0.0.1:{Port}/");

    public string TenantRoot => $"https://127.0.0.1:{Port}/{TenantId}";

    public string Authority => TenantRoot + "/v2.0";

    public string AuthorizeEndpoint => TenantRoot + "/oauth2/v2.0/authorize";

    public string TokenEndpoint => TenantRoot + "/oauth2/v2.0/token";

    /// <summary>The settings tools/LocalOidc/README.md gives for running the web app against the provider.</summary>
    public void UseForSignIn(IWebHostBuilder webHost)
    {
        ArgumentNullException.ThrowIfNull(webHost);
        webHost.UseSetting("AzureAd:Instance", string.Empty);
        webHost.UseSetting("AzureAd:TenantId", string.Empty);
        webHost.UseSetting("AzureAd:ClientId", ClientId);
        webHost.UseSetting("AzureAd:Authority", Authority);
        webHost.UseSetting("AzureAd:ClientCredentials:0:SourceType", "ClientSecret");
        webHost.UseSetting("AzureAd:ClientCredentials:0:ClientSecret", "local-oidc");
    }

    /// <summary>
    /// A step-up verification (DOP-43): the page has gone to the provider with prompt=login; picks <paramref name="user"/>, with or
    /// without a second factor, and waits until the browser is back on the web host.
    /// </summary>
    /// <returns>The provider's address the page was sent to.</returns>
    public async Task<string> VerifyAsync(IPage page, Uri hostRoot, string user, bool secondFactor = true)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(hostRoot);
        await page.WaitForURLAsync(url => url.StartsWith(AuthorizeEndpoint + "?", StringComparison.Ordinal));
        var challenge = page.Url;
        if (!secondFactor)
        {
            await page.Locator("input[name='second_factor']").CheckAsync();
        }

        await page.Locator($"button[name='user'][value='{user}']").ClickAsync();
        await page.WaitForURLAsync(url => url.StartsWith(hostRoot.AbsoluteUri, StringComparison.Ordinal) && !url.Contains("/signin-oidc", StringComparison.Ordinal));
        return challenge;
    }

    /// <summary>Opens <paramref name="path"/> on the web host and picks <paramref name="user"/> on the provider's page.</summary>
    public async Task SignInAsync(IPage page, Uri hostRoot, LeakCheck boundary, string user, string path = "inventory")
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(hostRoot);
        ArgumentNullException.ThrowIfNull(boundary);
        var redemptionsBefore = Redemptions(boundary);
        await page.GotoAsync(new Uri(hostRoot, path).AbsoluteUri);
        await page.WaitForURLAsync(url => url.StartsWith(AuthorizeEndpoint + "?", StringComparison.Ordinal));
        // The provider's picker is not a platform page, so it has no test IDs; its buttons are named by the user key.
        await page.Locator($"button[name='user'][value='{user}']").ClickAsync();
        await page.WaitForURLAsync(url => url.StartsWith(hostRoot.AbsoluteUri, StringComparison.Ordinal) && !url.Contains("/signin-oidc", StringComparison.Ordinal));
        Assert.AreEqual(
            redemptionsBefore + 1,
            Redemptions(boundary),
            "One code redemption per sign-in through the provider-only handler; none means MSAL bypassed it and the leak check saw none of MSAL's calls.");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("LocalOidc:TenantId", TenantId);
        builder.UseSetting("LocalOidc:ClientId", ClientId);
        builder.ConfigureTestServices(services => services.AddKeyedSingleton("authentication", _authenticationClock));
    }

    protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(NoConfigFileWatch.On(builder));

    private int Redemptions(LeakCheck boundary) => boundary.ProviderCalls.Count(uri => uri.GetLeftPart(UriPartial.Path) == TokenEndpoint);
}
