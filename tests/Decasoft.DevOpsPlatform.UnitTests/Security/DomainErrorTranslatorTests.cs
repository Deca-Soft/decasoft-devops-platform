using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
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
    [DataRow(TemplateGateCodes.SecretScanTooLong, "too long")]
    [DataRow(DeploymentErrorCodes.ParametersScanTooLong, "too long")]
    [DataRow(DeploymentErrorCodes.ScriptScanTooLong, "too long")]
    [DataRow(ChangeRequestErrorCodes.ReasonScanTooLong, "too long")]
    [DataRow(TemplateGateCodes.SecretScanOutOfTime, "ran out of time")]
    [DataRow(DeploymentErrorCodes.ParametersScanOutOfTime, "ran out of time")]
    [DataRow(DeploymentErrorCodes.ScriptScanOutOfTime, "ran out of time")]
    [DataRow(ChangeRequestErrorCodes.ReasonScanOutOfTime, "ran out of time")]
    public void ASecretCheckThatCouldNotFinishSaysWhyAndNotThatItFoundASecret(string code, string why)
    {
        var message = DomainErrorTranslator.Describe(code);

        Assert.IsNotNull(message, code);
        Assert.Contains("couldn't finish", message);
        Assert.Contains(why, message);
        Assert.DoesNotContain("looks like a secret", message);
    }

    // An approver reads it too, and only the requester saves a version: the message must not tell the reader to do it.
    [TestMethod]
    public void TooFewApprovalsToMarkAsRunNamesTheRequesterAsTheOneWhoSavesANewVersion()
    {
        var message = DomainErrorTranslator.Describe(ChangeRequestErrorCodes.ApprovalsMissing);

        Assert.IsNotNull(message);
        Assert.Contains("The requester can save a new version", message);
        Assert.DoesNotContain(". Save a new version", message);
    }

    [TestMethod]
    [DataRow(AgentErrors.TurnActive, "The assistant is still answering in this request's conversation. Wait for it to finish, then submit.")]
    [DataRow(ReviewErrorCodes.NotDraftedByAssistant, "This version wasn't drafted with the assistant, so the assistant can't check it or make its next version. Use the form.")]
    [DataRow(DraftErrorCodes.RequestMismatch, "This conversation drafts another request. Start a new conversation for this one.")]
    [DataRow(DraftErrorCodes.Invalid, "The draft isn't complete yet. Ask the assistant to finish it, then save again.")]
    [DataRow(DraftErrorCodes.EnvironmentNotAllowed, "The draft's blueprint can't be used in its environment. Ask the assistant for another environment.")]
    [DataRow(DraftErrorCodes.TurnActive, "Wait for the assistant to finish, then save.")]
    [DataRow(DraftErrorCodes.RequestEditedElsewhere, "The request has a newer version made outside this conversation. Open the request and choose Create v2 with the assistant.")]
    public void ARefusalOfTheAssistantsDraftOrItsCheckIsToldInPlainWords(string code, string message) =>
        Assert.AreEqual(message, DomainErrorTranslator.Describe(code));

    [TestMethod]
    public void OtherKindsAreLeftToThePage()
    {
        Assert.IsNull(DomainErrorTranslator.Translate(new DomainException("inventory.field_invalid", DomainErrorKind.Validation, "x")));
    }
}
