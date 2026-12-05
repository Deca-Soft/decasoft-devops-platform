using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// One of the two allowed users of IServiceScopeFactory. A new scope doesn't carry the circuit's user:
// when Entra sign-in arrives, it is copied into the scope's ICurrentUser here.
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
