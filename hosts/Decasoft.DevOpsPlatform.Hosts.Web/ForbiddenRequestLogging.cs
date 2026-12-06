using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// ASP.NET Core logs a denial at Information, below what appsettings.json keeps for Microsoft.AspNetCore.
internal sealed partial class ForbiddenRequestLogging(ILogger<ForbiddenRequestLogging> logger) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        if (authorizeResult.Forbidden)
        {
            // The route pattern, not the path: a path can carry whatever the caller typed.
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "none";
            var failed = authorizeResult.AuthorizationFailure?.FailedRequirements.Select(requirement => requirement.GetType().Name).ToArray() ?? [];
            LogForbidden(logger, route, failed.Length == 0 ? "none" : string.Join(',', failed));
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }

    [LoggerMessage(EventId = 1, EventName = "RequestForbidden", Level = LogLevel.Warning, Message = "Request to {Route} was forbidden: {FailedRequirements} not met.")]
    private static partial void LogForbidden(ILogger logger, string route, string failedRequirements);
}
