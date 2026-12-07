using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Notifications;

// Exception types and stable codes only: an item's request title or reason never reaches a log line.
internal static partial class NotificationsLog
{
    [LoggerMessage(EventId = 31, EventName = "NotificationsLoadFailed", Level = LogLevel.Warning, Message = "The notification bell's read failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 32, EventName = "NotificationsRefused", Level = LogLevel.Information, Message = "The notification bell was refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 33, EventName = "NotificationsMarkFailed", Level = LogLevel.Warning, Message = "Marking notifications read failed with {ErrorType}.")]
    public static partial void MarkFailed(ILogger logger, string errorType);
}
