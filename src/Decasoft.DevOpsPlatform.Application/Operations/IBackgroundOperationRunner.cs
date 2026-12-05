namespace Decasoft.DevOpsPlatform.Application.Operations;

/// <summary>
/// Runs each step of a background job in its own DI scope with no signed-in user: reading the current user throws.
/// </summary>
public interface IBackgroundOperationRunner
{
    Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull;

    Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull;
}
