using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

internal static partial class ChatLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The chat's call was refused with {Code}.")]
    public static partial void Refused(ILogger logger, string code);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The chat's call failed with {ErrorType}.")]
    public static partial void Failed(ILogger logger, string errorType);
}
