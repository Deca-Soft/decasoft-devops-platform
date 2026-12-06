using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.UnitTests.Security;

[TestClass]
public sealed class DomainErrorTranslatorTests
{
    [TestMethod]
    public void AnEndedSessionAsksTheUserToSignInAgain()
    {
        var message = DomainErrorTranslator.Translate(new DomainException(AuthErrorCodes.SessionEnded, DomainErrorKind.Forbidden, "ended"));

        Assert.AreEqual("Your session ended. Sign in again.", message?.Text);
        Assert.IsTrue(message?.OffersSignIn);
    }

    // The guard ended every session: "no permission" would hide that signing in again is the way back.
    [TestMethod]
    public void AnAccountRefusedByEntraIsToldItsSessionIsEndingAndOfferedSignIn()
    {
        var message = DomainErrorTranslator.Translate(new DomainException(AuthErrorCodes.AccountRevoked, DomainErrorKind.Forbidden, "internal wording"));

        Assert.AreEqual("Your account or role changed in Microsoft Entra ID, so your session is being ended. Sign in again.", message?.Text);
        Assert.IsTrue(message?.OffersSignIn);
    }

    [TestMethod]
    [DataRow(AuthErrorCodes.Forbidden)]
    [DataRow("some.future_refusal")]
    public void AnyOtherForbiddenErrorSaysThePermissionIsMissingWithoutOfferingSignIn(string code)
    {
        var message = DomainErrorTranslator.Translate(new DomainException(code, DomainErrorKind.Forbidden, "internal wording"));

        Assert.AreEqual("You don't have permission to do this.", message?.Text);
        Assert.IsFalse(message?.OffersSignIn);
    }

    [TestMethod]
    public void OtherKindsAreLeftToThePage()
    {
        Assert.IsNull(DomainErrorTranslator.Translate(new DomainException("inventory.field_invalid", DomainErrorKind.Validation, "x")));
    }
}
