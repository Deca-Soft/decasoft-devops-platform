using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.TestAuth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.WebTests;

internal sealed class WebHostFactory(
    string environment = WebHostFactory.TestingEnvironment,
    bool useTestAuthentication = false,
    bool useCookieSignIn = false,
    IReadOnlyList<string>? testRoles = null,
    Action<IDictionary<string, string>>? editAzureAd = null,
    LocalEntra? localEntra = null,
    string? sqlConnectionString = null,
    TimeProvider? timeProvider = null,
    IReadOnlyDictionary<string, string>? settings = null,
    ISignInAuthority? signInAuthority = null,
    Action<IServiceCollection>? configureServices = null,
    IServiceProviderFactory<IServiceCollection>? serviceProviderFactory = null,
    bool useGraphDirectory = false,
    string? allowedHubOrigin = "https://localhost",
    LocalEntra? internalAgentKeys = null) : WebApplicationFactory<Program>
{
    public const string TestingEnvironment = "Testing";
    public const string TenantId = "11111111-2222-3333-4444-555555555555";
    public const string ClientId = "66666666-7777-8888-9999-aaaaaaaaaaaa";
    public const string LoginHost = "https://login.microsoftonline.com/";
    public const string ServicePrincipalId = "5a1f0c3e-7b2d-4e8f-9a6c-1d2e3f4a5b6c";
    public const string InternalAgentScheme = "InternalAgent";

    public HttpClient CreateHttpsClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost"),
    });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseStaticWebAssets();
        // Microsoft.Identity.Web gives IdentityModel's static logger the loggers of the last host it configured; after that host
        // is disposed, its Windows event log provider throws inside another test's sign-in.
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:platformdb", sqlConnectionString ?? "Server=unused.invalid;Database=unused;Integrated Security=true");
        builder.UseSetting("EntraCheck:ServicePrincipalId", ServicePrincipalId);
        // The check needs a credential in the sign-in tenant; no certificate has this thumbprint, so building it fails and no call reaches Azure.
        builder.UseSetting("Azure:Credential", "CertificateFromUserStore");
        builder.UseSetting("Azure:TenantId", TenantId);
        builder.UseSetting("Azure:ClientId", "00000000-0000-0000-0000-0000000000c1");
        builder.UseSetting("Azure:CertificateThumbprint", "0000000000000000000000000000000000000000");
        // Outside Development previews need their own identity; a managed identity is only built when a preview runs, and none runs here.
        builder.UseSetting("Azure:Preview:Credential", "ManagedIdentity");
        builder.UseSetting("Azure:Preview:ClientId", "00000000-0000-0000-0000-0000000000c2");
        if (allowedHubOrigin is not null)
        {
            builder.UseSetting("CircuitHub:AllowedOrigins:0", allowedHubOrigin);
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        var azureAd = new Dictionary<string, string>
        {
            ["AzureAd:Instance"] = LoginHost,
            ["AzureAd:TenantId"] = TenantId,
            ["AzureAd:ClientId"] = ClientId,
            ["AzureAd:CallbackPath"] = "/signin-oidc",
            ["AzureAd:SignedOutCallbackPath"] = "/signout-callback-oidc",
            ["AzureAd:ClientCredentials:0:SourceType"] = "StoreWithDistinguishedName",
            ["AzureAd:ClientCredentials:0:CertificateStorePath"] = "CurrentUser/My",
            ["AzureAd:ClientCredentials:0:CertificateDistinguishedName"] = "CN=DevopsApp-local-dev",
        };
        signInAuthority?.EditAzureAd(azureAd);
        editAzureAd?.Invoke(azureAd);
        foreach (var (key, value) in azureAd)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            RemoveHostedJobs(services);
            if (signInAuthority is null)
            {
                services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, UseStaticEntraMetadata);
            }
            else
            {
                signInAuthority.ConfigureServices(services);
            }

            // Without InternalAgent:ClientId no scheme of this name is built, and this never runs.
            services.PostConfigure<JwtBearerOptions>(InternalAgentScheme, options =>
                options.ConfigurationManager = StaticEntraMetadata(options.Authority!.TrimEnd('/'), internalAgentKeys));
            services.AddTransient<IStartupFilter, ClaimsEchoStartupFilter>();

            if (!useGraphDirectory)
            {
                // No call leaves for Microsoft Graph; tests of the check replace this through configureServices.
                services.RemoveAll<IEntraDirectory>();
                services.AddSingleton<IEntraDirectory>(new EntitledEntraDirectory());
            }

            if (sqlConnectionString is null)
            {
                // No database behind this host, so sign-in registers users in memory; the SQL-backed host runs in the LocalOnly tests.
                services.RemoveAll<IUserRepository>();
                services.AddSingleton<IUserRepository>(new InMemoryUserRepository());
            }

            if (timeProvider is not null)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
            }

            if (useTestAuthentication)
            {
                services.AddTestAuthentication(testRoles);
            }

            if (useCookieSignIn)
            {
                services.AddTransient<IStartupFilter, CookieSignInStartupFilter>();
            }

            configureServices?.Invoke(services);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        NoConfigFileWatch.On(builder);
        if (serviceProviderFactory is not null)
        {
            builder.UseServiceProviderFactory(serviceProviderFactory);
        }

        // base.CreateHost without its Kestrel-only step; a host Program refuses after Build never reaches the factory's Dispose.
        var host = builder.Build();
        try
        {
            host.Start();
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    // The jobs stay registered, so their triggers resolve; a test that needs a job's loop starts it itself.
    private static void RemoveHostedJobs(IServiceCollection services)
    {
        foreach (var name in new[] { "InventorySyncJob", "PreviewJob" })
        {
            services.Remove(services.Single(descriptor =>
                descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationFactory?.Method.ReturnType.Name == name));
        }

        foreach (var name in new[] { "NotificationCleanupJob", "TranscriptRetentionJob", "ReviewSweepJob" })
        {
            services.Remove(services.Single(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType?.Name == name));
        }
    }

    private void UseStaticEntraMetadata(OpenIdConnectOptions options)
    {
        options.ConfigurationManager = StaticEntraMetadata(options.Authority!.TrimEnd('/'), localEntra);

        if (localEntra is not null)
        {
            // The Entra issuer validator reads the issuer from live metadata; the local issuer is pinned instead.
            options.TokenValidationParameters.IssuerValidator = null;
            options.TokenValidationParameters.ValidIssuer = LocalEntra.Issuer;
            // Stands in for Microsoft.Identity.Web's redemption, handing over both tokens; everything after it is the real
            // handler. The sign-in posts its nonce as the code, so simultaneous sign-ins each get their own token.
            options.Events.OnAuthorizationCodeReceived = context =>
            {
                context.HandleCodeRedemption(
                    Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
                    localEntra.CreateIdToken(context.ProtocolMessage.Code));
                return Task.CompletedTask;
            };
        }
    }

    private static ConfigurationManager<OpenIdConnectConfiguration> StaticEntraMetadata(string authority, LocalEntra? localEntra)
    {
        Assert.EndsWith("/v2.0", authority);
        var root = authority[..^"/v2.0".Length];
        var configuration = new OpenIdConnectConfiguration
        {
            Issuer = authority,
            AuthorizationEndpoint = root + "/oauth2/v2.0/authorize",
            TokenEndpoint = root + "/oauth2/v2.0/token",
            EndSessionEndpoint = root + "/oauth2/v2.0/logout",
            JwksUri = root + "/discovery/v2.0/keys",
        };
        var metadataAddress = authority + "/.well-known/openid-configuration";
        JsonWebKey[] keys = localEntra is null ? [] : [JsonWebKeyConverter.ConvertFromRSASecurityKey((RsaSecurityKey)localEntra.SigningKey)];
        var documents = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [metadataAddress] = OpenIdConnectConfiguration.Write(configuration),
            [configuration.JwksUri] = JsonSerializer.Serialize(new { keys = keys.Select(key => new { kty = key.Kty, use = "sig", kid = key.Kid, n = key.N, e = key.E }) }),
        };
        // The manager type and discovery address the host requires; only the document retriever, which the host cannot see, answers from memory.
        return new ConfigurationManager<OpenIdConnectConfiguration>(
            metadataAddress, new OpenIdConnectConfigurationRetriever(), new InMemoryDocuments(documents));
    }

    private sealed class InMemoryDocuments(IReadOnlyDictionary<string, string> documents) : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel) =>
            documents.TryGetValue(address, out var document)
                ? Task.FromResult(document)
                : throw new InvalidOperationException($"The test host asked for {address}, which it does not serve.");
    }
}

/// <summary>Every account exists, is enabled and holds every app role.</summary>
internal sealed class EntitledEntraDirectory : IEntraDirectory
{
    public Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken) =>
        Task.FromResult<EntraAccount?>(new EntraAccount(AccountEnabled: true, AppRoles.All));
}

internal interface ISignInAuthority
{
    void EditAzureAd(IDictionary<string, string> azureAd);

    void ConfigureServices(IServiceCollection services);
}
