using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>
/// Settings for the live tests, read from environment variables so no subscription or tenant ID is
/// committed. Tests are inconclusive (not passed) unless <c>DEVOPSAPP_AZURE_TESTS=1</c>.
/// Local sign-in: the developer's <c>az login</c>, or a test service principal whose certificate is in
/// <c>CurrentUser\My</c> (<c>DEVOPSAPP_TEST_CLIENT_ID</c> + <c>DEVOPSAPP_TEST_CERT_THUMBPRINT</c>).
/// </summary>
internal static class LiveAzure
{
    public static ResourceGroupScope Scope => ResourceGroupScope.Create(
        Guid.Parse(Required("DEVOPSAPP_TEST_SUBSCRIPTION_ID")),
        Required("DEVOPSAPP_TEST_RESOURCE_GROUP"));

    public static void RequireEnabled()
    {
        if (Environment.GetEnvironmentVariable("DEVOPSAPP_AZURE_TESTS") != "1")
        {
            Assert.Inconclusive("Live Azure tests are off. Set DEVOPSAPP_AZURE_TESTS=1 to run them locally.");
        }
    }

    public static ServiceProvider BuildServices(IDictionary<string, string?>? extra = null)
    {
        var clientId = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_CLIENT_ID");
        var settings = new Dictionary<string, string?>
        {
            ["Azure:TenantId"] = Required("DEVOPSAPP_TEST_TENANT_ID"),
            ["Azure:Credential"] = string.IsNullOrEmpty(clientId) ? "AzureCli" : "CertificateFromUserStore",
            ["Azure:ClientId"] = clientId,
            ["Azure:CertificateThumbprint"] = Environment.GetEnvironmentVariable("DEVOPSAPP_TEST_CERT_THUMBPRINT"),
        };

        foreach (var pair in extra ?? new Dictionary<string, string?>())
        {
            settings[pair.Key] = pair.Value;
        }

        return BuildServicesFrom(settings);
    }

    public static ServiceProvider BuildServicesFrom(IDictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddAzureAdapters();

        // These tests check the Azure side only, so they register the services they run instead of AddApplication,
        // whose other services need the database and user ports; the database side has its own integration tests.
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<InventoryScanner>();
        services.AddScoped<ChangeFeedIngestion>();
        services.AddScoped<InMemoryChangeStore>();
        services.AddScoped<IResourceChangeRecordRepository>(sp => sp.GetRequiredService<InMemoryChangeStore>());
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<InMemoryChangeStore>());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Set {name} to run the live Azure tests.");
}
