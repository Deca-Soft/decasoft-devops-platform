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
}
