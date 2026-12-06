using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Web.UI;

public sealed record UserMessage(string Text, bool OffersSignIn);

public static class DomainErrorTranslator
{
    public static UserMessage SessionEnded { get; } = new("Your session ended. Sign in again.", OffersSignIn: true);

    public static UserMessage Forbidden { get; } = new("You don't have permission to do this.", OffersSignIn: false);

    public static UserMessage AccountChanged { get; } = new("Your account or role changed in Microsoft Entra ID, so your session is being ended. Sign in again.", OffersSignIn: true);

    /// <returns>Null for kinds the page words itself.</returns>
    public static UserMessage? Translate(DomainException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code == AuthErrorCodes.SessionEnded ? SessionEnded
            : error.Code == AuthErrorCodes.AccountRevoked ? AccountChanged
            : error.Kind == DomainErrorKind.Forbidden ? Forbidden
            : null;
    }
}
