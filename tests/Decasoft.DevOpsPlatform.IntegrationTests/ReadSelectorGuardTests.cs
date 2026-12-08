using System.Collections;
using System.Collections.Specialized;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Projects;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The guard reads the EF model only; no database is opened, so it runs in CI.
[TestClass]
public sealed class ReadSelectorGuardTests
{
    private static readonly IModel Model = BuildPlatformModel();
    private static readonly IModel OrderModel = BuildOrderModel();
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void TheEntityItselfIsRejected() =>
        AssertRejected<InventoryScan>(s => s);

    [TestMethod]
    public void AnEntityCastToObjectIsRejected() =>
        AssertRejected<object>(s => (object)s);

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
    public void AnEntityDeepInsideANamedDtoIsRejected() =>
        AssertRejected<DeepPage?>(s => (DeepPage?)null);

    [TestMethod]
    public void AnEntityInAPublicFieldIsRejected() =>
        AssertRejected<FieldHolder?>(s => (FieldHolder?)null);

    [TestMethod]
    public void ASelfReferencingDtoIsAccepted() =>
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, Node>>)(s => new Node(s.Id, null)));

    [TestMethod]
    public void AnEntityPassedToAnObjectConstructorParameterIsRejected() =>
        AssertRejected(s => new ObjectHolder(s));

    [TestMethod]
    public void AnEntityStoredInAnObjectPropertyIsRejected() =>
        AssertRejected(s => new LooseHolder { Id = s.Id, Payload = s });

    [TestMethod]
    public void AnEntityInANestedMemberInitializerIsRejected() =>
        AssertRejected(s => new Outer { Inner = { Payload = s } });

    [TestMethod]
    public void AnEntityInAMemberCollectionInitializerIsRejected() =>
        AssertRejected(s => new ListHolder { Items = { s } });

    [TestMethod]
    public void AnEntityInAnObjectListInitializerIsRejected() =>
        AssertRejected(s => new List<object> { s });

    [TestMethod]
    public void AnEntityInsideAnObjectArrayIsRejected() =>
        AssertRejected<object[]>(s => new object[] { s.Id, s });

    [TestMethod]
    public void AnEntityReadBackFromAnObjectArrayIsRejected() =>
        AssertRejected(s => new object[] { s }[0]);

    [TestMethod]
    public void AnEntityChosenByEitherConditionalBranchIsRejected()
    {
        AssertRejected<object>(s => s.Id > 0 ? s : s.ResourceGroup);
        AssertRejected<object>(s => s.Id > 0 ? s.ResourceGroup : s);
    }

    [TestMethod]
    public void AnEntityOnEitherSideOfACoalesceIsRejected()
    {
        AssertRejected(s => (object?)s ?? "none");
        AssertRejected(s => (object?)null ?? s);
    }

    [TestMethod]
    public void AnEntityReturnedByANestedLambdaIsRejected() =>
        AssertRejected(s => (Func<object>)(() => s));

    [TestMethod]
    public void AnEntityReturnedByAnInvokedLambdaIsRejected() =>
        AssertRejected(s => ((Func<object>)(() => s))());

    [TestMethod]
    public void AnEntityReadBackThroughAnObjectMemberIsRejected() =>
        AssertRejected(s => new ObjectHolder(s).Payload);

    [TestMethod]
    public void AnEntityReadBackThroughAnUntypedCollectionMemberIsRejected() =>
        AssertRejected(s => new UntypedHolder(new object[] { s }).Items);

    [TestMethod]
    public void AnEntityPassedToAMethodIsRejected()
    {
        AssertRejected(s => Tuple.Create<object>(s));
        AssertRejected(s => KeyValuePair.Create<int, object>(s.Id, s));
        AssertRejected(s => Wrap(s));
        AssertRejected(s => Describe(s));
        AssertRejected(s => new object[] { s }.GetValue(0));
        AssertRejected(s => new object[] { s }.Reverse().ToList());
    }

    [TestMethod]
    public void AnEntityProjectedBySelectIsRejected()
    {
        AssertRejected(s => new[] { s.Id }.Select(_ => (object)s).ToList());
        AssertRejected(s => new object[] { s }.Select(x => x).ToList());
        AssertRejected(s => new object[] { s }.AsQueryable().Select(x => x).ToList());
        AssertRejected(s => new[] { s.Id }.SelectMany(_ => new object[] { s }, (_, x) => x).ToList());
    }

    [TestMethod]
    public void AnEntityUsedAsAGroupingKeyIsRejected()
    {
        AssertRejected(s => new[] { s.Id }.GroupBy(_ => (object)s).ToList());
        AssertRejected(s => new[] { s.Id }.AsQueryable().GroupBy(_ => (object)s).ToList());
    }

    [TestMethod]
    public void AnEntityBehindAnUnknownExpressionIsRejected()
    {
        var scan = Expression.Parameter(typeof(InventoryScan), "s");
        var block = Expression.Block(typeof(object), Expression.Convert(scan, typeof(object)));

        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(Model, Expression.Lambda<Func<InventoryScan, object>>(block, scan)));
    }

    [TestMethod]
    public void ANavigationEntityProjectedOrReturnedIsRejected()
    {
        AssertOrderRejected(o => o.Lines.Select(l => (object)l).ToList());
        AssertOrderRejected(o => o.Lines.Cast<object>().ToList());
        AssertOrderRejected(o => o.Lines.MaxBy(l => l.Quantity));
        AssertOrderRejected(o => o.Lines.OrderBy(l => l.Quantity).First());
    }

    [TestMethod]
    public void NavigationsReadForValuesAreAccepted()
    {
        AssertOrderAccepted(o => new { o.Id, Lines = o.Lines.Count(), Big = o.Lines.Any(l => l.Quantity > 10), Total = o.Lines.Sum(l => l.Quantity) });
        AssertOrderAccepted(o => o.Lines.Where(l => l.Quantity > 0).OrderBy(l => l.Name).Select(l => new LineView(l.Name, l.Quantity)).ToList());
        AssertOrderAccepted(o => o.Lines.Select(l => l.Name).FirstOrDefault());
    }

    [TestMethod]
    public void ObjectSequencesWithoutAnEntityAreAccepted()
    {
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, List<object>>>)(s => new object[] { s.Id }.Where(x => x != null).ToList()));
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, List<object>>>)(s => new object[] { s.Id }.AsQueryable().Where(x => x != null).ToList()));
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, List<object>>>)(s => new object[] { s.Id }.Select(x => x).ToList()));
    }

    [TestMethod]
    public void AnEntityReadBackThroughAFrameworkTypeIsRejected()
    {
        AssertRejected(s => Tuple.Create((Array)new object[] { s }).Item1);
        AssertRejected(s => Tuple.Create(new WeakReference(s)).Item1);
        AssertRejected(s => Tuple.Create(new WeakReference<object>(s)).Item1);
        AssertRejected(s => new KeyValuePair<int, Array>(1, new object[] { s }).Value);
        AssertRejected(s => Tuple.Create(new ListDictionary { { "k", s } }).Item1);
        AssertRejected(s => Tuple.Create((ITuple)Tuple.Create<object>(s)).Item1);
        AssertRejected(s => Tuple.Create(new InvalidOperationException { Data = { { "k", s } } }).Item1);
        AssertRejected(s => new[] { (Array)new object[] { s } }.Max());
    }

    [TestMethod]
    public void AnEntityReadBackThroughAnAppTypeThatCanHoldItIsRejected()
    {
        AssertRejected(s => new Pair<Secret>(new Secret(s), 1).First);
        AssertRejected(s => new Pair<SecretScan>(new SecretScan(s), 1).First);
        AssertRejected(s => new Pair<SecretChild>(new SecretChild(s), 1).First);
        AssertRejected(s => new Pair<OpenHolder>(new OpenSub(s), 1).First);
    }

    [TestMethod]
    public void AnAppTypeHoldingAHandleInANativeIntegerIsRejected()
    {
        AssertRejected(s => new Pair<HandleHolder>(new HandleHolder(s), 1).First);
        AssertRejected(s => new Pair<UnsignedHandleHolder>(new UnsignedHandleHolder(s), 1).First);
    }

    [TestMethod]
    public void ValuesReadBackThroughAppTypesAreAccepted()
    {
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, Node?>>)(s => new Node(s.Id, null).Next));
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, Node>>)(s => new ScanAndNode(s, new Node(s.Id, null)).Node));
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryItem, byte[]>>)(i => i.ResourceIdHash));
        ReadSelectorGuard.EnsureNoEntity(
            Model,
            (Expression<Func<InventoryScan, ScanSummary>>)(s => new Pair<ScanSummary>(new ScanSummary(s.Id, s.ResourceGroup, s.StartedAtUtc), 1).First));
    }

    [TestMethod]
    public void AnArrayOfEntitiesIsRejected() =>
        AssertRejected<InventoryScan[]?>(s => (InventoryScan[]?)null);

    [TestMethod]
    public void AnEntityTypedAsItsInterfaceOrASubclassIsRejected()
    {
        var builder = new ModelBuilder();
        builder.Entity<Gadget>().HasKey(g => g.Id);
        var gadgetModel = builder.FinalizeModel();

        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(gadgetModel, (Expression<Func<Gadget, GadgetView?>>)(g => (GadgetView?)null)));
        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(gadgetModel, (Expression<Func<Gadget, Gizmo?>>)(g => (Gizmo?)null)));
    }

    [TestMethod]
    public void TheEntitiesComeFromTheModel()
    {
        var builder = new ModelBuilder();
        builder.Entity<Widget>().HasKey(w => w.Id);
        var widgetModel = builder.FinalizeModel();

        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(widgetModel, (Expression<Func<Widget, WidgetHolder>>)(w => new WidgetHolder(w))));
        ReadSelectorGuard.EnsureNoEntity(Model, (Expression<Func<InventoryScan, WidgetHolder>>)(s => new WidgetHolder(new Widget { Id = s.Id })));
    }

    [TestMethod]
    public void AValidNamedDtoWithANestedDtoListIsAccepted() =>
        ReadSelectorGuard.EnsureNoEntity(
            Model,
            (Expression<Func<InventoryScan, ScanSummaryPage>>)(s => new ScanSummaryPage(new List<ScanSummary> { new(s.Id, s.ResourceGroup, s.StartedAtUtc) }, (object)s.Id)));

    [TestMethod]
    public async Task TheInventorySelectorsAreAccepted()
    {
        var items = GuardingRepository.Create<IInventoryItemRepository>(Model);
        var scans = GuardingRepository.Create<IInventoryScanRepository>(Model);
        var runs = GuardingRepository.Create<IInventoryRunRepository>(Model);
        var refusals = GuardingRepository.Create<IInventoryRemovalRefusalRepository>(Model);
        var audit = GuardingRepository.Create<IAuditEntryRepository>(Model);
        var environments = GuardingRepository.Create<IProjectEnvironmentRepository>(Model);
        var queries = new InventoryQueries(items, scans, environments, new AllowEverything(), new FixedScope(InventoryScope.All));
        var sync = new InventorySync(items, scans, runs, refusals, audit, new ImmediateUnitOfWork(), new FakeTimeProvider(Now));
        var approvals = new InventoryRemovalApprovals(refusals, runs, audit, new ImmediateUnitOfWork(), new AllowEverything(), new ReadsOnlyGuard(), new NoUser(), new FakeTimeProvider(Now));

        await queries.ListPageAsync(new InventoryItemFilter(), new PageRequest<InventoryItemSort>(0, 10, InventoryItemSort.Name, false), TestContext.CancellationToken);
        await queries.GetLatestScanAsync(TestContext.CancellationToken);
        await queries.ListLatestFailedScanPerGroupAsync(TestContext.CancellationToken);
        await queries.ListLatestRemovalRunAsync(TestContext.CancellationToken);
        await sync.RemoveUnconfiguredGroupsAsync([ResourceGroupScope.Create(Guid.NewGuid(), "rg-guard")], TestContext.CancellationToken);
        await approvals.ListOpenAsync(TestContext.CancellationToken);

        Assert.AreEqual(1, GuardingRepository.Checked(items));
        Assert.AreEqual(4, GuardingRepository.Checked(scans));
        Assert.AreEqual(1, GuardingRepository.Checked(refusals));
    }

    [TestMethod]
    public async Task TheProjectSelectorsAreAccepted()
    {
        var projects = GuardingRepository.Create<IProjectRepository>(Model);
        var environments = GuardingRepository.Create<IProjectEnvironmentRepository>(Model);
        var members = GuardingRepository.Create<IProjectMemberRepository>(Model);
        var administration = new ProjectAdministration(
            projects, environments, members, GuardingRepository.Create<IChangeRequestRepository>(Model), GuardingRepository.Create<IAuditEntryRepository>(Model), new ImmediateUnitOfWork(),
            new InventoryGroups(new InventoryConfiguredGroups([]), environments), GuardingRepository.Create<IInventoryScanRepository>(Model),
            new AllowEverything(), new ReadsOnlyGuard(), new NoUser(), new FakeTimeProvider(Now));

        await administration.ListAsync(TestContext.CancellationToken);

        Assert.AreEqual(1, GuardingRepository.Checked(projects));
        Assert.AreEqual(1, GuardingRepository.Checked(environments));
        Assert.AreEqual(1, GuardingRepository.Checked(members));
    }

    [TestMethod]
    public async Task TheUserSelectorsAreAccepted()
    {
        var users = GuardingRepository.Create<IUserRepository>(Model);

        await new UserRegistration(users, new ImmediateUnitOfWork(), new FakeTimeProvider(Now)).RegisterAsync(Guid.NewGuid(), [], TestContext.CancellationToken);
        await new UserSessions(users, new ImmediateUnitOfWork(), new SessionEndNotifier(NullLogger<SessionEndNotifier>.Instance), new FakeTimeProvider(Now)).IsOpenAsync(1, DateTimeOffset.UnixEpoch, TestContext.CancellationToken);

        Assert.AreEqual(2, GuardingRepository.Checked(users));
    }

    private static object Wrap(object value) => value;

    private static string Describe(InventoryScan scan) => scan.ResourceGroup;

    private static void AssertRejected<TResult>(Expression<Func<InventoryScan, TResult>> selector) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(Model, selector));

    private static void AssertOrderRejected<TResult>(Expression<Func<Order, TResult>> selector) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => ReadSelectorGuard.EnsureNoEntity(OrderModel, selector));

    private static void AssertOrderAccepted<TResult>(Expression<Func<Order, TResult>> selector) =>
        ReadSelectorGuard.EnsureNoEntity(OrderModel, selector);

    private static IModel BuildPlatformModel()
    {
        using var context = new PlatformDbContextDesignTimeFactory().CreateDbContext([]);
        return context.Model;
    }

    private static IModel BuildOrderModel()
    {
        var builder = new ModelBuilder();
        builder.Entity<Order>().HasKey(o => o.Id);
        builder.Entity<OrderLine>().HasKey(l => l.Id);
        builder.Entity<Order>().HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId);
        return builder.FinalizeModel();
    }

    private sealed record ScanHolder(int Id, InventoryScan Scan);

    private sealed record ScanHolderPage(List<ScanHolder> Rows);

    private sealed record DeepPage(List<DeepGroup> Groups);

    private sealed record DeepGroup(List<DeepRow> Rows);

    private sealed record DeepRow(InventoryScan Scan);

    private sealed record Node(int Id, Node? Next);

    private sealed record Pair<T>(T First, int Second);

    private sealed record ScanAndNode(InventoryScan Scan, Node Node);

    private sealed class Secret(object value)
    {
        private readonly object _value = value;

        public override string ToString() => _value.ToString() ?? "";
    }

    private sealed class SecretScan(InventoryScan scan)
    {
        private readonly InventoryScan _scan = scan;

        public int Id => _scan.Id;
    }

    private abstract class SecretBase(object value)
    {
        private readonly object _value = value;

        public override string ToString() => _value.ToString() ?? "";
    }

    private sealed class SecretChild(object value) : SecretBase(value);

    private class OpenHolder
    {
        public int Id { get; init; }
    }

    private sealed class OpenSub(object value) : OpenHolder
    {
        public object Value { get; } = value;
    }

    private sealed class HandleHolder(object value)
    {
        private readonly nint _handle = GCHandle.ToIntPtr(GCHandle.Alloc(value));

        public object? Value => GCHandle.FromIntPtr(_handle).Target;
    }

    private sealed class UnsignedHandleHolder(object value)
    {
        private readonly nuint _handle = (nuint)GCHandle.ToIntPtr(GCHandle.Alloc(value));

        public object? Value => GCHandle.FromIntPtr((nint)_handle).Target;
    }

    private sealed class FieldHolder(InventoryScan scan)
    {
        public readonly InventoryScan Scan = scan;
    }

    private sealed record ObjectHolder(object Payload);

    private sealed record UntypedHolder(IEnumerable Items);

    private sealed class LooseHolder
    {
        public int Id { get; set; }

        public object? Payload { get; set; }
    }

    private sealed class Outer
    {
        public LooseHolder Inner { get; } = new();
    }

    private sealed class ListHolder
    {
        public List<object> Items { get; } = [];
    }

    private sealed record ScanSummary(int Id, string ResourceGroup, DateTimeOffset StartedAtUtc);

    private sealed record ScanSummaryPage(List<ScanSummary> Rows, object Tag);

    private sealed class Order
    {
        public int Id { get; set; }

        public List<OrderLine> Lines { get; } = [];
    }

    private sealed class OrderLine
    {
        public int Id { get; set; }

        public int OrderId { get; set; }

        public string Name { get; set; } = "";

        public int Quantity { get; set; }
    }

    private sealed record LineView(string Name, int Quantity);

    private interface IGadget;

    private class Gadget : IGadget
    {
        public int Id { get; set; }
    }

    private sealed class Gizmo : Gadget;

    private sealed record GadgetView(IGadget Gadget);

    private sealed class Widget
    {
        public int Id { get; set; }
    }

    private sealed record WidgetHolder(Widget Widget);

    private sealed class ReadsOnlyGuard : IActionGuard
    {
        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken) => throw new NotSupportedException("These tests only read.");
    }

    private sealed class AllowEverything : IAuthorizer
    {
        public bool IsAllowed(AppAction action) => true;

        public void Demand(AppAction action)
        {
        }
    }

    private sealed class FixedScope(InventoryScope scope) : IVisibleScopeResolver
    {
        public InventoryScope Resolve() => scope;

        public RequestScope ResolveRequests() => throw new NotSupportedException("These tests read the inventory only.");

        public RequestScope ResolveRequests(IEnumerable<string> verifiedRoles) => throw new NotSupportedException("These tests read the inventory only.");
    }

    private sealed class NoUser : ICurrentUser
    {
        public int UserId => throw new InvalidOperationException("A read needs no user.");

        public Guid ObjectId => throw new InvalidOperationException("A read needs no user.");

        public IReadOnlyList<string> Roles => [];
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken) => operation(cancellationToken);
    }
}

// Stands in for any repository: every selector it is handed goes through the guard, and every read returns nothing.
// A proxy rather than a fake per interface, so a repository method added on another branch doesn't break this test.
public class GuardingRepository : DispatchProxy
{
    private IModel _model = null!;
    private int _checked;

    internal static T Create<T>(IModel model)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, GuardingRepository>();
        ((GuardingRepository)(object)proxy)._model = model;
        return proxy;
    }

    internal static int Checked(object proxy) => ((GuardingRepository)proxy)._checked;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        foreach (var selector in (args ?? []).OfType<LambdaExpression>())
        {
            ReadSelectorGuard.EnsureNoEntity(_model, selector);
            _checked++;
        }

        return Nothing(targetMethod.ReturnType);
    }

    private static object? Nothing(Type returnType)
    {
        if (returnType == typeof(void))
        {
            return null;
        }

        if (returnType == typeof(Task))
        {
            return Task.CompletedTask;
        }

        var resultType = returnType.GetGenericArguments()[0];
        object? value = resultType.IsGenericType && resultType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
            ? Array.CreateInstance(resultType.GetGenericArguments()[0], 0)
            : resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [value]);
    }
}
