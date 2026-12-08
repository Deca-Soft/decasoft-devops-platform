using Bunit;
using Bunit.Rendering;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// What the preview panel claims for each state of a preview (DOP-139): never "no change" or a failure for what wasn't checked.
public sealed partial class RequestPagesTests
{
    private const string StorageId = "/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stbilling01";

    [TestMethod]
    [DataRow(PreviewNotFinishedReasons.NotStarted, "The preview of v1 didn't start before it expired, so nothing was checked.")]
    [DataRow(PreviewNotFinishedReasons.Interrupted, "The preview of v1 was stopped before it finished, so nothing was checked.")]
    public void APreviewThatDidNotFinishIsAWarningWithItsReasonAndOffersItsRequesterPreviewAgain(string reason, string text)
    {
        Decides(false);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(isMine: true, status: ChangeRequestStatus.Draft), NotFinished(reason)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        var bar = page.Find($"[data-testid={TestIds.RequestPreviewNotFinished}]");
        Assert.AreEqual(text, bar.TextContent.Trim());
        Assert.AreEqual("warning", bar.GetAttribute("intent"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestPreviewFailed}], [data-testid={TestIds.RequestChanges}], [data-testid={TestIds.RequestPreviewNoChange}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestPreviewAgain}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestSubmit}]"), "A preview that didn't finish counts as none.");
    }

    [TestMethod]
    public void AnApproverSeesThatThePreviewDidNotFinishButIsOfferedNoPreviewAgain()
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(), NotFinished(PreviewNotFinishedReasons.Interrupted)));
        using var context = CreateContext();

        var page = RenderDetail(context);

        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.RequestPreviewNotFinished}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.RequestPreviewAgain}]"));
    }

    [TestMethod]
    public void OnlyAResultOfNothingButNoChangeSaysAzurePredictsNoChange()
    {
        var noChange = Succeeded(Counts(noChange: 2), omitted: 0, [new(PreviewChangeKind.NoChange, StorageId), new(PreviewChangeKind.NoChange, StorageId + "2")]);
        var empty = Succeeded(Counts(), omitted: 0, []);
        var deployOnly = Succeeded(Counts(deploy: 1), omitted: 0, [new(PreviewChangeKind.Deploy, StorageId)]);
        var ignoredOnly = Succeeded(Counts(ignore: 2), omitted: 0, []);

        var shown = new[] { noChange, empty, deployOnly, ignoredOnly }.Select(preview => Rendered(preview, page =>
            $"{Text(page, TestIds.RequestPreviewNoChange)} {page.FindAll($"[data-testid={TestIds.RequestChanges}] li").Count}"));

        Assert.AreEqual(
            "Azure predicts no change to any resource. 2|Azure predicts no change to any resource. 0| 1| 0",
            string.Join('|', shown));
    }

    [TestMethod]
    public void ChangesCountedButNoneListedSayWhyAndNeverNoChange()
    {
        var shown = Rendered(Succeeded(Counts(create: 3), omitted: 3, []), page =>
            $"{Text(page, TestIds.RequestPreviewNotListed)}|{Text(page, TestIds.RequestPreviewNoChange)}|{page.FindAll($"[data-testid={TestIds.RequestChanges}]").Count}");

        Assert.AreEqual("Azure counted 3 resources, but none can be listed: their resource IDs were missing or too long.||0", shown);
    }

    // The counts strip calls these "no change"; the line under the list must not call them changes.
    [TestMethod]
    public void UnchangedResourcesCountedButNotListedAreNotCalledChanges()
    {
        var noneListed = Rendered(Succeeded(Counts(noChange: 3), omitted: 3, []), page => Text(page, TestIds.RequestPreviewNotListed));
        var someListed = Rendered(Succeeded(Counts(create: 1, noChange: 2), omitted: 2, [new(PreviewChangeKind.Create, StorageId)]), page => Text(page, TestIds.RequestPreviewNotListed));

        Assert.AreEqual("Azure counted 3 resources, but none can be listed: their resource IDs were missing or too long.", noneListed);
        Assert.AreEqual("2 more resources were counted but aren't listed.", someListed);
    }

    [TestMethod]
    public void OneChangeCountedAndNotListedIsSaidInTheSingular()
    {
        var shown = Rendered(Succeeded(Counts(modify: 1), omitted: 1, []), page => Text(page, TestIds.RequestPreviewNotListed));

        Assert.AreEqual("Azure counted 1 resource, but it can't be listed: its resource ID was missing or too long.", shown);
    }

    [TestMethod]
    public void ChangesListedWithMoreCountedSayHowManyMoreAndNeverNoChange()
    {
        var shown = Rendered(Succeeded(Counts(create: 3), omitted: 2, [new(PreviewChangeKind.Create, StorageId)]), page =>
            $"{Text(page, TestIds.RequestPreviewNotListed)}|{Text(page, TestIds.RequestPreviewNoChange)}|{page.FindAll($"[data-testid={TestIds.RequestChanges}] li").Count}");

        Assert.AreEqual("2 more resources were counted but aren't listed.||1", shown);
    }

    // Ignore is every other resource of the group under incremental what-if, and also the template's own resources past what-if's limits for expanding nested templates.
    [TestMethod]
    [DataRow(4, "Azure did not compare 4 resources (marked Ignore).")]
    [DataRow(1, "Azure did not compare 1 resource (marked Ignore).")]
    public void IgnoredResourcesAreSaidToBeNotCompared(int ignored, string text)
    {
        var shown = Rendered(Succeeded(Counts(create: 1, ignore: ignored), omitted: 0, [new(PreviewChangeKind.Create, StorageId)]), page =>
            $"{Text(page, TestIds.RequestPreviewNotCompared)}|{Text(page, TestIds.RequestPreviewNoChange)}");

        Assert.AreEqual($"{text}|", shown);
    }

    [TestMethod]
    public void APreviewWithNothingIgnoredOrOmittedSaysNothingAboutEither()
    {
        var shown = Rendered(Succeeded(Counts(create: 1), omitted: 0, [new(PreviewChangeKind.Create, StorageId)]), page =>
            page.FindAll($"[data-testid={TestIds.RequestPreviewNotCompared}], [data-testid={TestIds.RequestPreviewNotListed}]").Count);

        Assert.AreEqual(0, shown);
    }

    private static ChangeRequestPageDto WithPreview(ChangeRequestPageDto page, PreviewRunDto preview) => page with { LatestPreview = preview };

    private static PreviewRunDto NotFinished(string reason) => new(
        1, RequestId, 1, LatestHash, PreviewRunStatus.NotFinished, Now, Now.AddMinutes(15),
        reason == PreviewNotFinishedReasons.NotStarted ? null : Now, Now.AddMinutes(15), null, null, 0, [], reason, null);

    private static PreviewRunDto Succeeded(PreviewCountsDto counts, int omitted, IReadOnlyList<PreviewChangeDto> changes) => new(
        1, RequestId, 1, LatestHash, PreviewRunStatus.Succeeded, Now, Now.AddMinutes(15), Now, Now, counts, counts.Delete > 0, omitted, changes, null, null);

    private static PreviewCountsDto Counts(int create = 0, int deploy = 0, int ignore = 0, int modify = 0, int noChange = 0) =>
        new(create, Delete: 0, deploy, ignore, modify, noChange, Unsupported: 0, Unknown: 0);

    private static string Text(IRenderedComponent<ContainerFragment> page, string testId) =>
        string.Join(' ', page.FindAll($"[data-testid={testId}]").Select(element => element.TextContent.Trim()));

    // An approver's view of a submitted request whose latest preview is the one given.
    private T Rendered<T>(PreviewRunDto preview, Func<IRenderedComponent<ContainerFragment>, T> read)
    {
        Decides(true);
        Runner.Answer<ChangeRequestViews, ChangeRequestPageDto>(WithPreview(Page(), preview));
        using var context = CreateContext();
        return read(RenderDetail(context));
    }
}
