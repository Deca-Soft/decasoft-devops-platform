using Microsoft.JSInterop;

namespace Decasoft.DevOpsPlatform.Web.UI.Time;

/// <summary>The viewer's time zone, read from the browser once per circuit.</summary>
public interface IUserTimeZone
{
    /// <summary>Null until the browser's zone is read, and when this server doesn't know it: times then show in UTC.</summary>
    string? TimeZoneId { get; }

    /// <summary>True when the zone became known during this call, so a component rendered before it must render again.</summary>
    Task<bool> ReadAsync();
}

public sealed class UserTimeZone(IJSRuntime js) : IUserTimeZone
{
    internal const string ModulePath = "./_content/Decasoft.DevOpsPlatform.Web.UI/Time/LocalTime.razor.js";
    internal const string ReadMethod = "browserTimeZone";

    private Task? reading;

    public string? TimeZoneId { get; private set; }

    public async Task<bool> ReadAsync()
    {
        if (TimeZoneId is not null)
        {
            return false;
        }

        reading ??= ReadFromBrowserAsync();
        await reading;
        return TimeZoneId is not null;
    }

    // A browser that can't answer leaves the times in UTC, which say so; nothing else depends on the zone.
    private async Task ReadFromBrowserAsync()
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", ModulePath);
            TimeZoneId = LocalTimeFormatter.KnownTimeZoneId(await module.InvokeAsync<string?>(ReadMethod));
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or OperationCanceledException)
        {
            TimeZoneId = null;
        }
    }
}
