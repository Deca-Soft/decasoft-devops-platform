using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <param name="Version">What the input was built from; <c>complete</c> validates the output against the same rows and draft.</param>
public sealed record ReviewStepInput(ReviewInput Input, ReviewedVersion Version, IReadOnlyList<CheckedField> Fields, IReadOnlyList<ChainFinding> Findings);

/// <param name="Json">The input the reviewer reads; null when <paramref name="ErrorCode"/> says why it can't be built.</param>
public sealed record ReviewClaimInput(string? Json, string? ErrorCode);

internal sealed record ChainVersion(int ChangeRequestId, int RequestVersion, ReviewSide Side);

/// <summary>A reviewer step's input (docs/23 §4.4 "Steps 1–3"), built the same way at enqueue, at claim and at <c>complete</c>.</summary>
public sealed class ReviewStepInputs(IReviewRepository reviews, ReviewedVersions versions, AgentLimits limits)
{
    /// <summary>What the claim gives the Agents host for a review turn; the host ends the step with the code when there is no input.</summary>
    /// <returns>Null for a chat turn.</returns>
    public async Task<ReviewClaimInput?> ForClaimAsync(LeasedTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        if (turn.ChainId is not { } chainId || !Enum.TryParse<ReviewerRole>(turn.ReviewerRole, ignoreCase: false, out var role))
        {
            return null;
        }

        var built = await BuildAsync(chainId, role, cancellationToken).ConfigureAwait(false);
        return built is null ? new(null, ReviewErrorCodes.VersionUnreadable)
            : built.Input.Json is { } json ? new(json, null)
            : new(null, ReviewErrorCodes.InputTooLarge);
    }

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
