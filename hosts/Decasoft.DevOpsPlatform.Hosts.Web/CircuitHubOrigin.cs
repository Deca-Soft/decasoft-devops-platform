using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class CircuitHubOptions
{
    public const string SectionName = "CircuitHub";

    /// <summary>Origins a browser may open the circuit hub from; empty in Development means the request's own origin.</summary>
    public IList<string> AllowedOrigins { get; } = [];
}

internal sealed class CircuitHubOptionsValidator(IHostEnvironment environment) : IValidateOptions<CircuitHubOptions>
{
    public ValidateOptionsResult Validate(string? name, CircuitHubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.AllowedOrigins.Count == 0)
        {
            return environment.IsDevelopment()
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail(
                    "CircuitHub:AllowedOrigins is required outside Development: the app's own https origin, such as https://<app-name>.azurewebsites.net.");
        }

        var failures = options.AllowedOrigins
            .Select((origin, index) => Problem(origin, $"CircuitHub:AllowedOrigins:{index}"))
            .OfType<string>()
            .ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // The entry must be written exactly as a browser sends Origin, or it would never match.
    private static string? Problem(string? origin, string setting)
    {
        if (string.IsNullOrWhiteSpace(origin))
        {
            return $"{setting} is empty: remove it, or give the app's https origin.";
        }

        var ascii = origin.All(char.IsAscii);
        if (ascii && CircuitHubOriginCheck.ParseOrigin(origin) is { Scheme: "https" })
        {
            return null;
        }

        var written = Uri.TryCreate(origin, UriKind.Absolute, out var uri) ? Serialize(uri) : null;
        if (written is not null && !ascii)
        {
            return $"{setting} is not ASCII: write {written}, the punycode form browsers send.";
        }

        if (written is not null && uri!.IsDefaultPort && string.Equals($"{written}:{uri.Port}", origin, StringComparison.OrdinalIgnoreCase))
        {
            return $"{setting} names the default port {uri.Port}: write {written}, as browsers send it.";
        }

        return $"{setting} must be an https origin, scheme and host with an optional port and nothing after it, such as https://app.example.com.";
    }

    private static string? Serialize(Uri uri) =>
        uri is { Scheme: "https", HostNameType: UriHostNameType.Dns, UserInfo.Length: 0 }
            ? $"https://{uri.IdnHost}{(uri.IsDefaultPort ? string.Empty : ":" + uri.Port)}"
            : null;
}

// CORS does not apply to WebSockets, so the hub checks Origin itself (docs/17 "Security patterns in code").
internal sealed partial class CircuitHubOriginCheck(
    RequestDelegate next, IOptions<CircuitHubOptions> options, TimeProvider time, ILogger<CircuitHubOriginCheck> logger)
{
    private const string HubPath = "/_blazor";

    private readonly HashSet<string> _allowed = new(
        options.Value.AllowedOrigins.Select(origin => ParseOrigin(origin)!.GetLeftPart(UriPartial.Authority)),
        StringComparer.OrdinalIgnoreCase);

    private const long NeverWarned = long.MinValue;

    private long _lastWarningTimestamp = NeverWarned;
    private int _refusedSinceLastWarning;

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Browsers send Origin on every WebSocket handshake, and on every cross-origin request whose answer the other site could read.
        if (!context.Request.Path.StartsWithSegments(HubPath) || context.Request.Headers.Origin.Count == 0 || IsAllowed(context))
        {
            return next(context);
        }

        LogRefusal();
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    /// <summary>The origin <paramref name="value"/> serializes, or null when it is anything more or less than scheme, host and port.</summary>
    public static Uri? ParseOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
        && uri.UserInfo.Length == 0
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), value, StringComparison.OrdinalIgnoreCase)
            ? uri
            : null;

    private bool IsAllowed(HttpContext context)
    {
        if (context.Request.Headers.Origin is not [{ } header] || ParseOrigin(header) is not { } origin)
        {
            return false;
        }

        var serialized = origin.GetLeftPart(UriPartial.Authority);
        if (_allowed.Count > 0)
        {
            return _allowed.Contains(serialized);
        }

        // Development only, which the validator enforces: local runs and the E2E tests listen on ports nobody configures.
        return Uri.TryCreate($"{context.Request.Scheme}://{context.Request.Host.ToUriComponent()}", UriKind.Absolute, out var own)
            && string.Equals(serialized, own.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    }

    // A Warning, so a wrong CircuitHub:AllowedOrigins shows; at most one a minute, so anyone sending foreign origins can't flood the log.
    // Timestamps, not the wall clock: a clock set back would otherwise silence the warning for as long as it was set back.
    private void LogRefusal()
    {
        var now = time.GetTimestamp();
        var last = Interlocked.Read(ref _lastWarningTimestamp);
        if ((last != NeverWarned && time.GetElapsedTime(last, now) < TimeSpan.FromMinutes(1))
            || Interlocked.CompareExchange(ref _lastWarningTimestamp, now, last) != last)
        {
            Interlocked.Increment(ref _refusedSinceLastWarning);
            return;
        }

        LogRefused(logger, Interlocked.Exchange(ref _refusedSinceLastWarning, 0));
    }

    [LoggerMessage(EventId = 1, EventName = "CircuitHubOriginRefused", Level = LogLevel.Warning,
        Message = "Refused a request to the circuit hub from an origin that is not the app's (CircuitHub:AllowedOrigins); {RefusedSinceLastWarning} more refused since the last such warning.")]
    private static partial void LogRefused(ILogger logger, int refusedSinceLastWarning);
}
