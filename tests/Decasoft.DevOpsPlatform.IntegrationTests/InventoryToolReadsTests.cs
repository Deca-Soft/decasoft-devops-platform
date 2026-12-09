using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The agent's inventory reads against real SQL (DOP-201): every projection translates, and a page reads the same twice.
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed class InventoryToolReadsTests
{
    private static readonly Guid Subscription = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Member = Guid.Parse("7c1d2e3f-0000-4000-8000-000000000007");
    private static readonly DateTimeOffset At = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private readonly TestCurrentUser _user = new();
    private ServiceProvider? _services;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable(TestSqlServer.EnabledVariable) != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.AddScoped<ICurrentUser>(_ => _user);
        // The catalog's draft tools take the guard, which needs Entra; these tests read only, with the check off as in Development.
        services.AddSingleton<Application.Security.IEntraDirectory>(new WebTests.EntitledEntraDirectory());
        services.AddSingleton(new Application.Security.EntraCheckSettings(Application: null));
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await InScopeAsync(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        await using (var registration = _services.CreateAsyncScope())
        {
            _user.UserId = await registration.ServiceProvider.GetRequiredService<Application.Users.UserRegistration>().RegisterAsync(Member, [], TestContext.CancellationToken);
        }

        await InScopeAsync(async db =>
        {
            var billing = Project.Create(Guid.NewGuid(), "billing", "Billing");
            var payroll = Project.Create(Guid.NewGuid(), "payroll", "Payroll");
            db.AddRange(billing, payroll);
            await db.SaveChangesAsync(TestContext.CancellationToken);
            db.AddRange(
                billing.AddEnvironment(billing.Version, Guid.NewGuid(), "dev", Subscription, "rg-billing-dev", EnvironmentKind.Dev, false),
                payroll.AddEnvironment(payroll.Version, Guid.NewGuid(), "prod", Subscription, "rg-payroll-prod", EnvironmentKind.Prod, true));
            await db.SaveChangesAsync(TestContext.CancellationToken);
            db.Add(billing.AddMember(billing.Version, Guid.NewGuid(), Member));
            foreach (var (name, group) in new[] { ("stbilling01", "rg-billing-dev"), ("stbilling02", "rg-billing-dev"), ("stpayroll01", "rg-payroll-prod"), ("storphan01", "rg-orphans") })
            {
                db.Add(InventoryItem.Create($"/subscriptions/{Subscription}/resourceGroups/{group}/providers/Microsoft.Storage/storageAccounts/{name}", Subscription, group, name, "Microsoft.Storage/storageAccounts", "brazilsouth", "{}", scanId: 1, At));
            }

            await db.SaveChangesAsync(TestContext.CancellationToken);
        });
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is not null)
        {
            await InScopeAsync(db => db.Database.EnsureDeletedAsync());
            await _services.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task EachProjectionTranslatesToSqlUnderAMemberScope()
    {
        var scope = InventoryScope.Member(Member);
        await using var services = _services!.CreateAsyncScope();
        var reads = services.ServiceProvider.GetRequiredService<IInventoryToolReads>();
        var ct = TestContext.CancellationToken;

        var billing = await reads.FindEnvironmentAsync("billing", "dev", scope, ct);
        var payroll = await reads.FindEnvironmentAsync("payroll", "prod", scope, ct);
        var page = await reads.ListInGroupAsync(Subscription, billing!.ResourceGroupKey, "Microsoft.Storage/storageAccounts", "billing", 0, 51, i => new { i.Id, i.Name, i.TagsJson }, ct);
        var hidden = await reads.GetAsync(page[0].Id + 2, scope, i => new { i.Id, i.Name }, ct);
        var named = await reads.ListNamedAsync(["stbilling01", "stpayroll01", "storphan01"], scope, 61, i => new { i.Id, i.Name, i.ResourceGroup }, ct);
        var placements = await reads.ListPlacementsAsync([new InventoryGroupKey(Subscription, "RG-BILLING-DEV"), new InventoryGroupKey(Subscription, "rg-payroll-prod")], scope, ct);

        Assert.AreEqual("True|False", $"{billing.Visible}|{payroll!.Visible}");
        Assert.AreEqual("stbilling01,stbilling02", string.Join(',', page.Select(r => r.Name)));
        Assert.AreEqual("True|", $"{hidden.Exists}|{hidden.Row?.Name}", "stpayroll01 exists outside the member's scope.");
        Assert.AreEqual("stbilling01", string.Join(',', named.Select(r => r.Name)));
        Assert.AreEqual("billing/dev", string.Join(',', placements.Select(p => $"{p.ProjectKey}/{p.EnvironmentName}")));
    }

    [TestMethod]
    public async Task TwoReadsOfTheSamePageReturnTheSameRowsInTheSameOrder()
    {
        await using var services = _services!.CreateAsyncScope();
        var reads = services.ServiceProvider.GetRequiredService<IInventoryToolReads>();
        var key = ResourceGroupNames.KeyOf("rg-billing-dev");

        var first = await reads.ListInGroupAsync(Subscription, key, null, null, 0, 51, i => i.Id, TestContext.CancellationToken);
        var second = await reads.ListInGroupAsync(Subscription, key, null, null, 0, 51, i => i.Id, TestContext.CancellationToken);

        CollectionAssert.AreEqual(first.ToList(), second.ToList());
        Assert.HasCount(2, first);
    }

    [TestMethod]
    public async Task ResolveNamesFindsTheResourceWhenTheProjectKeyAndEnvironmentDifferFromTheStoredOnesOnlyInCase()
    {
        _user.ObjectId = Member;
        _user.Roles = [AppRoles.Requester];
        await using var services = _services!.CreateAsyncScope();
        var tool = services.ServiceProvider.GetServices<IAgentTool>().Single(t => t.Name == InventoryResolveNamesTool.ToolName);
        var input = new ResolveNamesInput(["STBILLING01"], "Billing", "Dev");
        Assert.IsNull(await tool.CheckAsync(input, TestContext.CancellationToken));

        var result = (ResolveNamesResult)await tool.RunAsync(input, TestContext.CancellationToken);

        var resolved = Assert.ContainsSingle(result.Names);
        Assert.AreEqual($"{InventoryResolveNamesTool.Exact}|billing/dev", $"{resolved.Match}|{string.Join(',', resolved.Candidates.Select(c => $"{c.ProjectKey}/{c.Environment}"))}");
    }

    private async Task InScopeAsync(Func<PlatformDbContext, Task> act)
    {
        await using var scope = _services!.CreateAsyncScope();
        await act(scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
    }
}
