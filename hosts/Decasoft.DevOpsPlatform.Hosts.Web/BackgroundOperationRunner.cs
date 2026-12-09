using Decasoft.DevOpsPlatform.Application.Operations;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// The other allowed user of IServiceScopeFactory, for background jobs, the secret scanner's start-up warm-up and the one session
// read when a circuit opens or reconnects.
// Signs nobody in, so the scope's ICurrentUser throws when read, unless the operation names the person it acts for (IJobActor).
internal sealed class BackgroundOperationRunner(IServiceScopeFactory scopeFactory) : IBackgroundOperationRunner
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
