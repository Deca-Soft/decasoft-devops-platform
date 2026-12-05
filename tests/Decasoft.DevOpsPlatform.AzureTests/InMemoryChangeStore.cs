using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;

namespace Decasoft.DevOpsPlatform.AzureTests;

/// <summary>Repository and unit of work over a list, for live tests that only check the Azure side.</summary>
internal sealed class InMemoryChangeStore : IResourceChangeRecordRepository, IUnitOfWork
{
    private readonly List<ResourceChangeRecord> _pending = [];

    public List<ResourceChangeRecord> Saved { get; } = [];

    public Task<bool> ExistsAsync(string eventSource, string eventId, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.Any(r => r.EventSource == eventSource && r.EventId == eventId));

    public void Add(ResourceChangeRecord record) => _pending.Add(record);

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await operation(cancellationToken);
        await SaveAsync(cancellationToken);
    }

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        Saved.AddRange(_pending);
        _pending.Clear();
        return Task.CompletedTask;
    }
}
