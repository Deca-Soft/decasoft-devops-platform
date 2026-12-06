using Decasoft.DevOpsPlatform.Application.Azure;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>Repeated requests never pile up: at most one scan waits behind the running one.</summary>
public interface IInventorySyncTrigger
{
    bool IsConfigured { get; }

    IReadOnlyList<ResourceGroupScope> ConfiguredGroups { get; }

    void RequestScan();
}
