using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Web.UI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// Step-up verification (DOP-43, docs/12): a new sign-in with <c>prompt=login</c> and <c>max_age=0</c> for one action on one
/// subject. Its callback keeps the session's own lifetime and adds the verification's <c>auth_time</c> and <c>amr</c>, which
/// the action's guard checks (StepUpCheck); the session's first sign-in never counts as a verification.
/// </summary>
internal static class StepUpEndpoint
{
    // https://learn.microsoft.com/entra/identity-platform/v2-oauth2-auth-code-flow#request-an-authorization-code
    private const string FreshSignIn = "login";

    public static IEndpointConventionBuilder MapStepUp(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(StepUpLink.Path, Challenge);

    private static IResult Challenge(HttpContext context, TimeProvider time)
    {
        var query = context.Request.Query;
        var action = Single(query, StepUpLink.ActionParameter);
        var returnPath = Single(query, StepUpLink.ReturnParameter);
        if (SignedInUser.FromPrincipal(context.User, time.GetUtcNow()) is not { } user
            || PlatformClaims.Single(context.User, PlatformClaims.SessionIssued) is not { } issued
            || PlatformClaims.Single(context.User, PlatformClaims.SessionExpires) is not { } expires)
        {
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OpenIdConnectDefaults.AuthenticationScheme]);
        }

        if (!Enum.TryParse<AppAction>(action, out var verified) || verified.ToString() != action
            || StepUpSubject.Parse(Single(query, StepUpLink.SubjectParameter)) is not { } subject
            || !StepUpLink.IsLocalPath(returnPath))
        {
            return Results.BadRequest();
        }

        var properties = new OpenIdConnectChallengeProperties
        {
            RedirectUri = QueryHelpers.AddQueryString(returnPath, StepUpLink.OutcomeParameter, StepUpLink.Verified),
            Prompt = FreshSignIn,
            MaxAge = TimeSpan.Zero,
        };
        new StepUpRequest(verified, subject, user.ObjectId, issued, expires, returnPath).WriteTo(properties);
        return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    private static string? Single(IQueryCollection query, string name) =>
        query.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}

/// <summary>
/// What the step-up challenge carries to its callback, in the handler's protected state: the action, the subject, who asked,
/// and the session's own times, which the callback keeps so a verification never lengthens a session.
/// </summary>
internal sealed record StepUpRequest(AppAction Action, StepUpSubject Subject, Guid ObjectId, string SessionIssued, string SessionExpires, string ReturnPath)
{
    private const string Prefix = "Decasoft.StepUp.";

    public void WriteTo(AuthenticationProperties properties)
    {
        properties.Items[Prefix + nameof(Action)] = Action.ToString();
        properties.Items[Prefix + nameof(Subject)] = Subject.Value;
        properties.Items[Prefix + nameof(ObjectId)] = ObjectId.ToString("D", CultureInfo.InvariantCulture);
        properties.Items[Prefix + nameof(SessionIssued)] = SessionIssued;
        properties.Items[Prefix + nameof(SessionExpires)] = SessionExpires;
        properties.Items[Prefix + nameof(ReturnPath)] = ReturnPath;
    }

    /// <returns>Null for an ordinary sign-in.</returns>
    public static StepUpRequest? ReadFrom(AuthenticationProperties? properties)
    {
        string? Item(string name) => properties?.Items.TryGetValue(Prefix + name, out var value) == true ? value : null;

        var action = Item(nameof(Action));
        return Enum.TryParse<AppAction>(action, out var verified) && verified.ToString() == action
            && StepUpSubject.Parse(Item(nameof(Subject))) is { } subject
            && Guid.TryParseExact(Item(nameof(ObjectId)), "D", out var objectId)
            && Item(nameof(SessionIssued)) is { } issued
            && Item(nameof(SessionExpires)) is { } expires
            && Item(nameof(ReturnPath)) is var returnPath && StepUpLink.IsLocalPath(returnPath)
                ? new StepUpRequest(verified, subject, objectId, issued, expires, returnPath)
                : null;
    }

    public string FailedPath => QueryHelpers.AddQueryString(ReturnPath, StepUpLink.OutcomeParameter, StepUpLink.Failed);
}
