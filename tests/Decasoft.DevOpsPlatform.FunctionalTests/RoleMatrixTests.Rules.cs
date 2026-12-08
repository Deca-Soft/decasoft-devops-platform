using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Web.UI;
using static Microsoft.Playwright.Assertions;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

// The rules the services enforce beyond AuthorizationTable, each a case of its own.
public sealed partial class RoleMatrixTests
{
    [TestMethod]
    public async Task OnlyTheVersionsAuthorIsOfferedAnotherPreview()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "author", "requester");
        var requester = await SignInAsync("requester");
        var changeRequestId = await CreateRequestAsync(requester, project, TestProject.Dev, ScriptedPreviews.FailingAccount, previewSucceeds: false);
        await Expect(requester.Page.GetByTestId(TestIds.RequestPreviewAgain)).ToBeVisibleAsync();
        List<Person> others = [];
        foreach (var other in PeopleWho(AppAction.RequestPreview).Where(user => user.Key != "requester" && RoleMatrix.SeesRequests(user.Roles)))
        {
            others.Add(await SignInAsync(other.Key));
        }

        var before = await Database.RowCountsAsync();
        Assert.IsNotEmpty(others);

        foreach (var person in others)
        {
            await OpenRequestAsync(person, changeRequestId);
            await Expect(person.Page.GetByTestId(TestIds.RequestHeader)).ToBeVisibleAsync();
            await AssertStaysAbsentAsync(person.Page.GetByTestId(TestIds.RequestPreviewAgain).Or(person.Page.GetByTestId(TestIds.RequestEditParameters)), AbsenceWatch);
            await StepAsync(person, "no-preview-for-a-non-author");
        }

        CollectionAssert.AreEqual(before.ToList(), (await Database.RowCountsAsync()).ToList(), "Only viewing the request, no preview was attempted, yet rows were written.");
    }

    [TestMethod]
    public async Task NoRoleThatApprovesIsOfferedTheApprovalOfItsOwnRequest()
    {
        var deciders = PeopleWho(AppAction.ApproveRequest).Where(user => RoleMatrix.Allows(AppAction.DraftRequest, user.Roles)).ToList();
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "ownapproval", [.. deciders.Where(user => !user.Roles.Contains(AppRoles.Admin)).Select(user => user.Key)]);
        Assert.IsNotEmpty(deciders);

        foreach (var decider in deciders)
        {
            var person = await SignInAsync(decider.Key);
            var changeRequestId = await CreateAndSubmitAsync(person, project, TestProject.Dev, $"sto{decider.Key[..2]}{Suffix}");
            await AssertStaysAbsentAsync(person.Page.GetByTestId(TestIds.RequestApprove), AbsenceWatch);
            await StepAsync(person, "own-request-not-offered");
            Assert.AreEqual(
                0,
                await Database.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ChangeRequestDecisions WHERE ChangeRequestId = @id", ("@id", changeRequestId)),
                $"{decider.Key} decided its own request.");
        }
    }

    [TestMethod]
    public async Task TheRequesterCancelsTheirOwnOpenRequestAndNoOtherNonAdminIsOfferedCancel()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "cancel", "requester", "approver", "backup", "viewer");
        var requester = await SignInAsync("requester");
        var changeRequestId = await CreateAndSubmitAsync(requester, project, TestProject.Dev, $"stc{Suffix}");

        // DOP-152: an Admin who is not the requester is left out until the page offers what the service allows.
        foreach (var other in LocalOidcUsers.All.Where(user => user.Key != "requester" && user.Roles.Count > 0 && !user.Roles.Contains(AppRoles.Admin)))
        {
            var person = await SignInAsync(other.Key);
            await OpenRequestAsync(person, changeRequestId);
            await AssertStaysAbsentAsync(person.Page.GetByTestId(TestIds.RequestCancel), AbsenceWatch);
            await StepAsync(person, "cancel-not-offered");
        }

        await OpenRequestAsync(requester, changeRequestId);
        await requester.Page.GetByTestId(TestIds.RequestCancel).ClickAsync();
        await ConfirmRequestDialogAsync(requester, "Cancel request");
        await ExpectStatusAsync(requester, "Cancelled");
        await StepAsync(requester, "cancelled");
        Assert.AreEqual("Cancelled", await Database.ScalarAsync<string>("SELECT Status FROM dbo.ChangeRequests WHERE Id = @id", ("@id", changeRequestId)));
    }

    [TestMethod]
    public async Task ANonMemberAndAViewerReadAProjectsRequestAsNotFound()
    {
        var project = await SetUpProjectAsync(await SignInAsync("admin"), "notfound", "backup", "viewer");
        var changeRequestId = await CreateAndSubmitAsync(await SignInAsync("backup"), project, TestProject.Dev, $"stn{Suffix}");
        Person[] readers = [await SignInAsync("requester"), await SignInAsync("viewer")];
        var before = await Database.RowCountsAsync();

        foreach (var person in readers)
        {
            await OpenRequestAsync(person, changeRequestId);
            await Expect(person.Page.GetByTestId(TestIds.RequestNotFound)).ToBeVisibleAsync();
            await AssertStaysAbsentAsync(person.Page.GetByTestId(TestIds.RequestHeader), AbsenceWatch);
            await StepAsync(person, "not-found");
        }

        CollectionAssert.AreEqual(before.ToList(), (await Database.RowCountsAsync()).ToList(), "Only opening the request, yet rows were written.");
    }

    /// <summary>The provider's users whose roles the table allows <paramref name="action"/>.</summary>
    private static IEnumerable<LocalOidcUser> PeopleWho(AppAction action) =>
        LocalOidcUsers.All.Where(user => RoleMatrix.Allows(action, user.Roles));
}
