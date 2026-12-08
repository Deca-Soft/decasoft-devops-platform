using Decasoft.DevOpsPlatform.Application.Users;

namespace Decasoft.DevOpsPlatform.ArchitectureTests.Probes;

// SessionEndPublishingTests reads this type's IL: a publish inside a lambda and a subscribe inside an async method.
internal sealed class SessionEndProbe(SessionEndNotifier notifier)
{
    public Action PublishLater() => () => notifier.Publish(new SessionsRevoked(1, DateTimeOffset.UnixEpoch, SessionEndReason.SignedOut));

    public async Task<IDisposable> SubscribeAsync()
    {
        await Task.Yield();
        return notifier.Subscribe(_ => { });
    }
}
