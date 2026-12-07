namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Says only that a sync run of this process ended and whether it ran, never what it found: an Inventory page reads the
/// inventory again through its own operation runner, with its user's authorization.
/// </summary>
public interface IInventoryRunEvents
{
    /// <summary>The number of the latest run end; 0 before the first. Every run end gets a higher one.</summary>
    long LatestRunEnd { get; }

    /// <summary>
    /// <paramref name="onRunEnded"/> is called with each run end on the job's thread and must return at once; a page
    /// marshals onto its circuit. Disposing the result unsubscribes.
    /// </summary>
    IDisposable Subscribe(Action<InventoryRunEnded> onRunEnded);
}

/// <summary>The job's side of the run-end notifier; pages get only <see cref="IInventoryRunEvents"/>.</summary>
public interface IInventoryRunPublisher
{
    void PublishRunEnded(InventoryRunEndKind kind);
}

public readonly record struct InventoryRunEnded(long Number, InventoryRunEndKind Kind);

public enum InventoryRunEndKind
{
    /// <summary>An attempt ran: it scanned, found nothing to scan, or crashed.</summary>
    Ran = 0,

    /// <summary>Another process held the lease or took it over, no retry is due and no request waits: the scans asked for were given up.</summary>
    CouldNotRun = 1,
}
