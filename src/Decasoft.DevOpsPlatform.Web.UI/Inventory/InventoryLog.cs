using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

// Exception types and stable codes only: messages from SQL or Azure can carry names and connection details.
internal static partial class InventoryLog
{
    [LoggerMessage(EventId = 1, EventName = "InventoryLoadFailed", Level = LogLevel.Warning, Message = "Inventory page load failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 2, EventName = "InventoryRefused", Level = LogLevel.Information, Message = "Inventory page operation refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 3, EventName = "InventoryScanRequestFailed", Level = LogLevel.Warning, Message = "Inventory scan request failed with {ErrorType}.")]
    public static partial void ScanRequestFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 4, EventName = "InventoryRemovalApprovalFailed", Level = LogLevel.Warning, Message = "Inventory removal approval failed with {ErrorType}.")]
    public static partial void ApprovalFailed(ILogger logger, string errorType);

    // Information: the page still works and shows its times in UTC. The zone itself is never logged.
    [LoggerMessage(EventId = 5, EventName = "InventoryTimeZoneReadFailed", Level = LogLevel.Information, Message = "Reading the browser's time zone failed with {ErrorType}; times show in UTC.")]
    public static partial void TimeZoneReadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 6, EventName = "InventoryReloadFailed", Level = LogLevel.Warning, Message = "Reloading the inventory page after a scan failed with {ErrorType}.")]
    public static partial void ReloadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 7, EventName = "InventoryScanBaselineFailed", Level = LogLevel.Warning, Message = "Reading the latest run before Scan now failed with {ErrorType}; the scan was still requested, and only a run end of this process ends the wait.")]
    public static partial void ScanBaselineFailed(ILogger logger, string errorType);
}
