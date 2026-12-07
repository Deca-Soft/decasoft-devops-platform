namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class FakeOperationRunnerTests : ComponentTest
{
    [TestMethod]
    public async Task ACancelledTokenAnswersWithOperationCanceledAsTheRealRunnerDoes()
    {
        Runner.Answer<IService, int>(1);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Runner.RunAsync<IService, int>((_, _) => Task.FromResult(2), cancellation.Token));
    }

    [TestMethod]
    public async Task ACommandGivenAnAlreadyCancelledTokenIsNotRecordedAsRun()
    {
        Runner.Complete<IService>();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Runner.RunAsync<IService>((service, ct) => service.RunAsync(new Command(ExpectedVersion: 1), ct), cancellation.Token));

        Assert.IsEmpty(Runner.CommandsRunOn<IService>(), "The real runner never runs an operation whose token is already cancelled.");
    }

    [TestMethod]
    public async Task ATokenCancelledWhileTheAnswerIsPendingEndsTheCallWithOperationCanceled()
    {
        var never = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Runner.AnswerWith<IService, int>(() => never.Task);
        using var cancellation = new CancellationTokenSource();
        var call = Runner.RunAsync<IService, int>((_, _) => Task.FromResult(2), cancellation.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task ACallTheTestGaveNoAnswerForIsRecordedSoTheTestCanFailOnIt()
    {
        // Its own runner: the base class's cleanup would fail on the call this test leaves unanswered on purpose.
        var runner = new FakeOperationRunner();
        runner.Answer<IService, int>(1);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => runner.RunAsync<IService, string>((_, _) => Task.FromResult("read"), CancellationToken.None));

        var call = Assert.ContainsSingle(runner.Unanswered);
        Assert.AreEqual(typeof(string), call.Result);
        Assert.IsTrue(runner.WasCalled<IService, string>());
    }

    [TestMethod]
    public async Task ACommandIsRecordedWithTheValuesItsOperationCaptured()
    {
        Runner.Complete<IService>();
        var command = new Command(ExpectedVersion: 7);

        await Runner.RunAsync<IService>((service, ct) => service.RunAsync(command, ct), CancellationToken.None);

        var call = Assert.ContainsSingle(Runner.CommandsRunOn<IService>());
        Assert.AreSame(command, Assert.ContainsSingle(call.Captured.OfType<Command>()));
        Assert.IsEmpty(Runner.Unanswered);
    }

    private sealed record Command(int ExpectedVersion);

    private interface IService
    {
        Task RunAsync(Command command, CancellationToken cancellationToken);
    }
}
