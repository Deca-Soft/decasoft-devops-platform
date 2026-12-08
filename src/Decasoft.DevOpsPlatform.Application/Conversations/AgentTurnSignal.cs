namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// Wakes this process's waiting claims when a Send of this process queues a turn (docs/23 §6.2 step 2). A turn queued by
/// another instance is found by the claim's next poll instead.
/// </summary>
public sealed class AgentTurnSignal
{
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes at the next <see cref="Pulse"/>: take it before looking for a turn, so a pulse in between is not missed.</summary>
    public Task Next => Volatile.Read(ref _next).Task;

    public void Pulse() =>
        Interlocked.Exchange(ref _next, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
}
