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
