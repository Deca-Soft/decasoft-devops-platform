namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Asks the host's background job for an inventory scan now. However often it is pressed, at most one
/// scan is queued behind the one running, so presses never pile up into many scans.
/// </summary>
public interface IInventorySyncTrigger
{
    /// <summary>False when no resource group is configured, so there is nothing to scan.</summary>
    bool IsConfigured { get; }

    void RequestScan();
}
