namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Asks the host's background job for an inventory scan now. Requests made while a scan is queued or
/// running are merged into it, so pressing the button twice never runs two scans.
/// </summary>
public interface IInventorySyncTrigger
{
    /// <summary>False when no resource group is configured, so there is nothing to scan.</summary>
    bool IsConfigured { get; }

    void RequestScan();
}
