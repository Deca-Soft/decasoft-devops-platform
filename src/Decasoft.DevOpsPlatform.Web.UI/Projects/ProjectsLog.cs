using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

// Exception types and stable codes only, as InventoryLog: messages from SQL can carry names and connection details.
internal static partial class ProjectsLog
{
    [LoggerMessage(EventId = 11, EventName = "ProjectsLoadFailed", Level = LogLevel.Warning, Message = "Projects page load failed with {ErrorType}.")]
    public static partial void LoadFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 12, EventName = "ProjectsRefused", Level = LogLevel.Information, Message = "Projects page operation refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 13, EventName = "ProjectsChangeFailed", Level = LogLevel.Warning, Message = "Projects page change failed with {ErrorType}.")]
    public static partial void ChangeFailed(ILogger logger, string errorType);

    // Never the term typed: it names a person.
    [LoggerMessage(EventId = 14, EventName = "ProjectsPeopleSearchFailed", Level = LogLevel.Warning, Message = "People search failed with {ErrorType} ({Failure}).")]
    public static partial void PeopleSearchFailed(ILogger logger, string errorType, string failure);

    [LoggerMessage(EventId = 15, EventName = "ProjectsScopesUnavailable", Level = LogLevel.Warning, Message = "Subscription and group lists couldn't be read: {ErrorType} ({Failure}).")]
    public static partial void ScopesUnavailable(ILogger logger, string errorType, string failure);
}
