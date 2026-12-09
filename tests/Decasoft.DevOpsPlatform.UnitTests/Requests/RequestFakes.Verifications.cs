using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The RunVerifications table: a row joins on save, its unique indexes refuse a duplicate key and a second open row for a request,
// and a transaction that throws takes back what it inserted.
internal sealed partial class FakeRequestStore
{
    private readonly List<RunVerification> _pendingVerifications = [];
    private readonly List<RunVerification> _uncommittedVerifications = [];

    public List<RunVerification> Verifications { get; } = [];

    public void Add(RunVerification verification) => _pendingVerifications.Add(verification);

    Task<RunVerification?> IRunVerificationRepository.GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken) =>
        Task.FromResult(Verifications.SingleOrDefault(v => v.Id == runVerificationId));

    Task<RunVerification?> IRunVerificationRepository.GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        Task.FromResult(Verifications.SingleOrDefault(v => v.ClaimKey == claimKey));

    public Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) =>
        Task.FromResult(Verifications.SingleOrDefault(v => v.ChangeRequestId == changeRequestId && IsOpenRow(v)));

    Task<RunVerification?> IRunVerificationRepository.GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Task.FromResult(Verifications
            .Where(v => (v.Status == VerificationStatus.Queued || (v.Status == VerificationStatus.Running && !skippedIds.Contains(v.Id)))
                && v.ExpiresAtUtc - nowUtc >= ExpiringRun<VerificationStatus>.MinimumTimeToStart)
            .OrderBy(v => v.Id)
            .FirstOrDefault());

    Task<DateTimeOffset?> IRunVerificationRepository.GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Verifications.Where(IsOpenRow).Select(v => (DateTimeOffset?)v.ExpiresAtUtc).Min());

    Task<IReadOnlyList<RunVerification>> IRunVerificationRepository.ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RunVerification>>([.. Verifications.Where(v => IsOpenRow(v) && v.ExpiresAtUtc <= nowUtc).OrderBy(v => v.Id).Take(RunVerification.ExpiredBatchSize)]);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Verifications.Where(v => v.ChangeRequestId == changeRequestId).OrderByDescending(v => v.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([.. Verifications
            .Where(v => v.ChangeRequestId == changeRequestId
                && !Verifications.Any(newer => newer.ChangeRequestId == v.ChangeRequestId && newer.VersionNumber == v.VersionNumber && newer.Attempt == v.Attempt && newer.Id > v.Id))
            .OrderByDescending(v => v.VersionNumber).ThenByDescending(v => v.Attempt).Take(DevOpsPlatform.Domain.Requests.ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    private static bool IsOpenRow(RunVerification verification) => verification.Status is VerificationStatus.Queued or VerificationStatus.Running;

    private void SaveVerifications()
    {
        foreach (var verification in _pendingVerifications)
        {
            if (Verifications.Any(v => v.CreationKey == verification.CreationKey))
            {
                throw Duplicate();
            }

            if (Verifications.Any(v => v.ChangeRequestId == verification.ChangeRequestId && IsOpenRow(v)))
            {
                throw new DomainException(VerificationErrorCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a verification waiting or running.");
            }

            typeof(RunVerification).GetProperty(nameof(RunVerification.Id))!.SetValue(verification, Verifications.Count + 1);
            Verifications.Add(verification);
            _uncommittedVerifications.Add(verification);
        }

        _pendingVerifications.Clear();
    }

    private void RollBackVerifications()
    {
        Verifications.RemoveAll(_uncommittedVerifications.Contains);
        _uncommittedVerifications.Clear();
        _pendingVerifications.Clear();
    }
}

/// <summary>The scope's actor seam as the host's OperationUser offers it: who each ActAs named, in order.</summary>
internal sealed class RecordingJobActor : IJobActor
{
    public List<int> ActedAs { get; } = [];

    public void ActAs(int userId) => ActedAs.Add(userId);
}

/// <summary>Azure for a verification: answers what a test set, counts the calls, and can hold them or fail them.</summary>
internal sealed class FakeVerificationReader : IRunVerificationReader
{
    /// <summary>By default one template resource Azure holds as approved: no difference.</summary>
    public List<ComparedChange> Changes { get; set; } = [new("/subscriptions/0000/resourceGroups/rg/providers/Microsoft.Storage/storageAccounts/st1", PreviewChangeKind.NoChange, [])];

    public StackReading? Stack { get; set; } = new("succeeded", []);

    public VerificationFailedException? Failure { get; set; }

    /// <summary>While set and not completed, every read waits for it, as a slow Azure call would.</summary>
    public TaskCompletionSource? Held { get; set; }

    public int Calls { get; private set; }

    /// <summary>Completed by the first read, so a test can stop a pass while the read is held.</summary>
    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken)
    {
        Calls++;
        Reached.TrySetResult();
        if (Held is { } held)
        {
            await held.Task.WaitAsync(cancellationToken);
        }

        return Failure is { } failure ? throw failure : Stack;
    }

    public Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        Calls++;
        return Failure is { } failure ? throw failure : Task.FromResult<IReadOnlyList<ComparedChange>>([.. Changes]);
    }
}
