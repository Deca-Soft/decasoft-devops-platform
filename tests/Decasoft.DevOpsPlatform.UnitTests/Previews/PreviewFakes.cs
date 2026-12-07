using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Previews;

/// <summary>
/// The preview tables, the request it reads and the audit ledger, as one database: rows added in a transaction are seen by
/// others only once it commits, and an operation that throws leaves no added row behind.
/// </summary>
internal sealed class FakePreviewStore : IPreviewRunRepository, IChangeRequestRepository, IAuditEntryRepository, IUnitOfWork
{
    private readonly List<PreviewRun> _pendingRuns = [];
    private readonly List<AuditEntry> _pendingAudit = [];
    private readonly List<AuditEntry> _uncommittedAudit = [];
    private int _transactions;
    private int _nextRunId = 1;
    private int _nextAuditId = 1;

    public List<ChangeRequest> Requests { get; } = [];

    public List<PreviewRun> Runs { get; } = [];

    /// <summary>Committed entries only.</summary>
    public List<AuditEntry> Audit { get; } = [];

    public int Commits { get; private set; }

    public void Add(PreviewRun run) => _pendingRuns.Add(run);

    public void Add(AuditEntry entry) => _pendingAudit.Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) => Task.FromResult(Audit.Any(a => a.CreationKey == creationKey));

    public Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.Id == previewRunId));

    public Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.CreationKey == creationKey));

    public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.FirstOrDefault(r => r.ClaimKey == claimKey));

    public Task<PreviewRun?> GetNextQueuedForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.Status == PreviewRunStatus.Queued && r.ExpiresAtUtc > nowUtc).OrderBy(r => r.Id).FirstOrDefault());

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Runs.Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber)
            .OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Where(r => r.Id == changeRequestId).AsQueryable().Select(selector).FirstOrDefault());

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        foreach (var run in _pendingRuns)
        {
            if (Runs.Any(r => r.CreationKey == run.CreationKey))
            {
                _pendingRuns.Clear();
                throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
            }

            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Id))!.SetValue(run, _nextRunId++);
            Runs.Add(run);
        }

        _pendingRuns.Clear();
        foreach (var entry in _pendingAudit)
        {
            typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _nextAuditId++);
            _uncommittedAudit.Add(entry);
        }

        _pendingAudit.Clear();
        if (_transactions == 0)
        {
            Commit();
        }

        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        var runsBefore = Runs.ToList();
        _transactions++;
        try
        {
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
        }
        catch
        {
            Runs.Clear();
            Runs.AddRange(runsBefore);
            _pendingRuns.Clear();
            _pendingAudit.Clear();
            _uncommittedAudit.Clear();
            throw;
        }
        finally
        {
            _transactions--;
        }

        Commit();
    }

    private void Commit()
    {
        Audit.AddRange(_uncommittedAudit);
        _uncommittedAudit.Clear();
        Commits++;
    }

    void IChangeRequestRepository.Add(ChangeRequest request) => throw new NotSupportedException();

    Task<ChangeRequest?> IChangeRequestRepository.GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ChangeRequest?> IChangeRequestRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>A preview that answers what it is told to, and records what the database held when Azure was called.</summary>
internal sealed class FakePreviewService(FakePreviewStore store) : IPreviewService
{
    public Func<PreparedDeployment, PreviewResult> Answer { get; set; } = _ => new PreviewResult([]);

    /// <summary>For each call, whether the queued run's audit entry was already committed.</summary>
    public List<bool> AuditCommittedAtCall { get; } = [];

    public List<PreparedDeployment> Calls { get; } = [];

    public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        Calls.Add(deployment);
        AuditCommittedAtCall.Add(store.Audit.Any(a => a.Action == AuditEntry.ChangeRequestPreviewQueued
            && a.PreviewRunId is { } runId && store.Runs.Any(r => r.Id == runId && r.Status == PreviewRunStatus.Running)));
        return Task.FromResult(Answer(deployment));
    }
}

internal sealed class PreviewUser(int userId, params string[] roles) : ICurrentUser
{
    public int UserId => userId;

    public Guid ObjectId { get; } = Guid.NewGuid();

    public IReadOnlyList<string> Roles => roles;
}

internal sealed class CountingTrigger : IPreviewQueueTrigger
{
    public int Requests { get; private set; }

    public void RequestRun() => Requests++;
}
