using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Changes;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using global::Azure.Core;
using global::Azure.ResourceManager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>
/// Registration of the Azure adapters (inventory, previews, change feed).
/// Azure SDK clients are Singletons and never go through IHttpClientFactory (docs/17, "HTTP clients").
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddAzureAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<AzureAdapterOptions>()
            .BindConfiguration(AzureAdapterOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AzureAdapterOptions>, AzureAdapterOptionsValidator>();

        // Singleton: one credential per host; it caches tokens internally.
        services.AddSingleton<TokenCredential>(sp => AzureCredentialFactory.Create(sp.GetRequiredService<IOptions<AzureAdapterOptions>>().Value));

        // Singleton: ArmClient is thread-safe and reuses its HTTP pipeline (Azure SDK client lifetime guidance).
        services.AddSingleton(sp => new ArmClient(sp.GetRequiredService<TokenCredential>()));

        // Singleton: stateless apart from the cached tenant; wraps the Singleton ArmClient.
        services.AddSingleton<IResourceGraphClient, ArmResourceGraphClient>();
        services.AddScoped<IInventoryReader, ResourceGraphInventoryReader>();

        // Singleton: holds thread-safe queue clients, created on first use.
        services.AddSingleton<IChangeFeed, StorageQueueChangeFeed>();

        // Singleton: immutable, built once from the validated options.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<AzureAdapterOptions>>().Value;
            return new ChangeNoiseRule(settings.ChangeFeedDeliveryPrincipalId, AzureAdapterOptions.StorageAccountOf(settings.ChangeQueueUri));
        });

        // Singleton: stateless wrapper over the Singleton ArmClient.
        services.AddSingleton<IPreviewService, ArmWhatIfPreviewService>();

        return services;
    }
}
