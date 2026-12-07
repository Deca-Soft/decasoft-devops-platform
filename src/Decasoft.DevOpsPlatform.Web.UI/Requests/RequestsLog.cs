using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

// Exception types and stable codes only, as ProjectsLog: parameter values and Azure text never reach a log line.
internal static partial class RequestsLog
{
    [LoggerMessage(EventId = 21, EventName = "RequestsLoadFailed", Level = LogLevel.Warning, Message = "Request page load failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 22, EventName = "RequestsRefused", Level = LogLevel.Information, Message = "Request page operation refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 23, EventName = "RequestsChangeFailed", Level = LogLevel.Warning, Message = "Request page change failed with {ErrorType}.")]
    public static partial void ChangeFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 24, EventName = "RequestsTimeZoneReadFailed", Level = LogLevel.Warning, Message = "The browser's time zone couldn't be read ({ErrorType}); times show in UTC.")]
    public static partial void TimeZoneReadFailed(ILogger logger, string errorType);
}
