namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Says only that a sync run of this process ended, never what it found: an Inventory page reads the inventory again through
/// its own operation runner, with its user's authorization.
/// </summary>
public interface IInventoryRunEvents
{
    /// <summary>The number of the latest run end; 0 before the first. Every run end gets a higher one.</summary>
    long LatestRunEnd { get; }

    /// <summary>
    /// <paramref name="onRunEnded"/> is called with the run end's number on the job's thread and must return at once; a
    /// page marshals onto its circuit. Disposing the result unsubscribes.
    /// </summary>
    IDisposable Subscribe(Action<long> onRunEnded);
}
