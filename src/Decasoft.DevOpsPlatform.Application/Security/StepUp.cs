using System.Globalization;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>
/// What a step-up verification covers besides its action (docs/12 "Sign-in and step-up verification"): a verification for one
/// request's bundle approves neither another request nor another bundle.
/// </summary>
public sealed record StepUpSubject
{
    public const int MaxLength = 200;

    private StepUpSubject(string value) => Value = value;

    public string Value { get; }

    /// <exception cref="DomainException">The bundle hash can't name a subject.</exception>
    public static StepUpSubject Approval(int changeRequestId, string bundleHash) =>
        Parse(string.Create(CultureInfo.InvariantCulture, $"request:{changeRequestId}:{bundleHash}")) is { } subject
            ? subject
            : throw new DomainException(AuthErrorCodes.StepUpSubjectInvalid, DomainErrorKind.Validation, "The bundle hash can't name a step-up verification.");

    /// <summary>The same request and bundle as <see cref="Approval"/>: the verification's action tells a Run from an approval.</summary>
    /// <exception cref="DomainException">The bundle hash can't name a subject.</exception>
    public static StepUpSubject Run(int changeRequestId, string bundleHash) => Approval(changeRequestId, bundleHash);

    /// <summary>A change of one platform setting: a verification for one setting changes no other.</summary>
    /// <exception cref="DomainException">The name can't name a subject.</exception>
    public static StepUpSubject Setting(string settingName) =>
        Parse($"setting:{settingName}") is { } subject
            ? subject
            : throw new DomainException(AuthErrorCodes.StepUpSubjectInvalid, DomainErrorKind.Validation, "The setting's name can't name a step-up verification.");

    /// <returns>Null for text no subject is made of: it travels in a URL and a cookie.</returns>
    public static StepUpSubject? Parse(string? value) =>
        value is not null && value.Length <= MaxLength && value.All(IsAllowed) ? new StepUpSubject(value) : null;

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.';
}

/// <param name="AuthenticatedAtUtc">The verification token's <c>auth_time</c>.</param>
/// <param name="Methods">The verification token's <c>amr</c> values; <c>mfa</c> among them means a second factor was done.</param>
public sealed record StepUpProof(AppAction Action, StepUpSubject Subject, DateTimeOffset AuthenticatedAtUtc, IReadOnlyList<string> Methods);

/// <summary>The step-up verification the operation's session carries; null when it carries none.</summary>
public interface IStepUpEvidence
{
    StepUpProof? Proof { get; }
}

/// <summary>Whether the operation's step-up verification covers this action on this subject now.</summary>
internal sealed class StepUpCheck(IStepUpEvidence evidence, TimeProvider time)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public const string SecondFactor = "mfa";

    /// <exception cref="DomainException">
    /// Forbidden: <see cref="AuthErrorCodes.StepUpRequired"/> with no verification for this action and subject,
    /// <see cref="AuthErrorCodes.StepUpExpired"/> when it is more than five minutes old, <see cref="AuthErrorCodes.StepUpWithoutMfa"/>
    /// when Entra ID reported no second factor for it.
    /// </exception>
    public void Demand(AppAction action, StepUpSubject subject)
    {
        if (evidence.Proof is not { } proof || proof.Action != action || proof.Subject != subject)
        {
            throw new DomainException(AuthErrorCodes.StepUpRequired, DomainErrorKind.Forbidden, "This action needs a fresh verification with Microsoft for it.");
        }

        // Both ways: a clock behind Entra ID's must not make a verification last longer.
        var age = time.GetUtcNow() - proof.AuthenticatedAtUtc;
        if (age > MaxAge || age < -MaxAge)
        {
            throw new DomainException(AuthErrorCodes.StepUpExpired, DomainErrorKind.Forbidden, "The verification for this action is more than five minutes old.");
        }

        if (!proof.Methods.Contains(SecondFactor, StringComparer.Ordinal))
        {
            throw new DomainException(AuthErrorCodes.StepUpWithoutMfa, DomainErrorKind.Forbidden, "Microsoft Entra ID reported no second factor for the verification.");
        }
    }
}
