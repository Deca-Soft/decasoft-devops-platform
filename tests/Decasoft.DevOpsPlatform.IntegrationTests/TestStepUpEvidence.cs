using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The step-up verification of the next scope (DOP-43): none until a test sets one, as a session that never verified, so an
/// approval goes through only when its test verified for that request's bundle.
/// </summary>
internal sealed class TestStepUpEvidence : IStepUpEvidence
{
    public StepUpProof? Proof { get; private set; }

    /// <summary>A verification with a second factor for this approval, done at <paramref name="at"/>.</summary>
    public void VerifyFor(DecideRequestCommand command, DateTimeOffset at) =>
        Proof = new StepUpProof(AppAction.ApproveRequest, ChangeRequestApprovals.StepUpFor(command), at, ["pwd", "mfa"]);

    /// <summary>A verification with a second factor for this action and subject, done at <paramref name="at"/>.</summary>
    public void VerifyFor(AppAction action, StepUpSubject subject, DateTimeOffset at) => Proof = new StepUpProof(action, subject, at, ["pwd", "mfa"]);
}

internal static class TestStepUpEvidenceRegistration
{
    public static IServiceCollection AddTestStepUpEvidence(this IServiceCollection services) =>
        services.AddScoped<TestStepUpEvidence>().AddScoped<IStepUpEvidence>(sp => sp.GetRequiredService<TestStepUpEvidence>());
}
