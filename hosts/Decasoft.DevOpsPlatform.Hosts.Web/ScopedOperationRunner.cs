using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>
/// Runs each operation in a new DI scope, disposed even when the operation is cancelled (docs/17, "Grids and
/// large reads"). One of the two allowed users of <see cref="IServiceScopeFactory"/>.
/// When Entra sign-in arrives, this is where the circuit's user is copied into the new scope's ICurrentUser.
/// </summary>
internal sealed class ScopedOperationRunner(IServiceScopeFactory scopeFactory) : IOperationRunner
{
    public async Task<TResult> RunAsync<TService, TResult>(Func<TService, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return await operation(service, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RunAsync<TService>(Func<TService, CancellationToken, Task> operation, CancellationToken cancellationToken)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        var scope = scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            await operation(service, cancellationToken).ConfigureAwait(false);
        }
    }
}
