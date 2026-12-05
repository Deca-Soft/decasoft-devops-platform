using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>tools/LocalOidc on Kestrel, so the browser reaches its user picker and the web host its token endpoint.</summary>
internal sealed class LocalOidcServer : WebApplicationFactory<Tools.LocalOidc.Program>
{
    public LocalOidcServer()
    {
        Port = EndToEnd.FreeLoopbackPort();
        UseKestrel(kestrel => kestrel.ListenLocalhost(Port, listen => listen.UseHttps()));
    }

    public int Port { get; }

    public Uri Root => new($"https://localhost:{Port}/");

    public string TenantRoot => $"https://localhost:{Port}/{PlatformHost.TenantId}";

    public string Authority => TenantRoot + "/v2.0";

    public string AuthorizeEndpoint => TenantRoot + "/oauth2/v2.0/authorize";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("LocalOidc:TenantId", PlatformHost.TenantId);
        builder.UseSetting("LocalOidc:ClientId", PlatformHost.ClientId);
    }
}
