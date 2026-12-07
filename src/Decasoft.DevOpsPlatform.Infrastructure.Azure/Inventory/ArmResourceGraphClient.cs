using global::Azure.ResourceManager;
using global::Azure.ResourceManager.ResourceGraph;
using global::Azure.ResourceManager.ResourceGraph.Models;
using global::Azure.ResourceManager.Resources;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

/// <summary>
/// Resource Graph through the Azure SDK. Singleton: <see cref="ArmClient"/> is thread-safe and meant to
/// be reused (https://learn.microsoft.com/dotnet/azure/sdk/thread-safety#client-lifetime). The SDK
/// returns one page per call; the caller loops on the skip token
/// (https://learn.microsoft.com/azure/governance/resource-graph/concepts/guidance-for-throttled-requests#pagination).
/// </summary>
internal sealed class ArmResourceGraphClient(Lazy<ArmClient> arm) : IResourceGraphClient
{
    /// <summary>Resource Graph's maximum page size.</summary>
    private const int PageSize = 1000;

    private TenantResource? _tenant;

    public async Task<ResourceGraphResponse> QueryAsync(string query, Guid? subscriptionId, string? skipToken, CancellationToken cancellationToken)
    {
        var tenant = await GetTenantAsync(cancellationToken).ConfigureAwait(false);

        var content = new ResourceQueryContent(query)
        {
            Options = new ResourceQueryRequestOptions
            {
                Top = PageSize,
                SkipToken = skipToken,
                ResultFormat = ResultFormat.ObjectArray,
            },
        };
        if (subscriptionId is { } subscription)
        {
            content.Subscriptions.Add(subscription.ToString());
        }

        var result = (await tenant.GetResourcesAsync(content, cancellationToken).ConfigureAwait(false)).Value;
        return new ResourceGraphResponse(
            result.Data,
            result.SkipToken,
            result.TotalRecords,
            result.ResultTruncated == ResultTruncated.True);
    }

    /// <summary>
    /// The credential belongs to one tenant, so the first tenant listed is the one to query. Two callers
    /// racing at start both list once and store the same tenant: harmless, so no lock. A failure isn't cached.
    /// </summary>
    private async Task<TenantResource> GetTenantAsync(CancellationToken cancellationToken)
    {
        var cached = Volatile.Read(ref _tenant);
        if (cached is not null)
        {
            return cached;
        }

        await foreach (var tenant in arm.Value.GetTenants().GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            Volatile.Write(ref _tenant, tenant);
            return tenant;
        }

        throw new InvalidOperationException("The Azure identity can't see any tenant.");
    }
}
