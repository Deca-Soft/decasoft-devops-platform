using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Overview;

// Section names, exception types and stable codes only: a request's title or a rejection's reason never reaches a log line.
internal static partial class OverviewLog
{
    public const string Waiting = "waiting";
    public const string Activity = "activity";

    [LoggerMessage(EventId = 41, EventName = "HomeLoadFailed", Level = LogLevel.Warning, Message = "The Home page's {Section} read failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string section, string errorType);

    [LoggerMessage(EventId = 42, EventName = "HomeRefused", Level = LogLevel.Information, Message = "The Home page's {Section} read was refused with {Code}.")]
    public static partial void Refused(ILogger logger, string section, string code);

    [LoggerMessage(EventId = 43, EventName = "HomeTimeZoneReadFailed", Level = LogLevel.Warning, Message = "The browser's time zone couldn't be read ({ErrorType}); times show in UTC.")]
    public static partial void TimeZoneReadFailed(ILogger logger, string errorType);
}
