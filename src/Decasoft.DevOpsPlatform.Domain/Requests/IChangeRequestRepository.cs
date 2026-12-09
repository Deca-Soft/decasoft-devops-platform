using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

public interface IChangeRequestRepository
{
    void Add(ChangeRequest request);

    /// <summary>The request alone: its versions and decisions are not loaded.</summary>
    Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken);

    /// <summary>The request with every version (not their parameters), as <see cref="ChangeRequest.AddVersion"/> needs.</summary>
    Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken);

    /// <summary>The request with every run, as <see cref="ChangeRequest.MarkRun"/> needs after a Retry.</summary>
    Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken);

    Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The request when <paramref name="scope"/> sees it; null when it is missing or hidden alike.</summary>
    Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Those of <paramref name="changeRequestIds"/> that <paramref name="scope"/> sees, by id; at most <see cref="ChangeRequest.ListMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Newest first; at most one more than <see cref="ChangeRequest.ListMaxCount"/>, so the caller knows when the list is cut.</summary>
    Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The requests <paramref name="requesterUserId"/> made that <paramref name="scope"/> sees, newest first; at most one more
    /// than <see cref="ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The submitted requests <paramref name="scope"/> sees that <paramref name="approverUserId"/> may still decide on: not
    /// their own, and not one whose latest version they already approved. Oldest first; at most one more than
    /// <see cref="ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The requests in <paramref name="status"/> that <paramref name="scope"/> sees, only those <paramref name="requesterUserId"/> made
    /// when it is given. Oldest first; at most one more than <see cref="ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The requests in <paramref name="status"/> that <paramref name="scope"/> sees, the latest changed first: by the time the row
    /// last changed, then by id, both descending. At most one more than <see cref="ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken);

    Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken);

    /// <summary>Whether a request in an open status holds the stack, compared by <see cref="ChangeRequest.StackKey"/>.</summary>
    Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken);

    /// <summary>Whether another request on the stack was marked as run after <paramref name="afterUtc"/>.</summary>
    Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken);
}
