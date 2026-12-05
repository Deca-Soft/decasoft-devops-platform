namespace Decasoft.DevOpsPlatform.Domain.Changes;

/// <summary>Change records written by the change feed job. Never updated or deleted.</summary>
public interface IResourceChangeRecordRepository
{
    Task<bool> ExistsAsync(string eventSource, string eventId, CancellationToken cancellationToken);

    void Add(ResourceChangeRecord record);
}
