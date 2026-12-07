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
            .Select((origin, index) => (origin, index))
            .Where(entry => CircuitHubOriginCheck.ParseOrigin(entry.origin) is not { Scheme: "https" })
            .Select(entry => $"CircuitHub:AllowedOrigins:{entry.index} must be an https origin, scheme and host with an optional port and nothing after it, such as https://app.example.com.")
            .ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

// CORS does not apply to WebSockets, so the hub checks Origin itself (docs/17 "Security patterns in code").
internal sealed partial class CircuitHubOriginCheck(RequestDelegate next, IOptions<CircuitHubOptions> options, ILogger<CircuitHubOriginCheck> logger)
{
    private const string HubPath = "/_blazor";

    private readonly HashSet<string> _allowed = new(
        options.Value.AllowedOrigins.Select(origin => ParseOrigin(origin)!.GetLeftPart(UriPartial.Authority)),
        StringComparer.OrdinalIgnoreCase);

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Browsers send Origin on every WebSocket handshake and every cross-origin fetch or POST; without one, another site can't read the answer.
        if (!context.Request.Path.StartsWithSegments(HubPath) || context.Request.Headers.Origin.Count == 0 || IsAllowed(context))
        {
            return next(context);
        }

        LogRefused(logger);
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

    [LoggerMessage(EventId = 1, EventName = "CircuitHubOriginRefused", Level = LogLevel.Warning,
        Message = "Refused a request to the circuit hub from an origin that is not the app's (CircuitHub:AllowedOrigins).")]
    private static partial void LogRefused(ILogger logger);
}
