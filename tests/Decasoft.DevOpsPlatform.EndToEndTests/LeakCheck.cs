using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Identity.Web;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// Keeps a web host under test on this machine and says when it tried to leave: backchannel calls go to the local provider
/// only, and the Azure ports are <see cref="RefusedAzure"/> unless a test replaces one. Linked into the functional tests.
/// </summary>
internal sealed class LeakCheck
{
    private const string ProviderClientName = "local-oidc";

    /// <summary>Calls the web host tried to make to any host but the provider; they fail instead of leaving the machine.</summary>
    public ConcurrentQueue<Uri?> RefusedCalls { get; } = new();

    /// <summary>Calls let through to the provider: proof the backchannel clients go through the handler at all.</summary>
    public ConcurrentQueue<Uri> ProviderCalls { get; } = new();

    public RefusedAzure Azure { get; } = new();

    /// <summary>How many calls were refused so far, to look only at those that come after.</summary>
    public (int Refused, int Azure) Mark => (RefusedCalls.Count, Azure.Calls.Count);

    /// <summary>Empty when the host stayed on this machine: no call outside the provider and none to an Azure port.</summary>
    /// <param name="since">A <see cref="Mark"/>: only the calls after it count.</param>
    public string Leaks((int Refused, int Azure) since = default) => LeaksAfter(since).Leaks;

    /// <summary>As <see cref="Leaks"/>, with the mark to pass next time: a call is counted once, by the next look after it.</summary>
    public (string Leaks, (int Refused, int Azure) Mark) LeaksAfter((int Refused, int Azure) since)
    {
        var refused = RefusedCalls.ToArray();
        var azure = Azure.Calls.ToArray();
        var leaks = string.Join(
            Environment.NewLine,
            refused.Skip(since.Refused).Select(uri => "HTTP call refused: " + uri).Concat(azure.Skip(since.Azure).Select(port => "Azure port called: " + port)));
        return (leaks, (refused.Length, azure.Length));
    }

    /// <summary>Settings that would let the host reach Azure or a telemetry collector, whatever the machine's environment says.</summary>
    public static string UnsafeSettings(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var unsafeSettings = new List<string>();
        if (configuration["Azure:Credential"] != "None")
        {
            unsafeSettings.Add("Azure:Credential is '" + configuration["Azure:Credential"] + "', not None");
        }

        if (!string.IsNullOrEmpty(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            unsafeSettings.Add("OTEL_EXPORTER_OTLP_ENDPOINT is set");
        }

        return string.Join(Environment.NewLine, unsafeSettings);
    }

    /// <summary>The three backchannel clients of the sign-in reach the provider and nothing else.</summary>
    public void KeepBackchannelOnProvider(IServiceCollection services, Uri providerRoot)
    {
        services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            options.BackchannelHttpHandler = CreateProviderHandler(providerRoot));
        // Without a name the issuer check uses IdentityModel's own HttpClient instead of the factory.
        services.Configure<AadIssuerValidatorOptions>(options => options.HttpClientName = ProviderClientName);
        // Only the network under the factory clients: MSAL keeps the web host's own IMsalHttpClientFactory and its handlers.
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => CreateProviderHandler(providerRoot)));
    }

    // The provider is on Kestrel, so the backchannel is real loopback https checked against the trusted development certificate.
    private ProviderOnlyHandler CreateProviderHandler(Uri providerRoot) =>
        new(providerRoot, RefusedCalls, ProviderCalls) { InnerHandler = new SocketsHttpHandler() };
}
