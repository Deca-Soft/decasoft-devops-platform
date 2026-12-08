using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.JSInterop;

namespace Decasoft.DevOpsPlatform.UnitTests.Time;

[TestClass]
public sealed class UserTimeZoneTests
{
    private const string BuenosAires = "America/UTC/Buenos_Aires";

    [TestMethod]
    public async Task TheBrowsersZoneIsReadOnceAndKept()
    {
        var browser = new FakeBrowser(() => BuenosAires);
        var timeZone = new UserTimeZone(browser);

        var first = await timeZone.ReadAsync();
        var second = await timeZone.ReadAsync();

        Assert.IsTrue(first.BecameKnown, "The first read made the zone known, so the page renders again.");
        Assert.IsFalse(second.BecameKnown, "The zone was already known: nothing to render again.");
        Assert.AreEqual(BuenosAires, timeZone.TimeZoneId);
        Assert.AreEqual(1, browser.Reads);
        Assert.IsTrue(browser.ModuleDisposed);
    }

    [TestMethod]
    public async Task AZoneTheServerDoesNotKnowLeavesTheTimesInUtcAndIsNotAskedAgain()
    {
        var browser = new FakeBrowser(() => "../../etc/passwd");
        var timeZone = new UserTimeZone(browser);

        var first = await timeZone.ReadAsync();
        var second = await timeZone.ReadAsync();

        Assert.IsFalse(first.BecameKnown);
        Assert.IsFalse(second.BecameKnown);
        Assert.IsNull(timeZone.TimeZoneId);
        Assert.AreEqual(1, browser.Reads);
    }

    [TestMethod]
    public async Task ABrowserWithoutAZoneLeavesTheTimesInUtc()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => null));

        Assert.IsFalse((await timeZone.ReadAsync()).BecameKnown);
        Assert.IsNull(timeZone.TimeZoneId);
    }

    [TestMethod]
    public async Task ALostCircuitOrAFailingScriptLeavesTheTimesInUtcWithoutThrowing()
    {
        Exception[] failures =
        [
            new JSDisconnectedException("The circuit is gone."),
            new JSException("Intl is not defined."),
            new TaskCanceledException("The browser did not answer in time."),
        ];

        foreach (var failure in failures)
        {
            var timeZone = new UserTimeZone(new FakeBrowser(() => throw failure));

            Assert.IsFalse((await timeZone.ReadAsync()).BecameKnown);
            Assert.IsNull(timeZone.TimeZoneId);
        }
    }

    [TestMethod]
    public async Task AZoneAlreadyReadIsKeptWhenClosingTheModuleFails()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => BuenosAires) { DisposeFailure = new JSDisconnectedException("The circuit is gone.") });

        var read = await timeZone.ReadAsync();

        Assert.IsTrue(read.BecameKnown);
        Assert.AreEqual(BuenosAires, timeZone.TimeZoneId);
    }

    [TestMethod]
    public async Task AFailedReadIsTriedOnceMoreOnALaterCall()
    {
        var answers = new Queue<Func<string?>>([() => throw new JSException("Intl is not defined."), () => BuenosAires]);
        var browser = new FakeBrowser(() => answers.Dequeue()());
        var timeZone = new UserTimeZone(browser);

        var first = await timeZone.ReadAsync();
        var second = await timeZone.ReadAsync();

        Assert.IsFalse(first.BecameKnown);
        Assert.IsTrue(second.BecameKnown, "The retry made the zone known.");
        Assert.AreEqual(BuenosAires, timeZone.TimeZoneId);
        Assert.AreEqual(2, browser.Reads);
    }

    [TestMethod]
    public async Task AfterTwoFailedReadsTheBrowserIsNotAskedAgain()
    {
        var browser = new FakeBrowser(() => throw new JSDisconnectedException("The circuit is gone."));
        var timeZone = new UserTimeZone(browser);

        await timeZone.ReadAsync();
        await timeZone.ReadAsync();
        await timeZone.ReadAsync();

        Assert.AreEqual(2, browser.Reads);
        Assert.IsNull(timeZone.TimeZoneId);
    }

    [TestMethod]
    public async Task AFailedReadReportsOnlyItsExceptionType()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => throw new JSException($"No zone in {BuenosAires}.")));

        var read = await timeZone.ReadAsync();

        Assert.AreEqual(nameof(JSException), read.FailedWith);
    }

    [TestMethod]
    public async Task AReadThatAnsweredReportsNoFailure()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => "Mars/Olympus_Mons"));

        var read = await timeZone.ReadAsync();

        Assert.IsNull(read.FailedWith);
        Assert.IsFalse(read.BecameKnown);
    }

    [TestMethod]
    public async Task ThePagesReadAfterItsFirstRenderSaysToRenderAgainOnceAndLogsNothingWhenItWorked()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => BuenosAires));
        var logged = new List<string>();

        var first = await timeZone.ReadAfterFirstRenderAsync(logged.Add);
        var second = await timeZone.ReadAfterFirstRenderAsync(logged.Add);

        Assert.IsTrue(first);
        Assert.IsFalse(second);
        Assert.IsEmpty(logged);
    }

    [TestMethod]
    public async Task ThePagesReadAfterItsFirstRenderHandsAFailureToThePagesOwnLogLine()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => throw new JSException($"No zone in {BuenosAires}.")));
        var logged = new List<string>();

        var first = await timeZone.ReadAfterFirstRenderAsync(logged.Add);

        Assert.IsFalse(first);
        Assert.AreEqual(nameof(JSException), Assert.ContainsSingle(logged));
    }

    [TestMethod]
    public void BeforeAnyReadTheZoneIsUnknown()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => BuenosAires));

        Assert.IsNull(timeZone.TimeZoneId);
    }

    // Answers like Blazor's JS runtime: a failure comes back as a faulted task, from the call or from closing the module.
    private sealed class FakeBrowser(Func<string?> zone) : IJSRuntime, IJSObjectReference
    {
        public int Reads { get; private set; }

        public bool ModuleDisposed { get; private set; }

        public Exception? DisposeFailure { get; init; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier == "import")
            {
                Assert.AreEqual("./_content/Decasoft.DevOpsPlatform.Web.UI/Time/LocalTime.razor.js", Assert.ContainsSingle(args!));
                return ValueTask.FromResult((TValue)(object)this);
            }

            Assert.AreEqual("browserTimeZone", identifier);
            Reads++;
            try
            {
                return ValueTask.FromResult((TValue)(object?)zone()!);
            }
#pragma warning disable CA1031 // Every failure goes back to the caller as a faulted task, as the JS runtime returns it.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                return ValueTask.FromException<TValue>(exception);
            }
        }

        public ValueTask DisposeAsync()
        {
            ModuleDisposed = true;
            return DisposeFailure is null ? ValueTask.CompletedTask : ValueTask.FromException(DisposeFailure);
        }
    }
}
