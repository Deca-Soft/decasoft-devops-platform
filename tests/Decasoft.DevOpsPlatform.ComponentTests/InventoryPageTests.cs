using Bunit;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Pages;

namespace Decasoft.DevOpsPlatform.ComponentTests;

[TestClass]
public sealed class InventoryPageTests
{
    private const string LoadError = "The inventory couldn't be loaded. Try again in a moment.";
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private readonly FakeOperationRunner runner = new();

    public InventoryPageTests()
    {
        runner.Answer<InventoryQueries, InventoryVisibilityDto>(new InventoryVisibilityDto(InventoryScopeKind.All, SeesAnyEnvironment: true));
        runner.Answer<InventoryScanRequests, InventoryScanAccess>(new InventoryScanAccess(IsConfigured: true, CanRequest: true));
        runner.Answer<InventoryQueries, InventoryScanDto?>(null);
        runner.Answer<InventoryQueries, IReadOnlyList<InventoryScanDto>>([]);
        runner.Answer<InventoryScanRequests, InventoryUnscannedGroupsDto>(InventoryUnscannedGroupsDto.None);
        runner.Answer<InventoryQueries, IReadOnlyList<string>>([]);
        runner.Answer<InventoryRemovalApprovals, InventoryRemovalRefusalsDto>(new InventoryRemovalRefusalsDto([], CanApprove: false, MoreThanListed: false, PageContext.Now));
        runner.Answer<InventoryQueries, int>(1);
        runner.Answer<InventoryQueries, IReadOnlyList<InventoryItemDto>>([Item("app-billing")]);
    }

    [TestCleanup]
    public void EveryCallTheTestMadeWasAnswered() =>
        Assert.IsEmpty(runner.Unanswered, string.Join(", ", runner.Unanswered.Select(call => $"{call.Service.Name} -> {call.Result.Name}")));

    [TestMethod]
    public void WhileTheRowsLoadThePageShowsNeitherTheEmptyStateNorAnErrorUntilTheyArrive()
    {
        var count = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.AnswerWith<InventoryQueries, int>(() => count.Task);
        runner.Answer<InventoryQueries, IReadOnlyList<InventoryItemDto>>([]);
        using var context = PageContext.Create(runner);

        var page = Render(context);

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryEmpty}]"), "Nothing is known to be empty before the rows arrive.");
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryError}]"));
        count.SetResult(0);
        page.WaitForElement($"[data-testid={TestIds.InventoryEmpty}]", Wait);
    }

    [TestMethod]
    public void AnInventoryWithNoRowsSaysNoResourcesYetWithoutOfferingToClearFilters()
    {
        runner.Answer<InventoryQueries, int>(0);
        runner.Answer<InventoryQueries, IReadOnlyList<InventoryItemDto>>([]);
        using var context = PageContext.Create(runner);

        var page = Render(context);

        var empty = page.WaitForElement($"[data-testid={TestIds.InventoryEmpty}]", Wait);
        Assert.AreEqual("No resources yet", empty.QuerySelector("h2")?.TextContent);
        Assert.AreEqual("status", empty.GetAttribute("role"));
        Assert.DoesNotContain("Clear filters", empty.TextContent, "Nothing is filtered, so there is nothing to clear.");
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryError}]"));
    }

    [TestMethod]
    public void ARowsReadThatFailsShowsTheLoadErrorAsAnAlertWithoutItsCause()
    {
        runner.Fail<InventoryQueries, int>(new TimeoutException("Server=sql-test; the database did not answer."));
        using var context = PageContext.Create(runner);

        var page = Render(context);

        var error = page.WaitForElement($"[data-testid={TestIds.InventoryError}]", Wait);
        Assert.IsTrue(runner.WasCalled<InventoryQueries, int>());
        Assert.AreEqual(LoadError, error.TextContent.Trim());
        Assert.AreEqual("alert", error.GetAttribute("role"));
        Assert.DoesNotContain("Server=", page.Markup);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryEmpty}]"), "A list that never loaded isn't an empty one.");
    }

    [TestMethod]
    public void AStatusReadRefusedForPermissionShowsOnlyTheAccessMessage()
    {
        runner.Fail<InventoryQueries, InventoryVisibilityDto>(Forbidden());
        using var context = PageContext.Create(runner);

        var page = Render(context);

        Assert.IsTrue(runner.WasCalled<InventoryQueries, InventoryVisibilityDto>());
        AssertOnlyTheAccessMessage(page);
    }

    [TestMethod]
    public void ARowsReadRefusedForPermissionShowsOnlyTheAccessMessage()
    {
        runner.Fail<InventoryQueries, int>(Forbidden());
        using var context = PageContext.Create(runner);

        var page = Render(context);

        page.WaitForAssertion(() => AssertOnlyTheAccessMessage(page), Wait);
        Assert.IsTrue(runner.WasCalled<InventoryQueries, int>());
    }

    private static void AssertOnlyTheAccessMessage(IRenderedComponent<Inventory> page)
    {
        var message = page.Find($"[data-testid={TestIds.AccessMessage}]");
        Assert.AreEqual(DomainErrorTranslator.Forbidden.Text, message.TextContent.Trim());
        Assert.DoesNotContain("Sign in again", message.TextContent, "A missing permission is not fixed by signing in again.");
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryGrid}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryFilters}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryScanNow}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.InventoryError}]"));
    }

    private static IRenderedComponent<Inventory> Render(BunitContext context) =>
        context.Render<Inventory>(parameters => parameters.AddCascadingValue(new InventoryViewChoices()));

    private static DomainException Forbidden() =>
        new(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "The user may not read the inventory.");

    private static InventoryItemDto Item(string name) =>
        new(InventoryItemId: 1, name, "Microsoft.Web/sites", "rg-billing", "westeurope",
            $"/subscriptions/{Subscription:D}/resourceGroups/rg-billing/providers/Microsoft.Web/sites/{name}", PageContext.Now.AddHours(-1), Subscription);
}
