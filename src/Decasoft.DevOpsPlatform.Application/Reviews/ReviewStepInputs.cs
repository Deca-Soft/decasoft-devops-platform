using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <param name="Version">What the input was built from; <c>complete</c> validates the output against the same rows and draft.</param>
public sealed record ReviewStepInput(ReviewInput Input, ReviewedVersion Version, IReadOnlyList<CheckedField> Fields, IReadOnlyList<ChainFinding> Findings);

internal sealed record ChainVersion(int ChangeRequestId, int RequestVersion, ReviewSide Side);

/// <summary>A reviewer step's input (docs/23 §4.4 "Steps 1–3"), built the same way at enqueue, at claim and at <c>complete</c>.</summary>
public sealed class ReviewStepInputs(IReviewRepository reviews, ReviewedVersions versions, AgentLimits limits)
{
    /// <returns>Null when the chain's version can no longer be read: its conversation is gone.</returns>
    public async Task<ReviewStepInput?> BuildAsync(int chainId, ReviewerRole role, CancellationToken cancellationToken)
    {
        var chain = await reviews.GetChainAsync(chainId, c => new ChainVersion(c.ChangeRequestId, c.RequestVersion, c.Side), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A review step's chain is never deleted while its turn exists.");
        if (await versions.LoadAsync(chain.ChangeRequestId, chain.RequestVersion, cancellationToken).ConfigureAwait(false) is not { } version)
        {
            return null;
        }

        var step = role.Step();
        var findings = await reviews.ListFindingsAsync(chainId, cancellationToken).ConfigureAwait(false);
        var evidence = step == ReviewChainRules.LastStep ? await reviews.ListEvidenceAsync(chainId, cancellationToken).ConfigureAwait(false) : null;
        var fields = StepZero.Run(version.StepZero).Fields;
        var earlier = findings
            .Where(f => f.Step < step && !f.IsDispute)
            .Select(f => new ReviewInputFinding(f.Id, f.Step, f.Code, f.Tier, f.Field, f.Step == 2 ? evidence?.GetValueOrDefault(f.Id) : null))
            .ToList();
        var input = ReviewInputBuilder.Build(role, version.Rows, version.Draft, fields, earlier, limits.ReviewMaxInputBytes, limits.ReviewRecentMessages);
        return new ReviewStepInput(input, version, fields, findings);
    }
}
