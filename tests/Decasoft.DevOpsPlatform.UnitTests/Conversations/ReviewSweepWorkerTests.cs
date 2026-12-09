using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class ReviewSweepWorkerTests
{
    private static readonly JobLeaseTiming Timing = new(TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30));

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeJobLeaseStore _leases = new();
    private readonly FakeAgentTurns _turns = new();
    private readonly FakeConversationStore _store = new();

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task WithNoReviewStepPastItsDeadlineAPassWritesNothingNotEvenItsLease()
    {
        _turns.ExpiredReview = false;

        var swept = await Worker().RunAsync(Timing, TestContext.CancellationToken);

        Assert.IsEmpty(swept);
        Assert.IsNull(_leases.Row(ReviewSweepWorker.LeaseName), "An idle app takes no lease.");
        Assert.AreEqual("0|0",$"{_leases.Extensions}|{_turns.ReviewSweeps}");
    }

    [TestMethod]
    public async Task WithAReviewStepPastItsDeadlineAPassTakesTheLeaseAndSweeps()
    {
        _turns.ExpiredReview = true;

        await Worker().RunAsync(Timing, TestContext.CancellationToken);

        Assert.IsNotNull(_leases.Row(ReviewSweepWorker.LeaseName));
        Assert.AreEqual(1, _turns.ReviewSweeps);
    }

    private ReviewSweepWorker Worker()
    {
        var ends = new AgentTurnEnds(new AgentToolResults(new FakeToolCalls(), _turns, _store, _store, _store, _time), new RecordingReviewEnds());
        var runner = new FakeOperationRunner(new JobLeases(_leases, _leases, _time), new ReviewSweep(_turns, _store, ends, _time));
        return new ReviewSweepWorker(runner, _time, new RecordingLogger<ReviewSweepWorker>());
    }
}
