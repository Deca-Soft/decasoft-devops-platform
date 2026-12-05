using System.Runtime.CompilerServices;

namespace Decasoft.DevOpsPlatform.Application.Azure.Inventory;

/// <summary>
/// Walks every page of a resource group's inventory as a stream, one page in memory at a time
/// (docs/17, "Large background reads"). Stops with an error instead of looping forever when Azure
/// returns the same continuation token twice or the page limit is reached.
/// </summary>
public sealed class InventoryScanner(IInventoryReader reader)
{
    /// <summary>
    /// Safety limit: 200 pages of 1000 rows is 200,000 resources in one group, far more than expected.
    /// </summary>
    public const int MaxPages = 200;

    public async IAsyncEnumerable<InventoryResource> ScanAsync(
        ResourceGroupScope scope,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        string? token = null;
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                throw new InvalidOperationException($"Inventory scan stopped after {MaxPages} pages.");
            }

            var result = await reader.ReadPageAsync(scope, token, cancellationToken).ConfigureAwait(false);

            foreach (var resource in result.Resources)
            {
                yield return resource;
            }

            if (string.IsNullOrEmpty(result.ContinuationToken))
            {
                yield break;
            }

            if (!seenTokens.Add(result.ContinuationToken))
            {
                throw new InvalidOperationException("Inventory scan received the same continuation token twice.");
            }

            token = result.ContinuationToken;
        }
    }
}
