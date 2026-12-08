using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>One of the provider's people in their own browser context, signed in on the class's host.</summary>
internal sealed record Person(string User, IBrowserContext Context, IPage Page);

/// <summary>
/// The class's host on its own database (<see cref="ClassFixture"/>), a browser context per person, a screenshot per step and,
/// when a test fails, a Playwright trace per person. Every test fails if the host called an Azure port or any host but the provider.
/// </summary>
public abstract partial class FunctionalTest
{
    public const int DesktopWidth = 1280;

    private static readonly ConcurrentDictionary<string, ClassFixture> Fixtures = new(StringComparer.Ordinal);

    private readonly List<Person> _people = [];
    private int _steps;
    private (int Refused, int Azure) _leakMark;

    public TestContext TestContext { get; set; } = null!;

    /// <summary>Eight hex characters new for each test: its project, instance names and request names never meet another test's.</summary>
    internal string Suffix { get; } = Guid.NewGuid().ToString("N")[..8];

    internal ClassFixture Fixture =>
        Fixtures.TryGetValue(GetType().FullName!, out var fixture) ? fixture : throw new InvalidOperationException("The class's host did not start.");

    internal FunctionalHost Host => Fixture.Host;

    internal FunctionalDatabase Database => Fixture.Database;

    internal string TestDirectory
    {
        get
        {
            var name = string.Concat((TestContext.TestDisplayName ?? TestContext.TestName ?? "test").Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            var directory = Path.Combine(Functional.RunDirectory, name);
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    [ClassInitialize(InheritanceBehavior.BeforeEachDerivedClass)]
    public static async Task StartClassAsync(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!Functional.IsEnabled)
        {
            return;
        }

        Fixtures[context.FullyQualifiedTestClassName!] = await ClassFixture.StartAsync(context.CancellationToken);
    }

    [ClassCleanup(InheritanceBehavior.BeforeEachDerivedClass)]
    public static async Task StopClassAsync(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Fixtures.TryRemove(context.FullyQualifiedTestClassName!, out var fixture))
        {
            await fixture.DisposeAsync();
        }
    }

    [TestInitialize]
    public void RequireEnabled()
    {
        Functional.RequireEnabled();
        _leakMark = Host.Boundary.Mark;
    }

    [TestCleanup]
    public async Task KeepEvidenceAndMoveTheClockAsync()
    {
        if (!Fixtures.ContainsKey(GetType().FullName!))
        {
            return;
        }

        // Checked after every test, not only after sign-in: a screen can reach out at any point.
        var leaks = Host.Boundary.Leaks(since: _leakMark);
        var failed = leaks.Length > 0 || TestContext.CurrentTestOutcome is not (UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive);
        foreach (var person in _people)
        {
            if (failed)
            {
                if (!person.Page.IsClosed)
                {
                    await TryKeepAsync($"failure-{person.User}.png", path => person.Page.ScreenshotAsync(new() { Path = path, FullPage = true }));
                }

                await TryKeepAsync($"trace-{person.User}.zip", path => person.Context.Tracing.StopAsync(new() { Path = path }));
            }

            await person.Context.DisposeAsync();
        }

        _people.Clear();
        // The clock stands still within a test; a second later, the next test's sign-in never counts as before this one's sign-out.
        Fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(string.Empty, leaks, "The web host tried to leave this machine.");
    }

    /// <summary>The person already signed in as <paramref name="user"/> in this test, or a new one.</summary>
    internal async Task<Person> AsAsync(string user) => _people.FirstOrDefault(person => person.User == user) ?? await SignInAsync(user);

    /// <summary>A new browser context for <paramref name="user"/>, signed in through the provider's user picker at 1280 px.</summary>
    internal async Task<Person> SignInAsync(string user, string path = "inventory")
    {
        var browser = await Browser.GetAsync();
        var context = await browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = DesktopWidth, Height = 800 },
            DeviceScaleFactor = 1,
            Locale = "en-US",
            TimezoneId = "UTC",
            ReducedMotion = ReducedMotion.Reduce,
            AcceptDownloads = true,
        });
        context.SetDefaultTimeout(15_000);
        await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = false });
        var person = new Person(user, context, await context.NewPageAsync());
        _people.Add(person);
        await Fixture.Provider.SignInAsync(person.Page, Host.Root, Host.Boundary, user, path);
        return person;
    }

    /// <summary>A screenshot of the person's page as <c>nn-step-user.png</c>, kept whether the test passes or fails.</summary>
    internal async Task StepAsync(Person person, string step)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"{++_steps:00}-{step}-{person.User}.png");
        var path = Path.Combine(TestDirectory, name);
        await person.Page.ScreenshotAsync(new() { Path = path, FullPage = true });
        TestContext.AddResultFile(path);
    }

    internal Task<IResponse?> GoToAsync(Person person, string path) =>
        person.Page.GotoAsync(new Uri(Host.Root, path.TrimStart('/')).AbsoluteUri);

    /// <summary>Any query string allowed: the cookie handler adds a ReturnUrl to the access-denied redirect.</summary>
    internal Task WaitForPathAsync(Person person, string path) =>
        person.Page.WaitForURLAsync(url => url.StartsWith(Host.Root.AbsoluteUri, StringComparison.Ordinal) && new Uri(url).AbsolutePath == path);

    // An absence is true at any instant, so once gone it is watched for a while: something drawn a moment later still fails.
    internal static async Task AssertStaysAbsentAsync(ILocator locator, TimeSpan period)
    {
        await Expect(locator).ToHaveCountAsync(0);
        try
        {
            await locator.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = (float)period.TotalMilliseconds });
        }
        catch (TimeoutException)
        {
            return;
        }

        Assert.Fail($"{locator} was drawn within {period.TotalSeconds} s of being absent.");
    }

    // Evidence is best effort: a hung page times out its screenshot, and that must not cost the trace or the leak check.
    private async Task TryKeepAsync(string fileName, Func<string, Task> write)
    {
        var path = Path.Combine(TestDirectory, fileName);
        try
        {
            await write(path);
            TestContext.AddResultFile(path);
        }
        catch (Exception exception) when (exception is PlaywrightException or TimeoutException or IOException)
        {
            TestContext.WriteLine($"No {fileName}: {exception.Message}");
        }
    }
}
