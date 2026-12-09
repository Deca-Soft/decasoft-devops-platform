using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// Change requests and their preview runs for a host without a database. Rows are kept as added, as the immediate unit of work
/// commits; the unique keys the SQL schema holds are checked on add. Members come from the projects store, as the scope reads them.
/// </summary>
internal sealed class InMemoryRequests(InMemoryProjects projects, TimeProvider time) : IChangeRequestRepository, IPreviewRunRepository
{
    /// <summary>The notifications the request commands and the preview job add, read through this store's scopes.</summary>
    public InMemoryNotifications Notifications => field ??= new InMemoryNotifications(this);

    /// <summary>The verifications Mark as run and Verify again queue, which the preview job finishes.</summary>
    public InMemoryVerifications Verifications { get; } = new();

    public InMemoryPlatformRuns PlatformRuns { get; } = new();

    private readonly Lock _lock = new();
    private readonly List<ChangeRequest> _requests = [];
    private readonly List<PreviewRun> _runs = [];

    public IReadOnlyList<ChangeRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    public IReadOnlyList<PreviewRun> Runs
    {
        get
        {
            lock (_lock)
            {
                return [.. _runs];
            }
        }
    }

    public void ReplaceRepositories(IServiceCollection services)
    {
        services.RemoveAll<IChangeRequestRepository>();
        services.RemoveAll<IPreviewRunRepository>();
        services.AddSingleton<IChangeRequestRepository>(this);
        services.AddSingleton<IPreviewRunRepository>(this);
        Notifications.ReplaceRepository(services);
        Verifications.ReplaceRepository(services);
        PlatformRuns.ReplaceRepository(services);
    }

    /// <summary>A row written as the SQL repository would have stamped it: for seeds that need a fixed creation time.</summary>
    public void Insert(ChangeRequest request, DateTimeOffset createdAtUtc)
    {
        Add(request);
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.CreatedAtUtc))!.SetValue(request, createdAtUtc);
    }

    public void Insert(PreviewRun run) => ((IPreviewRunRepository)this).Add(run);

    public void Add(ChangeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_lock)
        {
            if (_requests.Any(r => r.CreationKey == request.CreationKey
                || (r.EnvironmentId == request.EnvironmentId && r.StackKey == request.StackKey && ChangeRequest.OpenStatuses.Contains(r.Status))))
            {
                throw Duplicate();
            }

            SetId(request, _requests.Count + 1);
            typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.CreatedAtUtc))!.SetValue(request, time.GetUtcNow());
            _requests.Add(request);
        }
    }

    public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => Locked(() => _requests.FirstOrDefault(r => r.Id == changeRequestId));

    public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) => GetForUpdateAsync(changeRequestId, cancellationToken);

    public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) => GetForUpdateAsync(changeRequestId, cancellationToken);

    public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Locked(() => _requests.FirstOrDefault(r => r.CreationKey == creationKey));

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        GetVisibleAsync(changeRequestId, RequestScope.All, selector, cancellationToken);

    public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked(() => Visible(scope).Where(r => r.Id == changeRequestId).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. Visible(scope).Where(r => changeRequestIds.Contains(r.Id)).OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    /// <summary>The requests <paramref name="scope"/> sees, as they are now: what the notification store filters by.</summary>
    public IReadOnlyList<ChangeRequest> VisibleTo(RequestScope scope)
    {
        lock (_lock)
        {
            return [.. Visible(scope)];
        }
    }

    public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. _requests.Where(r => r.ProjectId == projectId).OrderByDescending(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. Visible(scope).Where(r => r.RequesterUserId == requesterUserId).OrderByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    // This store stamps no modification time: a request's creation time stands in for it, as the projection's fallback does.
    public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. Visible(scope).Where(r => r.Status == status).OrderByDescending(r => r.ModifiedAtUtc ?? r.CreatedAtUtc).ThenByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. Visible(scope)
            .Where(r => r.Status == ChangeRequestStatus.Submitted && r.RequesterUserId != approverUserId && r.FirstApproverUserId != approverUserId)
            .OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. Visible(scope)
            .Where(r => r.Status == status && (requesterUserId is null || r.RequesterUserId == requesterUserId))
            .OrderBy(r => r.Id).Take(ChangeRequest.ListMaxCount + 1).AsQueryable().Select(selector)]);

    public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => Locked(() => _requests.Any(r => r.EnvironmentId == environmentId));

    public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) =>
        Locked(() => _requests.Any(r => r.EnvironmentId == environmentId && ChangeRequest.OpenStatuses.Contains(r.Status)));

    public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) =>
        Locked(() => _requests.Any(r => r.EnvironmentId == environmentId && r.StackKey == stackKey && ChangeRequest.OpenStatuses.Contains(r.Status)));

    public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
        Locked(() => _requests.Any(r => r.EnvironmentId == environmentId && r.StackKey == stackKey && r.Id != exceptChangeRequestId && r.Runs.Any(run => run.MarkedAtUtc > afterUtc)));

    void IPreviewRunRepository.Add(PreviewRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_lock)
        {
            if (_runs.Any(r => r.CreationKey == run.CreationKey) || (IsOpen(run) && _runs.Any(r => r.ChangeRequestId == run.ChangeRequestId && r.VersionNumber == run.VersionNumber && IsOpen(r))))
            {
                throw Duplicate();
            }

            typeof(PreviewRun).GetProperty(nameof(PreviewRun.Id))!.SetValue(run, _runs.Count + 1);
            _runs.Add(run);
        }
    }

    Task<PreviewRun?> IPreviewRunRepository.GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) => Locked(() => _runs.FirstOrDefault(r => r.Id == previewRunId));

    Task<PreviewRun?> IPreviewRunRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Locked(() => _runs.FirstOrDefault(r => r.CreationKey == creationKey));

    public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) => Locked(() => _runs.FirstOrDefault(r => r.ClaimKey == claimKey));

    public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) =>
        Locked(() => _runs.FirstOrDefault(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber && IsOpen(r)));

    public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(r => (r.Status == PreviewRunStatus.Queued || (r.Status == PreviewRunStatus.Running && !skippedRunIds.Contains(r.Id))) && r.ExpiresAtUtc - nowUtc >= PreviewRun.MinimumTimeToStart).OrderBy(r => r.Id).FirstOrDefault());

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(IsOpen).Select(r => (DateTimeOffset?)r.ExpiresAtUtc).Min());

    public Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<PreviewRun>>(() => [.. _runs.Where(r => IsOpen(r) && r.ExpiresAtUtc <= nowUtc).OrderBy(r => r.Id).Take(PreviewRun.ExpiredBatchSize)]);

    public Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Locked(() => _runs.Count(r => IsOpen(r) && r.RequestedByUserId == requestedByUserId && r.ExpiresAtUtc > nowUtc));

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Locked(() => _runs.Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber).OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    public Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
        IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken) =>
        Locked<IReadOnlyList<TResult>>(() => [.. _runs
            .Where(r => versionNumberByRequestId.TryGetValue(r.ChangeRequestId, out var number) && number == r.VersionNumber
                && !_runs.Any(newer => newer.ChangeRequestId == r.ChangeRequestId && newer.VersionNumber == r.VersionNumber && newer.Id > r.Id))
            .OrderBy(r => r.ChangeRequestId).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector)]);

    private static bool IsOpen(PreviewRun run) => run.Status is PreviewRunStatus.Queued or PreviewRunStatus.Running;

    private static void SetId(AuditableEntity entity, int id) => typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(entity, id);

    private static DomainException Duplicate() => new(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");

    private IEnumerable<ChangeRequest> Visible(RequestScope scope) => scope.Kind switch
    {
        RequestScopeKind.All => _requests,
        RequestScopeKind.Member => _requests.Where(r => projects.Members.Any(m => m.ProjectId == r.ProjectId && m.MemberObjectId == scope.MemberObjectId)),
        _ => [],
    };

    private Task<T> Locked<T>(Func<T> read)
    {
        lock (_lock)
        {
            return Task.FromResult(read());
        }
    }
}
