using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class RemovalRefusalViewModelTests
{
    private static readonly DateTimeOffset RefusedAt = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string HiddenTypesHint = "The count may include hidden types; tick Show hidden types to list them.";

    [TestMethod]
    public void ARefusedGroupOffersTheButtonOnlyToWhoMayApprove()
    {
        var refusal = Refusal(InventoryRemovalRefusalStatus.Refused);

        var forAdmin = refusal.ToViewModel(canApprove: true, RefusedAt, timeZoneId: null);
        var forViewer = refusal.ToViewModel(canApprove: false, RefusedAt, timeZoneId: null);

        Assert.IsTrue(forAdmin.CanApprove);
        Assert.IsFalse(forViewer.CanApprove);
        Assert.AreEqual("The last scan of rg-a would remove 6 of its 10 resources, which usually means lost read access. Nothing was deleted.", forViewer.Text.Plain);
        Assert.IsNull(forViewer.ApprovalText);
    }

    [TestMethod]
    public void AnApprovedRemovalSaysWhenItEndsAndOffersNoSecondApproval()
    {
        var approved = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt.AddHours(1));

        var model = approved.ToViewModel(canApprove: true, RefusedAt.AddHours(2), timeZoneId: null);

        Assert.IsFalse(model.CanApprove);
        Assert.AreEqual(
            "An Admin approved this removal at Dec 6, 09:00 UTC. The next run deletes exactly these 6 resources if they are still the ones to go; the approval ends with that run or at Dec 7, 09:00 UTC.",
            model.ApprovalText?.Plain);
    }

    [TestMethod]
    public void TheApprovalTimesShowInTheViewersZoneEachWithItsExactUtcTime()
    {
        var approved = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt.AddHours(1));

        var model = approved.ToViewModel(canApprove: true, RefusedAt.AddHours(2), timeZoneId: "America/UTC/Buenos_Aires");

        Assert.AreEqual(
            "An Admin approved this removal at Dec 6, 06:00. The next run deletes exactly these 6 resources if they are still the ones to go; the approval ends with that run or at Dec 7, 06:00.",
            model.ApprovalText?.Plain);
        Assert.AreEqual(
            "2026-12-06 09:00:00 UTC | 2026-12-07 09:00:00 UTC",
            string.Join(" | ", model.ApprovalText!.Parts.Where(part => part.Time is not null).Select(part => part.Time!.UtcTitle)));
    }

    [TestMethod]
    public void AnApprovalThatLapsedUnusedCanBeGivenAgain()
    {
        var approved = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt);

        var model = approved.ToViewModel(canApprove: true, RefusedAt + InventoryRemovalRefusal.ApprovalLifetime, timeZoneId: null);

        Assert.IsTrue(model.CanApprove);
        Assert.AreEqual("The approval given at Dec 6, 08:00 UTC expired unused.", model.ApprovalText?.Plain);
    }

    [TestMethod]
    public void TheUnconfiguredGroupsRefusalSaysWhatWasRefused()
    {
        var refusal = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.Implausible, null, null, 11, 10, $"{Subscription}/rg-b:10", true, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var model = refusal.ToViewModel(canApprove: false, RefusedAt, timeZoneId: null);

        Assert.AreEqual(
            "Removing the resource groups that are no longer a project environment or in Inventory:ResourceGroups (rg-b) was refused at Dec 6, 08:00 UTC: it would delete 10 of 11 resources, which looks like a mistake in the environments or the configuration. Nothing was deleted.",
            model.Text.Plain);
    }

    [TestMethod]
    [DataRow(InventoryRemovalRefusalReason.NoGroupConfigured, "no project has an environment and Inventory:ResourceGroups lists no resource group.")]
    [DataRow(InventoryRemovalRefusalReason.TooManyGroups, "there are too many resource groups to judge it.")]
    public void AnUnconfiguredRefusalThatCantBeApprovedSaysWhyAndOffersNoButton(InventoryRemovalRefusalReason reason, string why)
    {
        var refusal = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, reason, null, null, 5, 0, null, false, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var model = refusal.ToViewModel(canApprove: true, RefusedAt, timeZoneId: null);

        Assert.AreEqual($"Removing the resource groups no longer inventoried was refused at Dec 6, 08:00 UTC: {why} Nothing was deleted.", model.Text.Plain);
        Assert.IsFalse(model.CanApprove);
    }

    [TestMethod]
    public void ARemovalTooLargeToHashOffersNoButtonEvenToAnAdmin()
    {
        var model = (Refusal(InventoryRemovalRefusalStatus.Refused) with { IsApprovable = false }).ToViewModel(canApprove: true, RefusedAt, timeZoneId: null);

        Assert.IsFalse(model.CanApprove);
    }

    [TestMethod]
    public void TheUnconfiguredGroupsAreNamedUpToFive()
    {
        var groups = string.Join('\n', Enumerable.Range(1, 7).Select(n => $"{Subscription:D}/rg-{n}:1"));
        var refusal = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.Implausible, null, null, 8, 7, groups, true, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var model = refusal.ToViewModel(canApprove: false, RefusedAt, timeZoneId: null);

        Assert.Contains("(rg-1, rg-2, rg-3, rg-4, rg-5 and 2 more)", model.Text.Plain);
    }

    [TestMethod]
    public void WhileHiddenTypesAreLeftOutEveryCountSaysItIncludesThemAndHowToListThem()
    {
        var group = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt.AddHours(1));
        var unconfigured = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.Implausible, null, null, 11, 10, $"{Subscription}/rg-b:10", true, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var groupModel = group.ToViewModel(canApprove: true, RefusedAt.AddHours(2), timeZoneId: null, hidingTypes: true);
        var unconfiguredModel = unconfigured.ToViewModel(canApprove: true, RefusedAt, timeZoneId: null, hidingTypes: true);

        Assert.AreEqual($"The last scan of rg-a would remove 6 of its 10 resources, which usually means lost read access. Nothing was deleted. {HiddenTypesHint}", groupModel.Text.Plain);
        Assert.EndsWith($"at Dec 7, 09:00 UTC. {HiddenTypesHint}", groupModel.ApprovalText!.Plain);
        Assert.EndsWith($"which looks like a mistake in the environments or the configuration. Nothing was deleted. {HiddenTypesHint}", unconfiguredModel.Text.Plain);
    }

    [TestMethod]
    public void ARefusalWithoutCountsNeedsNoHintAboutHiddenTypes()
    {
        var refusal = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.NoGroupConfigured, null, null, 5, 0, null, false, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var model = refusal.ToViewModel(canApprove: true, RefusedAt, timeZoneId: null, hidingTypes: true);

        Assert.DoesNotContain(HiddenTypesHint, model.Text.Plain);
    }

    [TestMethod]
    [DataRow(InventoryRemovalRefusal.VersionConflictCode)]
    [DataRow(InventoryRemovalRefusal.NotRefusedCode)]
    [DataRow(InventoryRemovalRefusal.NotApprovableCode)]
    public void AnApprovalRefusedBecauseTheRefusalChangedHasItsOwnMessage(string code) =>
        Assert.AreEqual(
            "This refused removal changed after the page loaded it, so it wasn't approved. Check it again; the page now shows its latest state.",
            InventoryRemovalRefusalMapper.DescribeApprovalConflict(code));

    [TestMethod]
    public void OtherCodesAreLeftToTheTranslator() =>
        Assert.IsNull(InventoryRemovalRefusalMapper.DescribeApprovalConflict("auth.forbidden"));

    private static InventoryRemovalRefusalDto Refusal(InventoryRemovalRefusalStatus status, DateTimeOffset? approvedAt = null) =>
        new(1, 0, InventoryRemovalGuard.GroupScan, InventoryRemovalRefusalReason.Implausible, Subscription, "rg-a", 10, 6, null, true, status, RefusedAt, approvedAt, approvedAt + InventoryRemovalRefusal.ApprovalLifetime);
}
