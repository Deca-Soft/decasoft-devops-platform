namespace Decasoft.DevOpsPlatform.Web.UI;

public static class AuthorizationPolicies
{
    public const string AnyAppRole = "AnyAppRole";

    // Any signed-in account, roleless included: only the layout's name and sign-out form, so a roleless user can sign
    // out from the access-denied page. Nothing else may use it (architecture test).
    public const string SignedIn = "SignedIn";
}
