namespace Decasoft.DevOpsPlatform.Web.UI;

public static class AuthorizationPolicies
{
    // The host's fallback policy by name: a bare [Authorize] would swap it for the default one, which accepts any signed-in user.
    public const string AnyAppRole = "AnyAppRole";
}
