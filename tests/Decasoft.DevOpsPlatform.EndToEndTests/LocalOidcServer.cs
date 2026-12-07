using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>tools/LocalOidc on Kestrel, so the browser reaches its user picker and the web host its token endpoint.</summary>
internal sealed class LocalOidcServer : WebApplicationFactory<Tools.LocalOidc.Program>
{
    public LocalOidcServer()
    {
        Port = EndToEnd.FreeLoopbackPort();
        // 127.0.0.1 while the web host is on localhost: two sites, so the form_post back to /signin-oidc is cross-site
        // as it is from Entra, and the correlation and nonce cookies must survive SameSite rules.
        UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://127.0.0.1:{Port}/");

    public string TenantRoot => $"https://127.0.0.1:{Port}/{PlatformHost.TenantId}";

    public string Authority => TenantRoot + "/v2.0";

    public string AuthorizeEndpoint => TenantRoot + "/oauth2/v2.0/authorize";

    public string TokenEndpoint => TenantRoot + "/oauth2/v2.0/token";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("LocalOidc:TenantId", PlatformHost.TenantId);
        builder.UseSetting("LocalOidc:ClientId", PlatformHost.ClientId);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection([new("hostBuilder:reloadConfigOnChange", "false")]));
        return base.CreateHost(builder);
    }
}
