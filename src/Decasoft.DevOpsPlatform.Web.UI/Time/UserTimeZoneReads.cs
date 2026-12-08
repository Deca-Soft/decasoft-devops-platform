namespace Decasoft.DevOpsPlatform.Web.UI.Time;

public static class UserTimeZoneReads
{
    /// <summary>The browser's zone, read once a page's first render has shown its times in UTC.</summary>
    /// <param name="logFailure">The page's own log line, given the exception type of a read of the browser that failed.</param>
    /// <returns>Whether the zone became known now, so the page must render again.</returns>
    public static async Task<bool> ReadAfterFirstRenderAsync(this IUserTimeZone timeZone, Action<string> logFailure)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(logFailure);
        var read = await timeZone.ReadAsync();
        if (read.FailedWith is { } errorType)
        {
            logFailure(errorType);
        }

        return read.BecameKnown;
    }
}
