using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>
/// Registration of the Azure adapters (inventory, previews, change feed, redacting settings reader).
/// Empty until the verification sprint turns the probes into adapters (docs/16).
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddAzureAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
