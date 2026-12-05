namespace Decasoft.DevOpsPlatform.Application.Operations;

/// <summary>
/// Runs one operation in its own DI scope, so it gets its own <c>DbContext</c> and unit of work (docs/17,
/// "Blazor Server" and "Grids and large reads"). Used by Blazor components (a circuit lives for minutes or hours,
/// so they never hold a context) and by background jobs (one scope per batch). The host implements it;
/// the runner and the background job worker are the only users of <c>IServiceScopeFactory</c>.
/// </summary>
public interface IOperationRunner
{
    Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull;

    Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull;
}
