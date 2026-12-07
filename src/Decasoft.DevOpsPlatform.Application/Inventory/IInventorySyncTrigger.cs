namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Repeated requests never pile up: at most one scan waits behind the running one. A run reads what to scan when it starts
/// (<see cref="InventoryGroups"/>), so the trigger holds no list of its own.
/// </summary>
public interface IInventorySyncTrigger
{
    void RequestScan();
}
