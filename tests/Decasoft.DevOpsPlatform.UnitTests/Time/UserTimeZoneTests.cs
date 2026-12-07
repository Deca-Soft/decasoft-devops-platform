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

        Assert.IsTrue(first, "The first read made the zone known, so the page renders again.");
        Assert.IsFalse(second, "The zone was already known: nothing to render again.");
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

        Assert.IsFalse(first);
        Assert.IsFalse(second);
        Assert.IsNull(timeZone.TimeZoneId);
        Assert.AreEqual(1, browser.Reads);
    }

    [TestMethod]
    public async Task ABrowserWithoutAZoneLeavesTheTimesInUtc()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => null));

        Assert.IsFalse(await timeZone.ReadAsync());
        Assert.IsNull(timeZone.TimeZoneId);
    }

    [TestMethod]
    public async Task ALostCircuitOrAFailingScriptLeavesTheTimesInUtcWithoutThrowing()
    {
        Func<string?>[] failures =
        [
            () => throw new JSDisconnectedException("The circuit is gone."),
            () => throw new JSException("Intl is not defined."),
            () => throw new TaskCanceledException("The browser did not answer in time."),
        ];

        foreach (var failure in failures)
        {
            var timeZone = new UserTimeZone(new FakeBrowser(failure));

            Assert.IsFalse(await timeZone.ReadAsync());
            Assert.IsNull(timeZone.TimeZoneId);
        }
    }

    [TestMethod]
    public void BeforeAnyReadTheZoneIsUnknown()
    {
        var timeZone = new UserTimeZone(new FakeBrowser(() => BuenosAires));

        Assert.IsNull(timeZone.TimeZoneId);
    }

    // Answers the module import and the module's one function the way Blazor's JS runtime does.
    private sealed class FakeBrowser(Func<string?> zone) : IJSRuntime, IJSObjectReference
    {
        public int Reads { get; private set; }

        public bool ModuleDisposed { get; private set; }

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
            return ValueTask.FromResult((TValue)(object?)zone()!);
        }

        public ValueTask DisposeAsync()
        {
            ModuleDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
