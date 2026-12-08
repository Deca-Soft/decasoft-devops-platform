using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

// The request page in a circuit of the real host, told by the host's request notifier when its request changed (DOP-101).
[TestClass]
public sealed class RequestPagePushTests
{
    public TestContext TestContext { get; set; } = null!;

    // The notifier is a Singleton holding each open page's handler: a page that didn't let go would leak its circuit, and an
    // undisposed timer would keep the page reachable from the timer queue.
    [TestMethod]
    public async Task AClosedPageLetsGoOfTheNotifierAndItsPreviewCheckTimer()
    {
        var time = new TimerCountingTimeProvider(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var inventory = new InMemoryInventory().WithProject("platform", [InMemoryInventory.DefaultGroup], Guid.Parse(LocalEntra.DefaultObjectId));
        var requests = new InMemoryRequests(inventory.Projects, time);
        using var entra = new LocalEntra { Roles = ["Requester"] };
        await using var factory = new WebHostFactory(localEntra: entra, timeProvider: time, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            requests.ReplaceRepositories(services);
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        var requesterId = await factory.Services.GetRequiredService<IUserRepository>().FindByObjectIdAsync(Guid.Parse(LocalEntra.DefaultObjectId), u => u.Id, TestContext.CancellationToken);
        var request = new RequestSeeds(requests, inventory).Previewing(inventory.Projects.Projects.Single(), inventory.Projects.Environments.Single(), requesterId, "stplatform01", time.GetUtcNow());
        var notifier = factory.Services.GetRequiredService<RequestEventNotifier>();
        var before = notifier.SubscriberCount;
        var timersBefore = time.Created;

        var page = await RenderedPage.RenderAsync<RequestDetail>(circuit, $"/requests/{request.Id}", new Dictionary<string, object?> { [nameof(RequestDetail.ChangeRequestId)] = request.Id });
        var whileOpen = notifier.SubscriberCount;
        var checkTimers = time.CreatedSince(timersBefore);
        var html = await page.HtmlAsync();
        await page.DisposeAsync();
        notifier.PublishPreviewFinished(request.Id);
        time.Fake.Advance(TimeSpan.FromMinutes(5));

        Assert.Contains("Previewing v1", html, "Arranged: the requester's preview is running.");
        Assert.AreEqual(before + 1, whileOpen, "The open page listens for its request's events.");
        Assert.AreEqual(before, notifier.SubscriberCount);
        Assert.IsNotEmpty(checkTimers, "Arranged: the running preview started the fallback check.");
        Assert.IsTrue(checkTimers.All(timer => timer.Disposed), "Every check timer the page started is disposed once it closes.");
    }

    [TestMethod]
    public async Task TheHostGivesPagesARequestEventReaderThatIsNotThePublisherAndOneNotifierBehindBoth()
    {
        using var entra = new LocalEntra { Roles = ["Viewer"] };
        await using var factory = new WebHostFactory(localEntra: entra);
        var events = factory.Services.GetRequiredService<IRequestEvents>();
        var heard = new List<RequestEvent>();
        using var subscription = events.Subscribe(heard.Add);

        factory.Services.GetRequiredService<IRequestEventPublisher>().PublishRequestChanged(changeRequestId: 4, version: 9, requesterUserId: 3);

        Assert.IsNotInstanceOfType<IRequestEventPublisher>(events);
        Assert.IsNotInstanceOfType<RequestEventNotifier>(events);
        Assert.AreSame(factory.Services.GetRequiredService<RequestEventNotifier>(), factory.Services.GetRequiredService<IRequestEventPublisher>());
        Assert.AreEqual(new RequestEvent(RequestEventKind.RequestChanged, 4, 9, 3), Assert.ContainsSingle(heard));
    }

    // The fake clock, with every timer it hands out remembered, so a test can see which were disposed.
    private sealed class TimerCountingTimeProvider(FakeTimeProvider fake) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<CountedTimer> _timers = [];

        public FakeTimeProvider Fake { get; } = fake;

        public int Created
        {
            get
            {
                lock (_lock)
                {
                    return _timers.Count;
                }
            }
        }

        public IReadOnlyList<CountedTimer> CreatedSince(int count)
        {
            lock (_lock)
            {
                return [.. _timers.Skip(count)];
            }
        }

        public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow();

        public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

        public override long TimestampFrequency => Fake.TimestampFrequency;

        public override long GetTimestamp() => Fake.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new CountedTimer(Fake.CreateTimer(callback, state, dueTime, period));
            lock (_lock)
            {
                _timers.Add(timer);
            }

            return timer;
        }
    }

    private sealed class CountedTimer(ITimer inner) : ITimer
    {
        private int _disposed;

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return inner.DisposeAsync();
        }
    }
}
