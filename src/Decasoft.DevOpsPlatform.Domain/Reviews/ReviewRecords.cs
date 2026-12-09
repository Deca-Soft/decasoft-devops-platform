using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>
/// One run of the submit check on a request version and side (docs/23 §4.4 "Storage"). The review tables are insert-only change
/// records with no <c>Version</c> (docs/17 "Concurrency").
/// </summary>
public sealed class ReviewChain
{
    private ReviewChain()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public int ChangeRequestId { get; private set; }

    public int RequestVersion { get; private set; }

    public ReviewSide Side { get; private set; }

    public int Run { get; private set; }

    public int StartedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static ReviewChain Start(Guid creationKey, int changeRequestId, int requestVersion, ReviewSide side, int run, int startedByUserId, DateTimeOffset nowUtc)
    {
        if (creationKey == Guid.Empty || changeRequestId < 1 || requestVersion < 1 || !Enum.IsDefined(side) || run < 1 || startedByUserId < 1)
        {
            throw Invalid("A chain needs its key, its request version, its side, its run and who started it.");
        }

        return new ReviewChain
        {
            CreationKey = creationKey,
            ChangeRequestId = changeRequestId,
            RequestVersion = requestVersion,
            Side = side,
            Run = run,
            StartedByUserId = startedByUserId,
            CreatedAtUtc = nowUtc.ToUniversalTime(),
        };
    }

    internal static DomainException Invalid(string message) => new(ReviewErrorCodes.RecordInvalid, DomainErrorKind.Validation, message);
}

/// <summary>A reviewer step's turn was enqueued; <see cref="TurnId"/> is not a foreign key, since turns follow the conversation's retention.</summary>
public sealed class ReviewStepStart
{
    private ReviewStepStart()
    {
    }

    public int Id { get; private set; }

    public int ChainId { get; private set; }

    public int Step { get; private set; }

    public ReviewerRole ReviewerRole { get; private set; }

    public int TurnId { get; private set; }

    public byte[] InputSha256 { get; private set; } = [];

    public DateTimeOffset StartedAtUtc { get; private set; }

    public static ReviewStepStart Record(int chainId, ReviewerRole role, int turnId, byte[] inputSha256, DateTimeOffset nowUtc)
    {
        if (chainId < 1 || !Enum.IsDefined(role) || turnId < 1 || inputSha256 is not { Length: 32 })
        {
            throw ReviewChain.Invalid("A step start needs its chain, its reviewer, its turn and its input's hash.");
        }

        return new ReviewStepStart { ChainId = chainId, Step = role.Step(), ReviewerRole = role, TurnId = turnId, InputSha256 = inputSha256, StartedAtUtc = nowUtc.ToUniversalTime() };
    }
}

/// <summary>How one step of a chain ended, step 0 included; every step gets exactly one (unique per chain and step).</summary>
public sealed class ReviewStepOutcomeRecord
{
    private ReviewStepOutcomeRecord()
    {
    }

    public int Id { get; private set; }

    public int ChainId { get; private set; }

    public int Step { get; private set; }

    public ReviewStepOutcome Outcome { get; private set; }

    public string? ReasonCode { get; private set; }

    public string? PromptVersion { get; private set; }

    public int RefusedFindingCount { get; private set; }

    public int CutCount { get; private set; }

    public DateTimeOffset CompletedAtUtc { get; private set; }

    public static ReviewStepOutcomeRecord Record(int chainId, StepEnd end, string? promptVersion, int refusedFindingCount, int cutCount, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(end);
        if (chainId < 1 || end.Step is < 0 or > ReviewChainRules.LastStep || !Enum.IsDefined(end.Outcome)
            || (end.ReasonCode is not null && !IsStableCode(end.ReasonCode))
            || (promptVersion is not null && (end.Step == 0 || !AgentPromptVersion.IsPromptVersion(promptVersion)))
            || refusedFindingCount < 0 || cutCount < 0)
        {
            throw ReviewChain.Invalid("A step outcome needs its chain, a step from 0 to 3, a known outcome and stable codes.");
        }

        return new ReviewStepOutcomeRecord
        {
            ChainId = chainId,
            Step = end.Step,
            Outcome = end.Outcome,
            ReasonCode = end.ReasonCode,
            PromptVersion = promptVersion,
            RefusedFindingCount = refusedFindingCount,
            CutCount = cutCount,
            CompletedAtUtc = nowUtc.ToUniversalTime(),
        };
    }

    private static bool IsStableCode(string code) =>
        code.Length is > 0 and <= AgentTurn.ErrorCodeMaxLength && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_');
}

/// <summary>A finding of step 0 or a reviewer, or reviewer 3's dispute of one; never shown with evidence to the approver.</summary>
public sealed class ReviewFinding
{
    public const int FieldMaxLength = 256;

    public const int CodeMaxLength = 64;

    public const int EvidenceRefsMaxLength = 16_384;

    private ReviewFinding()
    {
    }

    public int Id { get; private set; }

    public int ChainId { get; private set; }

    public int Step { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public ReviewFindingTier Tier { get; private set; }

    public string Field { get; private set; } = string.Empty;

    public byte[] SubjectSha256 { get; private set; } = [];

    public string EvidenceRefsJson { get; private set; } = "[]";

    public int? DisputesFindingId { get; private set; }

    public int? DuplicateOfFindingId { get; private set; }

    public static ReviewFinding Record(int chainId, int step, string code, ReviewFindingTier tier, string field, byte[] subjectSha256, string evidenceRefsJson, int? duplicateOfFindingId = null, int? disputesFindingId = null)
    {
        if (chainId < 1 || step is < 0 or > ReviewChainRules.LastStep || !ReviewFindingCodes.IsKnown(code) || !Enum.IsDefined(tier)
            || string.IsNullOrEmpty(field) || field.Length > FieldMaxLength || subjectSha256 is not { Length: 32 }
            || string.IsNullOrEmpty(evidenceRefsJson) || evidenceRefsJson.Length > EvidenceRefsMaxLength
            || duplicateOfFindingId < 1 || disputesFindingId < 1 || (disputesFindingId is not null && step != ReviewChainRules.LastStep))
        {
            throw ReviewChain.Invalid("A finding needs its chain, a step from 0 to 3, a known code, its field and its subject; only reviewer 3 disputes.");
        }

        return new ReviewFinding
        {
            ChainId = chainId,
            Step = step,
            Code = code,
            Tier = tier,
            Field = field,
            SubjectSha256 = subjectSha256,
            EvidenceRefsJson = evidenceRefsJson,
            DuplicateOfFindingId = duplicateOfFindingId,
            DisputesFindingId = disputesFindingId,
        };
    }
}

/// <summary>The one click that acknowledges every informational finding of a chain.</summary>
public sealed class ReviewInformationalAck
{
    private ReviewInformationalAck()
    {
    }

    public int Id { get; private set; }

    public int ChainId { get; private set; }

    public int UserId { get; private set; }

    public DateTimeOffset AcknowledgedAtUtc { get; private set; }

    public static ReviewInformationalAck Record(int chainId, int userId, DateTimeOffset nowUtc) =>
        chainId < 1 || userId < 1
            ? throw ReviewChain.Invalid("An acknowledgement needs its chain and who gave it.")
            : new ReviewInformationalAck { ChainId = chainId, UserId = userId, AcknowledgedAtUtc = nowUtc.ToUniversalTime() };
}

/// <summary>
/// The daily cap's counter of chain starts per user and UTC day. Not an aggregate and no <c>Version</c>: created by its natural key
/// and changed only by one conditional <c>UPDATE</c> (docs/23 §4.4 "Limits").
/// </summary>
public sealed class ReviewChainStart
{
    private ReviewChainStart()
    {
    }

    public int Id { get; private set; }

    public int UserId { get; private set; }

    public DateOnly Day { get; private set; }

    public int Count { get; private set; }

    public static ReviewChainStart For(int userId, DateOnly day) =>
        userId < 1 ? throw ReviewChain.Invalid("A chain start count needs its user.") : new ReviewChainStart { UserId = userId, Day = day };
}
