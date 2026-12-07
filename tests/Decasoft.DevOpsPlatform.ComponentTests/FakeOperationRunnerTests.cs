namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class FakeOperationRunnerTests
{
    private readonly FakeOperationRunner runner = new();

    [TestMethod]
    public async Task ACancelledTokenAnswersWithOperationCanceledAsTheRealRunnerDoes()
    {
        runner.Answer<IService, int>(1);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => runner.RunAsync<IService, int>((_, _) => Task.FromResult(2), cancellation.Token));
    }

    [TestMethod]
    public async Task ATokenCancelledWhileTheAnswerIsPendingEndsTheCallWithOperationCanceled()
    {
        var never = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.AnswerWith<IService, int>(() => never.Task);
        using var cancellation = new CancellationTokenSource();
        var call = runner.RunAsync<IService, int>((_, _) => Task.FromResult(2), cancellation.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task ACallTheTestGaveNoAnswerForIsRecordedSoTheTestCanFailOnIt()
    {
        runner.Answer<IService, int>(1);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => runner.RunAsync<IService, string>((_, _) => Task.FromResult("read"), CancellationToken.None));

        var call = Assert.ContainsSingle(runner.Unanswered);
        Assert.AreEqual(typeof(string), call.Result);
        Assert.IsTrue(runner.WasCalled<IService, string>());
    }

    [TestMethod]
    public async Task ACommandIsRecordedWithTheValuesItsOperationCaptured()
    {
        runner.Complete<IService>();
        var command = new Command(ExpectedVersion: 7);

        await runner.RunAsync<IService>((service, ct) => service.RunAsync(command, ct), CancellationToken.None);

        var call = Assert.ContainsSingle(runner.CommandsRunOn<IService>());
        Assert.AreSame(command, Assert.ContainsSingle(call.Captured.OfType<Command>()));
        Assert.IsEmpty(runner.Unanswered);
    }

    private sealed record Command(int ExpectedVersion);

    private interface IService
    {
        Task RunAsync(Command command, CancellationToken cancellationToken);
    }
}
