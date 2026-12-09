using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Changes;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Entra;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Scopes;
using global::Azure.Core;
using global::Azure.ResourceManager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>
/// Registration of the Azure adapters (inventory, subscription and group lists, name checks, previews, change feed, Entra ID account check
/// and people search).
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

        // Singleton: the same ArmClient, built on the first query; the Projects page builds the scope directory without
        // Azure:Credential. PublicationOnly: a failed build is retried, not cached.
        services.AddSingleton(sp => new Lazy<ArmClient>(sp.GetRequiredService<ArmClient>, LazyThreadSafetyMode.PublicationOnly));

        // Singleton: stateless apart from the cached tenant; wraps the Singleton ArmClient.
        services.AddSingleton<IResourceGraphClient, ArmResourceGraphClient>();
        services.AddScoped<IInventoryReader, ResourceGraphInventoryReader>();
        services.AddScoped<IAzureScopeDirectory, ResourceGraphScopeDirectory>();
        // Singleton: stateless wrapper over the same lazily built ArmClient.
        services.AddSingleton<IAzureNameCheck, Names.ArmNameCheck>();

        // Singleton: holds thread-safe queue clients, created on first use.
        services.AddSingleton<IChangeFeed, StorageQueueChangeFeed>();

        // Singleton: immutable, built once from the validated options.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<AzureAdapterOptions>>().Value;
            return new ChangeNoiseRule(settings.ChangeFeedDeliveryPrincipalId, AzureAdapterOptions.StorageAccountOf(settings.ChangeQueueUri));
        });

        services.AddOptions<PreviewIdentityOptions>()
            .BindConfiguration(PreviewIdentityOptions.SectionName)
            .ValidateOnStart();
        // Singleton: stateless, like the validators the options system registers itself.
        services.AddSingleton<IValidateOptions<PreviewIdentityOptions>, PreviewIdentityOptionsValidator>();
        // Singleton: the preview identity's own credential, never the inventory's (docs/16 V5); it caches tokens internally.
        services.AddKeyedSingleton(PreviewIdentityOptions.ServiceKey, (sp, _) => PreviewCredentialFactory.Create(sp.GetRequiredService<IOptions<PreviewIdentityOptions>>().Value));
        // Singleton: ArmClient is thread-safe and reuses its HTTP pipeline; this one signs in only as the preview identity.
        services.AddKeyedSingleton(PreviewIdentityOptions.ServiceKey, (sp, key) => new ArmClient(sp.GetRequiredKeyedService<TokenCredential>(key)));

        // Singleton: stateless wrapper over the preview identity's Singleton ArmClient.
        services.AddSingleton<IPreviewService, ArmWhatIfPreviewService>();
        // Singleton: stateless wrapper over the same ArmClient; the verification after a run reads Azure as the preview identity.
        services.AddSingleton<IRunVerificationReader, Verifications.ArmRunVerificationReader>();

        services.AddOptions<Executions.ExecutionIdentityOptions>()
            .BindConfiguration(Executions.ExecutionIdentityOptions.SectionName)
            .ValidateOnStart();
        // Singleton: stateless, like the validators the options system registers itself.
        services.AddSingleton<IValidateOptions<Executions.ExecutionIdentityOptions>, Executions.ExecutionIdentityOptionsValidator>();
        // Singleton: the execution identity's own credential, the platform's only write identity (DOP-170); it caches tokens internally,
        // except AzureCli: the ARM pipeline caches its tokens, but the sign-in check at each Run start runs az once.
        services.AddKeyedSingleton(
            Executions.ExecutionIdentityOptions.ServiceKey,
            (sp, _) => PreviewCredentialFactory.Create(sp.GetRequiredService<IOptions<Executions.ExecutionIdentityOptions>>().Value));
        // Singleton: ArmClient is thread-safe and reuses its HTTP pipeline; this one signs in only as the execution identity.
        services.AddKeyedSingleton(
            Executions.ExecutionIdentityOptions.ServiceKey,
            (sp, key) => new ArmClient(sp.GetRequiredKeyedService<TokenCredential>(key), defaultSubscriptionId: null, Executions.ArmDeploymentStackExecutor.ClientOptions()));
        // Singleton: stateless wrapper over the execution identity's Singleton ArmClient.
        services.AddSingleton<Application.Azure.Executions.IDeploymentExecutor, Executions.ArmDeploymentStackExecutor>();

        // Singleton: the same credential, built on the first Graph call; services that only construct the check (every page
        // with a write button) must not need Azure:Credential. PublicationOnly: a failed build is retried, not cached.
        services.AddSingleton(sp => new Lazy<TokenCredential>(sp.GetRequiredService<TokenCredential>, LazyThreadSafetyMode.PublicationOnly));
        // Transient, as IHttpClientFactory registers a typed client: Microsoft Graph has no Azure SDK client here (docs/17 "HTTP clients").
        services.AddHttpClient<IEntraDirectory, GraphEntraDirectory>(client => client.BaseAddress = GraphEntraDirectory.GraphRoot);
        // Transient, as the typed client above.
        services.AddHttpClient<IEntraPeopleSearch, GraphEntraPeopleSearch>(client => client.BaseAddress = GraphEntraDirectory.GraphRoot);

        return services;
    }
}
