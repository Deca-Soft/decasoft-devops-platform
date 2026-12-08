using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.UnitTests.Users;

[TestClass]
public sealed class SessionEndNotifierTests
{
    private static readonly SessionsRevoked Revoked = new(7, new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero), SessionEndReason.SignedOut);

    [TestMethod]
    public void ACircuitWhoseHandlerThrowsKeepsTheOthersHearingAndIsLoggedWithoutItsMessage()
    {
        var logger = new RecordingLogger<SessionEndNotifier>();
        var notifier = new SessionEndNotifier(logger);
        var heard = new List<SessionsRevoked>();
        using var failing = notifier.Subscribe(_ => throw new InvalidOperationException("circuit-detail"));
        using var listening = notifier.Subscribe(heard.Add);

        notifier.Publish(Revoked);

        Assert.AreEqual(Revoked, Assert.ContainsSingle(heard));
        var entry = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        Assert.AreEqual(nameof(InvalidOperationException), entry.State.Single(p => p.Key == "ErrorType").Value);
        Assert.IsFalse(entry.State.Any(p => p.Value?.ToString()?.Contains("circuit-detail", StringComparison.Ordinal) ?? false));
    }

    [TestMethod]
    public void AClosedCircuitHearsNothingMoreAndLetsGoOfTheNotifier()
    {
        var notifier = new SessionEndNotifier(new RecordingLogger<SessionEndNotifier>());
        var heard = new List<SessionsRevoked>();
        var subscription = notifier.Subscribe(heard.Add);
        var whileOpen = notifier.SubscriberCount;

        subscription.Dispose();
        notifier.Publish(Revoked);

        Assert.AreEqual(1, whileOpen);
        Assert.AreEqual(0, notifier.SubscriberCount);
        Assert.IsEmpty(heard);
    }
}
