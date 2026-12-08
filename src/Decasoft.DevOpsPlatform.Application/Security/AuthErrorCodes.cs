namespace Decasoft.DevOpsPlatform.Application.Security;

public static class AuthErrorCodes
{
    public const string SessionEnded = "auth.session_ended";
    public const string Forbidden = "auth.forbidden";
    public const string AccountRevoked = "auth.account_revoked";
    public const string AccountUnverified = "auth.account_unverified";
    public const string StepUpRequired = "auth.step_up_required";
    public const string StepUpExpired = "auth.step_up_expired";
    public const string StepUpWithoutMfa = "auth.step_up_without_mfa";
    public const string StepUpSubjectInvalid = "auth.step_up_subject_invalid";
}
