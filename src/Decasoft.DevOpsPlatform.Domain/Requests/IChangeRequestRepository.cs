using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

public interface IChangeRequestRepository
{
    void Add(ChangeRequest request);

    /// <summary>The request alone: its versions and decisions are not loaded.</summary>
    Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken);

    /// <summary>The request with every version (not their parameters), as <see cref="ChangeRequest.AddVersion"/> needs.</summary>
    Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken);

    Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Newest first; at most one more than <see cref="ChangeRequest.ListMaxCount"/>, so the caller knows when the list is cut.</summary>
    Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken);

    Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken);

    Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken);
}
