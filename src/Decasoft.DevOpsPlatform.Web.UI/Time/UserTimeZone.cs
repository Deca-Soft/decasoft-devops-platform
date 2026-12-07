using Microsoft.JSInterop;

namespace Decasoft.DevOpsPlatform.Web.UI.Time;

/// <param name="BecameKnown">The zone became known during this call, so a component rendered before it must render again.</param>
/// <param name="FailedWith">The exception type name when this call's read of the browser failed; never the zone.</param>
public sealed record TimeZoneRead(bool BecameKnown, string? FailedWith);

/// <summary>The viewer's time zone, read from the browser once per circuit.</summary>
public interface IUserTimeZone
{
    /// <summary>Null until the browser's zone is read, and when this server doesn't know it: times then show in UTC.</summary>
    string? TimeZoneId { get; }

    /// <summary>A read that failed is tried once more on a later call; an answer, known or not, is kept.</summary>
    Task<TimeZoneRead> ReadAsync();
}

public sealed class UserTimeZone(IJSRuntime js) : IUserTimeZone
{
    internal const string ModulePath = "./_content/Decasoft.DevOpsPlatform.Web.UI/Time/LocalTime.razor.js";
    internal const string ReadMethod = "browserTimeZone";
    private const int MaxReads = 2;

    private Task<string?>? reading;
    private int reads;

    public string? TimeZoneId { get; private set; }

    public async Task<TimeZoneRead> ReadAsync()
    {
        if (TimeZoneId is not null)
        {
            return new TimeZoneRead(BecameKnown: false, FailedWith: null);
        }

        var started = false;
        if (reading is null || (reading is { IsCompleted: true, Result: not null } && reads < MaxReads))
        {
            reading = ReadFromBrowserAsync();
            reads++;
            started = true;
        }

        var failedWith = await reading;
        return new TimeZoneRead(TimeZoneId is not null, started ? failedWith : null);
    }

    // A browser that can't answer leaves the times in UTC, which say so; nothing else depends on the zone.
    private async Task<string?> ReadFromBrowserAsync()
    {
        IJSObjectReference? module = null;
        try
        {
            module = await js.InvokeAsync<IJSObjectReference>("import", ModulePath);
            TimeZoneId = LocalTimeFormatter.KnownTimeZoneId(await module.InvokeAsync<string?>(ReadMethod));
            return null;
        }
        catch (Exception exception) when (IsBrowserFailure(exception))
        {
            return exception.GetType().Name;
        }
        finally
        {
            await CloseAsync(module);
        }
    }

    // The answer is already kept; a circuit lost while closing the module changes nothing.
    private static async Task CloseAsync(IJSObjectReference? module)
    {
        if (module is null)
        {
            return;
        }

        try
        {
            await module.DisposeAsync();
        }
        catch (Exception exception) when (IsBrowserFailure(exception))
        {
        }
    }

    private static bool IsBrowserFailure(Exception exception) =>
        exception is JSException or JSDisconnectedException or OperationCanceledException;
}
