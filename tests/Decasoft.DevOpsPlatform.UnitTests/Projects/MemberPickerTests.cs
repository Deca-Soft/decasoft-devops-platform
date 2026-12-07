using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class MemberPickerTests
{
    private static readonly PersonOption Ana = new(Guid.Parse("0f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b"), "Ana Torres", "ana@contoso.example");
    private static readonly PersonOption Andrés = new(Guid.Parse("1f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b"), "Andrés Pérez", null);
    private static readonly PersonOption Bruno = new(Guid.Parse("3f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b"), "Bruno Díaz", null);
    private static readonly PersonOption Carla = new(Guid.Parse("4f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b"), "Carla Gómez", null);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("")]
    [DataRow("an")]
    [DataRow(" an ")]
    public async Task ATermShorterThanThreeCharactersIsNeverSearched(string text)
    {
        var directory = new ScriptedDirectory(Ana);
        var (box, time) = Box(directory);

        var typing = box.TypeAsync(text, TestContext.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(1));
        await typing;

        Assert.IsEmpty(directory.Terms);
        Assert.AreEqual(PeopleSearchStatus.Idle, box.Status);
    }

    [TestMethod]
    public async Task OnlyTheLastTermTypedWithin300MsIsSearchedOnceTypingPauses()
    {
        var directory = new ScriptedDirectory(Ana);
        var (box, time) = Box(directory);

        var first = box.TypeAsync("ana", TestContext.CancellationToken);
        time.Advance(TimeSpan.FromMilliseconds(200));
        var second = box.TypeAsync("ana t", TestContext.CancellationToken);
        time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.IsEmpty(directory.Terms, "Nothing is searched while typing goes on.");
        time.Advance(TimeSpan.FromMilliseconds(1));
        await Task.WhenAll(first, second);

        Assert.AreEqual("ana t", Assert.ContainsSingle(directory.Terms));
        Assert.AreEqual(PeopleSearchStatus.Found, box.Status);
        Assert.AreEqual(Ana, Assert.ContainsSingle(box.Options));
    }

    // Two dialogs of one page share its gate; a third term typed while the first search runs waits, and the second, overtaken, never runs.
    [TestMethod]
    public async Task AtMostOneSearchIsInFlightAndOnlyTheLatestWaitingTermFollows()
    {
        var directory = new ScriptedDirectory(Ana) { Hold = true };
        using var gate = new SemaphoreSlim(1, 1);
        var time = new FakeTimeProvider();
        var box = new PeopleSearchBox(directory.SearchAsync, gate, time);
        var otherDialog = new PeopleSearchBox(directory.SearchAsync, gate, time);

        var first = otherDialog.TypeAsync("ana", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await directory.Started.WaitAsync(TestContext.CancellationToken);
        var second = box.TypeAsync("andr", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        var third = box.TypeAsync("andré", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await Task.Delay(50, TestContext.CancellationToken);
        Assert.AreEqual(1, directory.MostInFlight);
        Assert.AreEqual("ana", Assert.ContainsSingle(directory.Terms));

        directory.Release();
        await Task.WhenAll(first, second, third).WaitAsync(TestContext.CancellationToken);

        Assert.AreEqual("ana,andré", string.Join(",", directory.Terms));
        Assert.AreEqual(1, directory.MostInFlight);
    }

    [TestMethod]
    public async Task AnAnswerForATermTypedOverIsNotShown()
    {
        var directory = new ScriptedDirectory(Ana) { Hold = true };
        var (box, time) = Box(directory);

        var first = box.TypeAsync("ana", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await directory.Started.WaitAsync(TestContext.CancellationToken);
        var second = box.TypeAsync("an", TestContext.CancellationToken);
        directory.Release();
        await Task.WhenAll(first, second);

        Assert.IsEmpty(box.Options);
        Assert.AreEqual(PeopleSearchStatus.Idle, box.Status);
    }

    [TestMethod]
    public async Task ADirectoryThatCannotBeSearchedLeavesTheListEmptyAndSaysSo()
    {
        var directory = new ScriptedDirectory { Unavailable = true };
        var (box, time) = Box(directory);

        var typing = box.TypeAsync("ana", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await typing;

        Assert.AreEqual(PeopleSearchStatus.Unavailable, box.Status);
        Assert.IsFalse(box.IsOpen);
    }

    [TestMethod]
    public async Task NoOneFoundIsNoMatchNotUnavailable()
    {
        var (box, time) = Box(new ScriptedDirectory());

        var typing = box.TypeAsync("zzz", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await typing;

        Assert.AreEqual(PeopleSearchStatus.NoMatch, box.Status);
    }

    // The list shown belongs to one term: once another is typed, a highlighted or clicked person of the old list must not be added,
    // nor the person at the same place in the new list.
    [TestMethod]
    public async Task TypingAnotherTermLeavesNothingOfTheOldListToPick()
    {
        var directory = new ScriptedDirectory(Ana, Andrés) { ByTerm = { ["bru"] = [Bruno, Carla] } };
        var (box, time) = Box(directory);
        var form = Form(box);
        var first = box.TypeAsync("and", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await first;
        box.MoveNext();
        box.MoveNext();

        var second = form.TypeAsync("bru", TestContext.CancellationToken);
        var shownWhileWaiting = box.Options.Count;
        form.PickActive();
        form.Pick(Andrés);
        var pickedWhileWaiting = form.Picked;
        time.Advance(PeopleSearchBox.Debounce);
        await second;
        form.PickActive();

        Assert.AreEqual(0, shownWhileWaiting, "The old list goes as soon as the new term is typed.");
        Assert.IsNull(pickedWhileWaiting);
        Assert.IsNull(form.Picked, "Enter on the new list picks nobody until an arrow key highlights someone.");
        CollectionAssert.AreEqual(new[] { Bruno, Carla }, box.Options.ToArray());
        Assert.IsNull(form.Search.Pick(Andrés), "A person of the old list can't be picked from the new one.");
    }

    // Escape closes the list; the answer of the search it was waiting for must not open it again.
    [TestMethod]
    public async Task AnAnswerArrivingAfterTheListWasClosedStaysClosed()
    {
        var directory = new ScriptedDirectory(Ana) { Hold = true };
        var (box, time) = Box(directory);

        var typing = box.TypeAsync("ana", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await directory.Started.WaitAsync(TestContext.CancellationToken);
        box.Close();
        directory.Release();
        await typing;

        Assert.IsFalse(box.IsOpen);
        Assert.AreEqual(PeopleSearchStatus.Idle, box.Status);
    }

    [TestMethod]
    public async Task TheArrowKeysMoveThroughTheOptionsAndWrap()
    {
        var box = await FoundAsync(Ana, Andrés);

        box.MoveNext();
        var first = box.Active;
        box.MoveNext();
        box.MoveNext();
        var wrapped = box.Active;
        box.MovePrevious();

        Assert.AreEqual("0|0|1", $"{first}|{wrapped}|{box.Active}");
    }

    [TestMethod]
    public async Task PickingTheActiveOptionFillsTheBoxClosesTheListAndClearsAPastedId()
    {
        var box = await FoundAsync(Ana, Andrés);
        var form = Form(box);
        form.Paste("2f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b");
        box.MoveNext();
        box.MoveNext();

        form.PickActive();

        Assert.AreEqual(Andrés, form.Picked);
        Assert.IsNull(form.PastedObjectId);
        Assert.AreEqual("Andrés Pérez", box.Text);
        Assert.IsFalse(box.IsOpen);
        Assert.AreEqual(Andrés, form.Validate());
    }

    [TestMethod]
    public async Task PastingAnObjectIdLetsGoOfThePersonPickedAndAddsThatIdWithoutANameOrEmail()
    {
        var box = await FoundAsync(Ana);
        var form = Form(box);
        form.Pick(Ana);

        form.Paste(" 2f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b ");

        Assert.IsNull(form.Picked);
        Assert.AreEqual(new PersonOption(Guid.Parse("2f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b"), null, null), form.Validate());
    }

    [TestMethod]
    public async Task TypingAgainLetsGoOfThePersonPicked()
    {
        var box = await FoundAsync(Ana);
        var form = Form(box);
        form.Pick(Ana);

        await form.TypeAsync("An", TestContext.CancellationToken);

        Assert.IsNull(form.Picked);
    }

    [TestMethod]
    [DataRow(null, ProjectsViewModelMapper.PersonRequired, null)]
    [DataRow("not-a-guid", null, ProjectsViewModelMapper.MemberInvalid)]
    [DataRow("00000000-0000-0000-0000-000000000000", null, ProjectsViewModelMapper.MemberInvalid)]
    public void NobodyPickedAndNoValidIdPastedSavesNothingAndSaysWhere(string? pasted, string? personError, string? pastedError)
    {
        var form = Form(Box(new ScriptedDirectory()).Box);
        form.Paste(pasted);

        Assert.IsNull(form.Validate());
        Assert.AreEqual($"{personError}|{pastedError}", $"{form.PersonError}|{form.PastedError}");
    }

    [TestMethod]
    public async Task ARefusalAboutThePersonIsShownUnderTheSearchWhenPickedAndUnderTheIdWhenPasted()
    {
        var picked = Form(await FoundAsync(Ana));
        picked.Pick(Ana);
        var pasted = Form(Box(new ScriptedDirectory()).Box);
        pasted.Paste("2f6b2a9e-1c3d-4e5f-8a7b-9c0d1e2f3a4b");

        Assert.IsFalse(picked.Apply(DialogOutcome.Refused(ProjectField.Person, "Already a member.")));
        Assert.IsFalse(pasted.Apply(DialogOutcome.Refused(ProjectField.Person, "Already a member.")));
        Assert.IsTrue(pasted.Apply(DialogOutcome.Closed));

        Assert.AreEqual("Already a member.|", $"{picked.PersonError}|{picked.PastedError}");
        Assert.AreEqual("|Already a member.", $"{pasted.PersonError}|{pasted.PastedError}");
    }

    private async Task<PeopleSearchBox> FoundAsync(params PersonOption[] people)
    {
        var (box, time) = Box(new ScriptedDirectory(people));
        var typing = box.TypeAsync("an", TestContext.CancellationToken);
        await typing;
        typing = box.TypeAsync("and", TestContext.CancellationToken);
        time.Advance(PeopleSearchBox.Debounce);
        await typing;
        Assert.HasCount(people.Length, box.Options);
        return box;
    }

    private static (PeopleSearchBox Box, FakeTimeProvider Time) Box(ScriptedDirectory directory)
    {
        var time = new FakeTimeProvider();
#pragma warning disable CA2000 // The gate lives as long as the test's box, as a page's lives as long as the page.
        return (new PeopleSearchBox(directory.SearchAsync, new SemaphoreSlim(1, 1), time), time);
#pragma warning restore CA2000
    }

    private static MemberPickerForm Form(PeopleSearchBox box) => new()
    {
        Title = "Add a member to Payments",
        Search = box,
        SaveAsync = _ => Task.FromResult(DialogOutcome.Closed),
    };

    private sealed class ScriptedDirectory(params PersonOption[] people)
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _inFlight;
        private int _mostInFlight;

        public List<string> Terms { get; } = [];

        public bool Hold { get; init; }

        public bool Unavailable { get; init; }

        public Dictionary<string, PersonOption[]> ByTerm { get; } = new(StringComparer.Ordinal);

        public int MostInFlight => Volatile.Read(ref _mostInFlight);

        public TaskCompletionSource StartedSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => StartedSource.Task;

        public void Release() => _release.TrySetResult();

        public async Task<IReadOnlyList<PersonOption>?> SearchAsync(string term, CancellationToken cancellationToken)
        {
            var now = Interlocked.Increment(ref _inFlight);
            InterlockedMax(ref _mostInFlight, now);
            lock (Terms)
            {
                Terms.Add(term);
            }

            StartedSource.TrySetResult();
            try
            {
                if (Hold)
                {
                    await _release.Task.WaitAsync(cancellationToken);
                }

                return Unavailable ? null : ByTerm.GetValueOrDefault(term, people);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }
}
