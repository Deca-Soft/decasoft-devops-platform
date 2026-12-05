namespace Decasoft.DevOpsPlatform.Application.Operations;

/// <summary>
/// Runs each operation in its own DI scope, so it gets its own <c>DbContext</c>: a Blazor circuit lives for hours
/// and must never hold one. The operation runs as the circuit's signed-in user, and is refused when that session has
/// expired or the user has signed out since it began. Background jobs use <see cref="IBackgroundOperationRunner"/>.
/// </summary>
public interface IOperationRunner
{
    Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull;

    Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull;
}
