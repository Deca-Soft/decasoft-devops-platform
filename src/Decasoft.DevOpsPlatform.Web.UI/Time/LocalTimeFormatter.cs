using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security;

namespace Decasoft.DevOpsPlatform.Web.UI.Time;

/// <param name="Text">In the viewer's zone, or in UTC with the suffix " UTC" while that zone is unknown.</param>
/// <param name="UtcAttribute">The same instant for a time element's datetime attribute.</param>
public sealed record DisplayTime(string Text, string UtcTitle, string UtcAttribute);

/// <summary>The one place a time is formatted for display; storage and comparisons stay UTC.</summary>
public static class LocalTimeFormatter
{
    private const int TimeZoneIdMaxLength = 64;

    public static DisplayTime Format(DateTimeOffset value, string? timeZoneId)
    {
        var utc = value.UtcDateTime;
        var text = Find(timeZoneId) is { } zone
            ? TimeZoneInfo.ConvertTime(value, zone).ToString("MMM d, HH:mm", CultureInfo.InvariantCulture)
            : utc.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
        return new DisplayTime(
            text,
            utc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>How long ago, for the last week; older times as <see cref="Format"/> writes them.</summary>
    public static DisplayTime Relative(DateTimeOffset value, DateTimeOffset now, string? timeZoneId)
    {
        var absolute = Format(value, timeZoneId);
        var elapsed = now - value;
        var text = elapsed switch
        {
            _ when elapsed < TimeSpan.FromMinutes(1) => "Just now",
            _ when elapsed < TimeSpan.FromHours(1) => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes} min ago"),
            _ when elapsed < TimeSpan.FromDays(1) => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours} h ago"),
            _ when elapsed < TimeSpan.FromDays(2) => "1 day ago",
            _ when elapsed < TimeSpan.FromDays(7) => string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalDays} days ago"),
            _ => absolute.Text,
        };
        return absolute with { Text = text };
    }

    /// <summary>The id when this server knows the zone; null otherwise.</summary>
    public static string? KnownTimeZoneId(string? timeZoneId) => Find(timeZoneId) is null ? null : timeZoneId;

    // The id comes from the browser, and on Linux the runtime reads it as a path under /usr/share/zoneinfo:
    // only IANA-shaped ids reach the lookup.
    private static TimeZoneInfo? Find(string? timeZoneId)
    {
        if (!IsIanaShaped(timeZoneId))
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException or SecurityException)
        {
            return null;
        }
    }

    private static bool IsIanaShaped([NotNullWhen(true)] string? timeZoneId) =>
        timeZoneId is { Length: > 0 and <= TimeZoneIdMaxLength }
        && timeZoneId[0] != '/'
        && !timeZoneId.Contains("..", StringComparison.Ordinal)
        && timeZoneId.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+');
}
