using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Web.UI.Requests;

namespace Decasoft.DevOpsPlatform.Web.UI;

public sealed record UserMessage(string Text, bool OffersSignIn);

public static class DomainErrorTranslator
{
    public static UserMessage SessionEnded { get; } = new("Your session ended. Sign in again.", OffersSignIn: true);

    public static UserMessage Forbidden { get; } = new("You don't have permission to do this.", OffersSignIn: false);

    public static UserMessage AccountChanged { get; } = new("Your account or role changed in Microsoft Entra ID, so your session is being ended. Sign in again.", OffersSignIn: true);

    public const string ChangedElsewhere = "This request changed in another tab or by someone else. Reload to see the latest version.";

    private const string TemplateRefused = "The blueprint's template was refused by the platform's template check. Nothing was saved; tell an Admin.";

    private static readonly FrozenDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ChangeRequestErrorCodes.VersionConflict] = ChangedElsewhere,
        [ChangeRequestErrorCodes.BundleChanged] = ChangedElsewhere,
        [PersistenceErrorCodes.ConcurrencyConflict] = ChangedElsewhere,
        [ChangeRequestErrorCodes.CreationKeyRequired] = "The change couldn't be saved. Reload the page and try again.",
        [ChangeRequestErrorCodes.ReferenceInvalid] = "The change couldn't be saved. Reload the page and try again.",
        [ChangeRequestErrorCodes.NotAllowedInStatus] = "The request is no longer in a state that allows this. Reload to see where it is.",
        [ChangeRequestErrorCodes.ApproverIsRequester] = "You made this request, so you can't approve or reject it.",
        [ChangeRequestErrorCodes.BundleHashInvalid] = "The change couldn't be saved. Reload the page and try again.",
        [ChangeRequestErrorCodes.NoVersion] = "Save a version of the request before you submit it.",
        [ChangeRequestErrorCodes.TooManyVersions] = "This request has reached its limit of versions. Cancel it and start a new request.",
        [ChangeRequestErrorCodes.ParameterInvalid] = "A parameter name isn't valid. Check the parameters and try again.",
        [ChangeRequestErrorCodes.ApproverAlreadyDecided] = "You already approved this version. A production change needs its second approval from another approver.",
        [ChangeRequestErrorCodes.NotFound] = "This request doesn't exist, or you can't see it.",
        [ChangeRequestErrorCodes.EnvironmentNotFound] = "That environment doesn't exist, or you can't make requests for it.",
        [ChangeRequestErrorCodes.NotRequester] = "Only the person who made the request can change it.",
        [ChangeRequestErrorCodes.StackHasOpenRequest] = "Another open request already changes this instance. Finish or cancel that request first.",
        [ChangeRequestErrorCodes.NameInUse] = "This name is already in use in Azure. Choose a different one.",
        [ChangeRequestErrorCodes.NameNotChecked] = "The name couldn't be checked in Azure, so the request wasn't created. Try again in a moment.",
        [NameCheckFailureCodes.PermissionMissing] = NameCheckText.Refusals[NameCheckFailureCodes.PermissionMissing],
        [NameCheckFailureCodes.IdentityUnavailable] = NameCheckText.Refusals[NameCheckFailureCodes.IdentityUnavailable],
        [NameCheckFailureCodes.AzureRefused] = NameCheckText.Refusals[NameCheckFailureCodes.AzureRefused],
        [NameCheckFailureCodes.NameNotAccepted] = NameCheckText.Refusals[NameCheckFailureCodes.NameNotAccepted],
        [ChangeRequestErrorCodes.PreviewRequired] = "The latest version needs a successful preview first. Preview it, then try again.",
        [ChangeRequestErrorCodes.CreationKeyInUse] = "The change couldn't be saved. Reload the page and try again.",
        [ChangeRequestErrorCodes.DeploymentMismatch] = "The environment changed since you opened the request. Reload and save the version again.",
        [ChangeRequestErrorCodes.KeptValueChanged] = "A new version keeps the values that name the resources the stack manages, such as the database name. Use the values of the earlier version.",
        [ChangeRequestErrorCodes.ScriptsChanged] = "The platform's deployment scripts changed since this version was made. Save a new version and preview it.",
        [ChangeRequestErrorCodes.ReasonRequired] = "Write a reason for the requester.",
        [ChangeRequestErrorCodes.ReasonTooLong] = "A reason is at most 500 characters. Shorten it and try again.",
        [ChangeRequestErrorCodes.ReasonHoldsSecret] = "The reason holds text that looks like a secret. Remove it and try again.",
        [AgentErrors.ReviewRunning] = "The AI check is still running. Wait for it to finish.",
        [AgentErrors.TurnActive] = "The assistant is still answering in this request's conversation. Wait for it to finish, then submit.",
        [ReviewErrorCodes.NotDraftedByAssistant] = "This version wasn't drafted with the assistant, so the assistant can't check it or make its next version. Use the form.",
        [DraftErrorCodes.RequestMismatch] = "This conversation drafts another request. Start a new conversation for this one.",
        [DraftErrorCodes.Invalid] = "The draft isn't complete yet. Ask the assistant to finish it, then save again.",
        [DraftErrorCodes.EnvironmentNotAllowed] = "The draft's blueprint can't be used in its environment. Ask the assistant for another environment.",
        [DraftErrorCodes.TurnActive] = "Wait for the assistant to finish, then save.",
        [DraftErrorCodes.RequestEditedElsewhere] = "The request has a newer version made outside this conversation. Open the request and choose Create v2 with the assistant.",
        [DraftErrorCodes.VersionConflict] = "The draft changed in another tab. Reload to see the latest version.",
        [DraftErrorCodes.TargetsUnconfirmed] = "Confirm every resource the draft changes before you save it.",
        [DraftErrorCodes.NoDraft] = "There is no draft to save yet.",
        [DraftErrorCodes.TargetNotFound] = "That resource is no longer part of the draft. Reload to see the latest version.",
        [ReviewErrorCodes.CheckRequired] = "The draft is checked before it is submitted. Use Submit for approval to start the AI check.",
        [ReviewErrorCodes.AnswersMissing] = "Answer every finding of the AI check, and acknowledge the ones for your information, before you submit.",
        [ReviewErrorCodes.AlreadyAnswered] = "This finding already has another answer. Reload the page to see it.",
        [ReviewErrorCodes.AnswerInvalid] = "The AI check changed since the page showed it. Reload the page and answer again.",
        [ChangeRequestErrorCodes.ReasonScanTooLong] = "The check for secrets in the reason couldn't finish because the reason is too long for it. Shorten it and try again.",
        [ChangeRequestErrorCodes.ReasonScanOutOfTime] = "The check for secrets in the reason couldn't finish because it ran out of time. Try again.",
        [ChangeRequestErrorCodes.ScriptUnavailable] = "The scripts are ready once the latest version has a preview.",
        [ChangeRequestErrorCodes.ScriptsNotApproved] = "Scripts are downloaded once the request is approved. Until then, read them on this page.",
        [ChangeRequestErrorCodes.DownloadTokenInvalid] = "That download link has expired or was already used. Download the scripts again from the request page.",
        [ChangeRequestErrorCodes.ApprovalsMissing] = "The approved version has fewer approvals than its environment needs now: production needs two approvers. The requester can save a new version and have it approved again.",
        [SettingErrorCodes.VersionConflict] = "The setting changed since you opened the page. Reload it to see its value.",
        [SettingErrorCodes.CreationKeyRequired] = "The change couldn't be saved. Reload the page and try again.",
        [SettingErrorCodes.CreationKeyInUse] = "The change couldn't be saved. Reload the page and try again.",
        [SettingErrorCodes.ReasonRequired] = "Write why you change this setting.",
        [SettingErrorCodes.ReasonTooLong] = "A reason is at most 500 characters. Shorten it and try again.",
        [SettingErrorCodes.ReasonHoldsSecret] = "The reason holds text that looks like a secret. Remove it and try again.",
        [SettingErrorCodes.ReasonScanTooLong] = "The check for secrets in the reason couldn't finish because the reason is too long for it. Shorten it and try again.",
        [SettingErrorCodes.ReasonScanOutOfTime] = "The check for secrets in the reason couldn't finish because it ran out of time. Try again.",
        [ChangeRequestErrorCodes.NotAnApprover] = "Only an Admin who approved this version runs it.",
        [PlatformRunCodes.ExecutionOff] = "Platform execution is off, so nothing runs. An Admin turns it on in Settings; until then, run the approved scripts yourself and mark the request as run.",
        [PlatformRunCodes.BundleChanged] = "What would run is no longer exactly what was approved, so nothing ran. The requester saves a new version, and it is previewed and approved again.",
        [PlatformRunCodes.ResourceExists] = "A resource the approved preview creates already exists in Azure, so nothing ran. The requester saves a new version, which is previewed and approved again.",
        [PlatformRunCodes.AzureChanged] = "Azure no longer matches the approved preview, so nothing ran. The requester saves a new version, which is previewed and approved again.",
        [PlatformRunCodes.DeletesWhatTheBlueprintKeeps] = "Azure says this version would now delete a resource the stack must keep, so nothing ran. The requester saves a new version that keeps the names the deployed resources have, and it is previewed and approved again.",
        [PlatformRunCodes.CouldNotCheck] = "Azure couldn't be compared with the approved preview, so nothing ran. Try again in a moment.",
        [PlatformRunCodes.ApprovedPreviewMissing] = "The version was previewed again after its approval, so the run has no approved preview to compare Azure with, and nothing ran. The requester saves a new version, which is previewed and approved again.",
        [PlatformRunCodes.CheckStillOpen] = "A check of an earlier run is still running, so nothing ran. Run once it finishes.",
        [PlatformRunCodes.RunInProgress] = "The platform is running this request; the check after its run follows it, so Verify again waits until the run ends.",
        [PlatformRunCodes.IdentityUnavailable] = "The platform's deployment identity couldn't sign in to Azure, so nothing reached Azure and nothing changed. An Admin checks the platform's Azure setup.",
        [PlatformRunCodes.Succeeded] = "Azure finished the deployment. The check after the run compares Azure with what was approved.",
        [PlatformRunCodes.DeploymentFailed] = "The deployment failed in Azure. Retry runs the same version again; Fix as new version changes it.",
        [PlatformRunCodes.AzureRefused] = "Azure refused the deployment before changing anything, so the request is approved again.",
        [PlatformRunCodes.AzureUnavailable] = "Azure didn't answer clearly; the platform asks it again.",
        [PlatformRunCodes.NotStarted] = "The run didn't start before it expired, so nothing reached Azure and the request is approved again.",
        [PlatformRunCodes.ResultUnknown] = "The run's result isn't known yet. Reload the page: the platform's run and the check after it settle it.",
        [PlatformRunCodes.CreationKeyRequired] = "The run couldn't be queued. Reload the page and try again.",
        [PlatformRunCodes.ReferenceInvalid] = "The run couldn't be queued. Reload the page and try again.",
        [PlatformRunCodes.VersionConflict] = "The run changed while the page was open. Reload the page to see it.",
        [PlatformRunCodes.NotAllowedInStatus] = "The run has already ended. Reload the page to see how.",
        [PlatformRunCodes.OpenExists] = "This request already has a platform run in progress. Reload the page to see it.",
        [ChangeRequestErrorCodes.TooManyRuns] = "This version was run as many times as a version may be. Fix it as a new version, which needs a new approval.",
        [ChangeRequestErrorCodes.NewerRunOnStack] = "Another request was run on this instance after this one. Running this version again would undo it, so it can't be retried. Fix it as a new version instead.",
        [VerificationErrorCodes.OpenExists] = "A check of an earlier run is still running. Mark the request as run once it finishes.",
        [RequestScope.MemberRequiredCode] = "Your account has no Microsoft Entra object ID, so the requests you may see can't be worked out. Sign in again; if this keeps happening, tell an Admin.",
        [PreviewErrorCodes.CreationKeyRequired] = "The preview couldn't be queued. Reload the page and try again.",
        [PreviewErrorCodes.ReferenceInvalid] = "The preview couldn't be queued. Reload the page and try again.",
        [PreviewErrorCodes.DeploymentInvalid] = "The stored deployment of this version can't be read. Save a new version.",
        [PreviewErrorCodes.VersionConflict] = ChangedElsewhere,
        [PreviewErrorCodes.NotAllowedInStatus] = "A closed request isn't previewed.",
        [PreviewErrorCodes.RequestNotFound] = "This request doesn't exist, or you can't see it.",
        [PreviewErrorCodes.VersionNotFound] = ChangedElsewhere,
        [PreviewErrorCodes.NotAuthor] = "Only the person who wrote this version can preview it.",
        [PreviewErrorCodes.BundleMismatch] = ChangedElsewhere,
        [PreviewErrorCodes.RunNotFound] = "That preview doesn't exist. Reload the page.",
        [PreviewErrorCodes.EnvironmentMismatch] = "The environment changed since you opened the request. Reload and save the version again.",
        [PreviewErrorCodes.CreationKeyInUse] = "The preview couldn't be queued. Reload the page and try again.",
        [PreviewErrorCodes.TooManyOpen] = "You already have 5 previews waiting or running. Wait for one to finish, then try again.",
        [PreviewErrorCodes.OpenRunExists] = "This version already has a preview waiting or running.",
        [PreviewErrorCodes.RoleNotAllowed] = "Your role can't preview requests. Ask an Admin for the Requester role.",
        [PreviewFailureCodes.AzureError] = "Azure refused the preview. Change the parameters and preview again.",
        [PreviewFailureCodes.IdentityUnavailable] = "The preview couldn't sign in to Azure. Try again later; an Admin may need to check the preview identity.",
        [PreviewFailureCodes.TimedOut] = "The preview took too long and stopped. Preview again.",
        [PreviewFailureCodes.BundleChanged] = "The deployment changed since this version was made. Save a new version and preview it.",
        [PreviewFailureCodes.DeletesWhatTheBlueprintKeeps] = "This version would delete a resource the stack must keep, such as a database under another name. Keep the names the deployed resources have, save a new version and preview it.",
        [PreviewFailureCodes.Error] = "The preview failed. Preview again in a moment.",
        [DeploymentErrorCodes.BlueprintUnknown] = "That blueprint isn't available any more. Choose another one.",
        [DeploymentErrorCodes.ParameterRepeated] = "A parameter was given twice. Check the parameters and try again.",
        [DeploymentErrorCodes.ProjectKeyInvalid] = "This project's key can't name a deployment. Ask an Admin to check the project.",
        [DeploymentErrorCodes.EnvironmentIdInvalid] = "That environment can't take a deployment. Choose another one.",
        [DeploymentErrorCodes.EnvironmentNameInvalid] = "This environment's name can't go into a deployment. Ask an Admin to check it.",
        [DeploymentErrorCodes.RequestIdInvalid] = "The change couldn't be saved. Reload the page and try again.",
        [DeploymentErrorCodes.StackNameInvalid] = "The instance name, project key and blueprint together make a name Azure would refuse. Use a shorter instance name.",
        [DeploymentErrorCodes.StackSettingsInvalid] = "The deployment's stack settings aren't valid. Tell an Admin.",
        [DeploymentErrorCodes.SecretInParameters] = "A parameter holds text that looks like a secret. Secrets never go into a request; remove it and try again.",
        [DeploymentErrorCodes.ParametersScanTooLong] = "The check for secrets in the parameters couldn't finish because they are too long for it. Shorten them and try again.",
        [DeploymentErrorCodes.ParametersScanOutOfTime] = "The check for secrets in the parameters couldn't finish because it ran out of time. Try again.",
        [DeploymentErrorCodes.ScriptScanTooLong] = "The scripts weren't made: the check for secrets in the parameters couldn't finish because they are too long for it. Save a version with shorter values.",
        [DeploymentErrorCodes.ScriptScanOutOfTime] = "The scripts weren't made: the check for secrets in the parameters couldn't finish because it ran out of time. Try again.",
        [DeploymentErrorCodes.ResourceGroupNotScriptSafe] = "This environment's resource group name can't be used in a deployment script. Ask an Admin to check it.",
        [DeploymentErrorCodes.UnmanageModeNotPreviewable] = "This deployment would delete what it no longer manages, which its blueprint doesn't allow.",
        [BlueprintErrorCodes.ParameterMissing] = "Fill in every parameter.",
        [BlueprintErrorCodes.ParameterUnknown] = "A parameter isn't one this blueprint takes. Reload the page and try again.",
        [BlueprintErrorCodes.ParameterLength] = "A parameter is too short or too long. Check the lengths shown under each field.",
        [BlueprintErrorCodes.ParameterCharacters] = "A parameter holds characters this blueprint doesn't allow. Check the hints under each field.",
        [BlueprintErrorCodes.ParameterNotAllowed] = "A parameter has a value this blueprint doesn't offer. Pick one from its list.",
        [BlueprintErrorCodes.ParameterPattern] = "A parameter doesn't follow its rule. Check the hints under each field.",
        [BlueprintErrorCodes.AddressInvalid] = "An address list holds an entry that isn't one IPv4 address. Separate single addresses with commas, with no spaces or ranges.",
        [BlueprintErrorCodes.AddressNotPublic] = "An address list holds a private, loopback, reserved or 0.0.0.0 address. Use public addresses only.",
        [BlueprintErrorCodes.AddressRepeated] = "An address list names the same address twice. List each address once.",
        [BlueprintErrorCodes.TooManyAddresses] = "An address list holds more addresses than the blueprint allows. Check the hint under the field.",
        [TemplateGateCodes.Malformed] = TemplateRefused,
        [TemplateGateCodes.TooLarge] = TemplateRefused,
        [TemplateGateCodes.DeploymentScript] = TemplateRefused,
        [TemplateGateCodes.TemplateLink] = TemplateRefused,
        [TemplateGateCodes.ListInOutput] = TemplateRefused,
        [TemplateGateCodes.ReferenceInOutput] = TemplateRefused,
        [TemplateGateCodes.ResourceReadNotAllowed] = TemplateRefused,
        [TemplateGateCodes.RoleNotAllowed] = TemplateRefused,
        [TemplateGateCodes.ResourceTypeNotAllowed] = TemplateRefused,
        [TemplateGateCodes.ApiVersionNotAllowed] = TemplateRefused,
        [TemplateGateCodes.Module] = TemplateRefused,
        [TemplateGateCodes.Extension] = TemplateRefused,
        [TemplateGateCodes.PolicyExemption] = TemplateRefused,
        [TemplateGateCodes.SecretLiteral] = TemplateRefused,
        [TemplateGateCodes.SecretScanTooLong] = "The platform's check for secrets in the blueprint's template couldn't finish because the template is too long for it. Tell an Admin.",
        [TemplateGateCodes.SecretScanOutOfTime] = "The platform's check for secrets in the blueprint's template couldn't finish because it ran out of time. Try again, and tell an Admin if it keeps happening.",
        [ProjectErrorCodes.EnvironmentHasChangeRequests] = "This environment has change requests, which are kept for the record, so it can't be removed.",
        [ProjectErrorCodes.EnvironmentHasOpenChangeRequests] = "This environment has open change requests, so it can't start or stop being production. Wait until they close.",
        [AuthErrorCodes.AccountUnverified] = "Microsoft Entra ID couldn't confirm your account, so nothing was saved. Try again in a moment.",
        [AuthErrorCodes.StepUpRequired] = "This needs a fresh sign-in with Microsoft first, so nothing was saved. Try again.",
        [AuthErrorCodes.StepUpExpired] = "Your verification with Microsoft is more than five minutes old, so nothing was saved. Try again to verify once more.",
        [AuthErrorCodes.StepUpWithoutMfa] = "Microsoft didn't report a second factor for your verification, so nothing was saved. Verify again and use one, such as the Microsoft Authenticator app. If Microsoft doesn't ask you for one, ask an Admin to require MFA for your account.",
        [AuthErrorCodes.StepUpSubjectInvalid] = "The change couldn't be saved. Reload the page and try again.",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <returns>Null for kinds the page words itself.</returns>
    public static UserMessage? Translate(DomainException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code == AuthErrorCodes.SessionEnded ? SessionEnded
            : error.Code == AuthErrorCodes.AccountRevoked ? AccountChanged
            : error.Kind == DomainErrorKind.Forbidden ? Forbidden
            : null;
    }

    /// <returns>The English message for a refusal the request pages show; null for a code they don't know.</returns>
    public static string? Describe(string code) => Messages.GetValueOrDefault(code);

    /// <summary>Whether the refusal means the page shows an older state than the server holds.</summary>
    public static bool IsStale(string code) => Messages.GetValueOrDefault(code) == ChangedElsewhere;
}
