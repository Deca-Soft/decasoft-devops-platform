using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

public sealed record InventoryRowViewModel(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    string LastSeen);

public static class InventoryViewModelMapper
{
    public static InventoryRowViewModel ToViewModel(this InventoryItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new InventoryRowViewModel(
            dto.InventoryItemId,
            dto.Name,
            dto.Type,
            dto.ResourceGroup,
            string.IsNullOrEmpty(dto.Location) ? "—" : dto.Location,
            FormatUtc(dto.LastSeenAtUtc));
    }

    public static string DescribeScan(InventoryScanDto? scan, bool isConfigured)
    {
        if (!isConfigured)
        {
            return "No resource group is configured for the inventory yet (Inventory:ResourceGroups).";
        }

        if (scan is null)
        {
            return "Not scanned yet. The first scan starts with the app.";
        }

        return scan.Status switch
        {
            InventoryScanStatus.Running => $"Scanning {scan.ResourceGroup} since {FormatUtc(scan.StartedAtUtc)}…",
            // The latest scan covers one resource group only, so its counts would mislead next to the whole list.
            InventoryScanStatus.Completed => $"Read from Azure Resource Graph · last scan {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}",
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.RemovalImplausibleCode =>
                $"The last scan of {scan.ResourceGroup} stopped: it would have removed most of the inventory, which usually means lost read access. Nothing was deleted.",
            _ => $"The last scan of {scan.ResourceGroup} failed at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}; the list shows the previous data.",
        };
    }

    // The server doesn't know the viewer's time zone yet, so times are shown in UTC and say so.
    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
