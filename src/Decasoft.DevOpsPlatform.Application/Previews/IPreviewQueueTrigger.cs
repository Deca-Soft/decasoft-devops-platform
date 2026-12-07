namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <summary>Wakes this process's preview job after a run is queued. Carries nothing: the job reads the queue itself.</summary>
public interface IPreviewQueueTrigger
{
    void RequestRun();
}
