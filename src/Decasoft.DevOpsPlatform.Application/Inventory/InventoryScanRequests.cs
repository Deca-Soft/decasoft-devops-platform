using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="CanRequest">Whether the current user may ask for a scan; the request is checked again when made.</param>
public sealed record InventoryScanAccess(bool IsConfigured, bool CanRequest);

/// <summary>"Scan now" for the current user. Pages reach the sync trigger only through here.</summary>
public sealed class InventoryScanRequests(IInventorySyncTrigger trigger, IAuthorizer authorizer)
{
    public Task<InventoryScanAccess> GetAccessAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return Task.FromResult(new InventoryScanAccess(trigger.IsConfigured, authorizer.IsAllowed(AppAction.RequestInventoryScan)));
    }

    public Task RequestScanAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.RequestInventoryScan);
        trigger.RequestScan();
        return Task.CompletedTask;
    }
}
