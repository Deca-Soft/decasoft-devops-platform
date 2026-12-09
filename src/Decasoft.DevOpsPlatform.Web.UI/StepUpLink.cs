using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Web.UI;

/// <summary>
/// The web host's step-up address (docs/12 "Sign-in and step-up verification"): a full navigation there sends the person to
/// Microsoft to sign in again for one action on one subject, then back to the page with <see cref="OutcomeParameter"/>.
/// </summary>
public static class StepUpLink
{
    public const string Path = "/step-up";
    public const string ActionParameter = "action";
    public const string SubjectParameter = "subject";
    public const string ReturnParameter = "returnUrl";
    public const string OutcomeParameter = "stepUp";
    public const string Verified = "verified";
    public const string Failed = "failed";

    /// <param name="returnPath">The page to come back to, relative to the app's root and starting with one slash.</param>
    public static string For(AppAction action, StepUpSubject subject, string returnPath)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(returnPath);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Path}?{ActionParameter}={action}&{SubjectParameter}={Uri.EscapeDataString(subject.Value)}&{ReturnParameter}={Uri.EscapeDataString(returnPath)}");
    }

    /// <summary>A path on this app and nothing else: an open redirect would send the person anywhere after Microsoft.</summary>
    public static bool IsLocalPath([NotNullWhen(true)] string? path) =>
        path is { Length: > 0 and <= 2048 } && path[0] == '/' && (path.Length == 1 || (path[1] != '/' && path[1] != '\\'))
            && !path.Any(char.IsControl);
}
