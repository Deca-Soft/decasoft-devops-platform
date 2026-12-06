using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The guard reads the EF model only; no database is opened, so it runs in CI.
[TestClass]
public sealed class ReadSelectorGuardTests
{
    private static readonly IModel Model = BuildPlatformModel();

    [TestMethod]
    public void TheEntityItselfIsRejected() =>
        AssertRejected<InventoryScan>(s => s);

    [TestMethod]
    public void AnAnonymousTypeHoldingAnEntityIsRejected() =>
        AssertRejected(s => new { s.Id, Scan = s });

    [TestMethod]
    public void ANamedDtoHoldingAnEntityIsRejected() =>
        AssertRejected(s => new ScanHolder(s.Id, s));

    [TestMethod]
    public void ACollectionOfDtosHoldingAnEntityIsRejected() =>
        AssertRejected(s => new ScanHolderPage(new List<ScanHolder> { new(s.Id, s) }));

    [TestMethod]
    public void AnEntityStoredInAnObjectPropertyIsRejected() =>
        AssertRejected(s => new LooseHolder { Id = s.Id, Payload = s });

    [TestMethod]
    public void AnEntityInsideAnObjectArrayIsRejected() =>
        AssertRejected<object[]>(s => new object[] { s.Id, s });

    [TestMethod]
    public void AnEntityChosenByAConditionalIsRejected() =>
        AssertRejected<object>(s => s.Id > 0 ? s : s.ResourceGroup);

    [TestMethod]
    public void TheApplicationDtosAreAccepted()
    {
        ReadSelectorGuard.EnsureNoEntity<InventoryItem, InventoryItemDto>(Model, i =>
            new InventoryItemDto(i.Id, i.Name, i.Type, i.ResourceGroup, i.Location, i.ResourceId, i.LastSeenAtUtc));
        ReadSelectorGuard.EnsureNoEntity<InventoryScan, InventoryScanDto>(Model, s =>
            new InventoryScanDto(s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode, s.Kind));
    }

    [TestMethod]
    public void AValidNamedDtoWithANestedDtoListIsAccepted() =>
        ReadSelectorGuard.EnsureNoEntity<InventoryScan, ScanSummaryPage>(
            Model,
            s => new ScanSummaryPage(new List<ScanSummary> { new(s.Id, s.ResourceGroup, s.StartedAtUtc) }, (object)s.Id));

    [TestMethod]
    public void TheEntitiesComeFromTheModel()
    {
        var builder = new ModelBuilder();
        builder.Entity<Widget>().HasKey(w => w.Id);
        var widgetModel = builder.FinalizeModel();

        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity<Widget, WidgetHolder>(widgetModel, w => new WidgetHolder(w)));
        ReadSelectorGuard.EnsureNoEntity<InventoryScan, WidgetHolder>(Model, s => new WidgetHolder(new Widget { Id = s.Id }));
    }

    private static void AssertRejected<TResult>(Expression<Func<InventoryScan, TResult>> selector) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(Model, selector));

    private static IModel BuildPlatformModel()
    {
        using var context = new PlatformDbContextDesignTimeFactory().CreateDbContext([]);
        return context.Model;
    }

    private sealed record ScanHolder(int Id, InventoryScan Scan);

    private sealed record ScanHolderPage(List<ScanHolder> Rows);

    private sealed class LooseHolder
    {
        public int Id { get; init; }

        public object? Payload { get; init; }
    }

    private sealed record ScanSummary(int Id, string ResourceGroup, DateTimeOffset StartedAtUtc);

    private sealed record ScanSummaryPage(List<ScanSummary> Rows, object Tag);

    private sealed class Widget
    {
        public int Id { get; set; }
    }

    private sealed record WidgetHolder(Widget Widget);
}
