using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// Where sign-in may go: Entra ID, and in Development also a provider on this machine (tools/LocalOidc).
internal static class SignInHosts
{
    public const string MicrosoftInstance = "https://login.microsoftonline.com/";

    public static bool IsAllowed(Uri uri, IHostEnvironment environment) =>
        uri.Scheme == Uri.UriSchemeHttps && (IsMicrosoft(uri) || (environment.IsDevelopment() && IsLoopback(uri)));

    public static bool IsAllowed([NotNullWhen(true)] string? address, IHostEnvironment environment) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsAllowed(uri, environment);

    private static bool IsMicrosoft(Uri uri) =>
        string.Equals(uri.GetLeftPart(UriPartial.Authority) + "/", MicrosoftInstance, StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopback(Uri uri) =>
        uri.Host == "localhost" || (IPAddress.TryParse(uri.Host, out var address) && address.Equals(IPAddress.Loopback));
}
