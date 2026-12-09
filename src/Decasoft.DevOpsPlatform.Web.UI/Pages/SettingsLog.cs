using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Pages;

// Exception types and stable codes only, as InventoryLog: messages from SQL can carry names and connection details.
internal static partial class SettingsLog
{
    [LoggerMessage(EventId = 44, EventName = "SettingsLoadFailed", Level = LogLevel.Warning, Message = "Settings page load failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 45, EventName = "SettingsRefused", Level = LogLevel.Information, Message = "Settings page operation refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 46, EventName = "SettingsChangeFailed", Level = LogLevel.Warning, Message = "Settings page change failed with {ErrorType}.")]
    public static partial void ChangeFailed(ILogger logger, string errorType);
}
