using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Pages;

// Exception types and stable codes only: messages from SQL or Azure can carry names and connection details.
public partial class Inventory
{
    [LoggerMessage(EventId = 1, EventName = "InventoryLoadFailed", Level = LogLevel.Warning, Message = "Inventory page load failed with {ErrorType}.")]
    private static partial void LogLoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 2, EventName = "InventoryRefused", Level = LogLevel.Information, Message = "Inventory page operation refused with {Code}.")]
    private static partial void LogRefused(ILogger logger, string code);

    [LoggerMessage(EventId = 3, EventName = "InventoryScanRequestFailed", Level = LogLevel.Warning, Message = "Inventory scan request failed with {ErrorType}.")]
    private static partial void LogScanRequestFailed(ILogger logger, string errorType);
}
