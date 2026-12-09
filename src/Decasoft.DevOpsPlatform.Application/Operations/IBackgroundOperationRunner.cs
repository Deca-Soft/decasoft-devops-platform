namespace Decasoft.DevOpsPlatform.Application.Operations;

/// <summary>
/// Runs work that acts for nobody (background job steps, the secret scanner's start-up warm-up, and the one session read when a
/// circuit opens or reconnects) in its own DI scope: reading the current user there throws. Pages and components never use it
/// (architecture test).
/// </summary>
public interface IBackgroundOperationRunner
{
    Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull;

    Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull;
}
