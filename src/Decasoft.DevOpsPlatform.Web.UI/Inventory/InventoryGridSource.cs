using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

public enum InventoryGridOutcome
{
    Loaded,
    Refused,
    Failed,
    Superseded,
}

/// <param name="HiddenTotal">The rows of hidden types the filter left out; counted only when it found no other row.</param>
public sealed record InventoryGridPage(IReadOnlyList<InventoryRowViewModel> Rows, int Total, InventoryGridOutcome Outcome, UserMessage? Refusal = null, int HiddenTotal = 0);

public sealed class InventoryGridSource(IOperationRunner runner, ILogger logger)
{
    private InventoryItemFilter? countedFilter;
    private int total;
    private int hiddenTotal;

    public void ForgetCount() => countedFilter = null;

    public async Task<InventoryGridPage> LoadAsync(InventoryItemFilter filter, PageRequest<InventoryItemSort> page, string? timeZoneId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            // Calls can overlap at every await (QuickGrid cancels the old one), so work on locals and publish
            // to the shared fields only from a call that wasn't superseded.
            var counted = countedFilter == filter;
            var count = counted
                ? total
                : await runner.RunAsync<InventoryQueries, int>((q, token) => q.CountAsync(filter, token), cancellationToken);

            var rows = await runner.RunAsync<InventoryQueries, IReadOnlyList<InventoryItemDto>>((q, token) => q.ListPageAsync(filter, page, token), cancellationToken);

            // A short page that isn't the last one means rows changed since the count: count again.
            if (rows.Count < page.EffectiveCount && page.StartIndex + rows.Count != count)
            {
                count = await runner.RunAsync<InventoryQueries, int>((q, token) => q.CountAsync(filter, token), cancellationToken);
                counted = false;
            }

            var hidden = counted ? hiddenTotal
                : count > 0 || filter.IncludeHidden ? 0
                : await runner.RunAsync<InventoryQueries, int>((q, token) => q.CountAsync(filter with { IncludeHidden = true }, token), cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            total = count;
            hiddenTotal = hidden;
            countedFilter = filter;
            return new InventoryGridPage([.. rows.Select(r => r.ToViewModel(timeZoneId))], count, InventoryGridOutcome.Loaded, HiddenTotal: hidden);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // QuickGrid cancelled this request itself and handles the exception.
            throw;
        }
        catch (DomainException exception) when (DomainErrorTranslator.Translate(exception) is { } message)
        {
            InventoryLog.Refused(logger, exception.Code);
            return Fail(InventoryGridOutcome.Refused, cancellationToken, message);
        }
#pragma warning disable CA1031 // An exception escaping the provider would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            InventoryLog.LoadFailed(logger, exception.GetType().Name);
            return Fail(InventoryGridOutcome.Failed, cancellationToken);
        }
    }

    // Only the current request may change what the page shows; a superseded one just logs.
    private InventoryGridPage Fail(InventoryGridOutcome outcome, CancellationToken cancellationToken, UserMessage? refusal = null)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new InventoryGridPage([], 0, InventoryGridOutcome.Superseded);
        }

        countedFilter = null;
        return new InventoryGridPage([], 0, outcome, refusal);
    }
}
