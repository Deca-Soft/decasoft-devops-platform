using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

// Services taking IAuthorizer cover every service a page runs (OperationAuthorizationTests); found by reflection so
// a new method or service is checked without a new test.
[TestClass]
public sealed class ServiceRoleCheckTests
{
    private static readonly Dictionary<Type, object> SampleArguments = new()
    {
        [typeof(InventoryItemFilter)] = new InventoryItemFilter(),
        [typeof(PageRequest<InventoryItemSort>)] = new PageRequest<InventoryItemSort>(0, null, InventoryItemSort.Name, Descending: false),
    };

    public TestContext TestContext { get; set; } = null!;

    public static IEnumerable<object[]> ServiceMethods =>
        ServicesTakingTheAuthorizer().SelectMany(service => PublicMethods(service).Select(method => new object[] { service.Name, Signature(method) }));

    [TestMethod]
    public void TheServicesTheInventoryPageRunsAreChecked()
    {
        var services = ServicesTakingTheAuthorizer().Select(service => service.Name).ToList();

        Assert.Contains(nameof(InventoryQueries), services);
        Assert.Contains(nameof(InventoryScanRequests), services);
    }

    [TestMethod]
    [DynamicData(nameof(ServiceMethods))]
    public async Task EveryServiceMethodRunFromACircuitWithoutAnAppRoleIsForbiddenAndTouchesNothing(string service, string method)
    {
        var serviceType = ServicesTakingTheAuthorizer().Single(type => type.Name == service);
        var methodInfo = PublicMethods(serviceType).Single(candidate => Signature(candidate) == method);
        var arguments = ArgumentsFor(methodInfo, TestContext.CancellationToken);
        var inventory = new InMemoryInventory().WithResource("app-one");
        var trigger = new TouchCountingSyncTrigger();
        using var entra = new LocalEntra { Roles = [AppRoles.Admin] };
        await using var factory = new WebHostFactory(localEntra: entra, configureServices: services =>
        {
            inventory.ReplaceRepositories(services);
            trigger.Replace(services);
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken, withoutRoles: true);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => RunAsync(circuit.Runner, serviceType, methodInfo, arguments, TestContext.CancellationToken));

        Assert.AreEqual(DomainErrorKind.Forbidden, error.Kind);
        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.AreEqual(0, inventory.Reads);
        Assert.AreEqual(0, trigger.Touches);
    }

    private static IEnumerable<Type> ServicesTakingTheAuthorizer() =>
        typeof(IAuthorizer).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => type.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(IAuthorizer))))
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

    private static IEnumerable<MethodInfo> PublicMethods(Type service) =>
        service.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .OrderBy(Signature, StringComparer.Ordinal);

    private static string Signature(MethodInfo method) =>
        $"{method.Name}({string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})";

    private static Task RunAsync(IOperationRunner runner, Type serviceType, MethodInfo method, object[] arguments, CancellationToken cancellationToken) =>
        (Task)typeof(ServiceRoleCheckTests)
            .GetMethod(nameof(RunAsServiceAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(serviceType)
            .Invoke(null, BindingFlags.DoNotWrapExceptions, null, [runner, method, arguments, cancellationToken], null)!;

    private static Task RunAsServiceAsync<TService>(IOperationRunner runner, MethodInfo method, object[] arguments, CancellationToken cancellationToken)
        where TService : notnull =>
        runner.RunAsync<TService>(
            (service, _) => method.Invoke(service, BindingFlags.DoNotWrapExceptions, null, arguments, null) as Task ?? Task.CompletedTask,
            cancellationToken);

    private static object[] ArgumentsFor(MethodInfo method, CancellationToken cancellationToken) =>
        [.. method.GetParameters().Select(parameter => ArgumentFor(parameter, method, cancellationToken))];

    private static object ArgumentFor(ParameterInfo parameter, MethodInfo method, CancellationToken cancellationToken)
    {
        if (parameter.ParameterType == typeof(CancellationToken))
        {
            return cancellationToken;
        }

        Assert.IsTrue(
            SampleArguments.TryGetValue(parameter.ParameterType, out var sample),
            $"{method.DeclaringType?.Name}.{method.Name} takes a {parameter.ParameterType.Name}: add a valid sample to {nameof(SampleArguments)}.");
        return sample;
    }

    private sealed class TouchCountingSyncTrigger : IInventorySyncTrigger
    {
        private int _touches;

        public int Touches => Volatile.Read(ref _touches);

        public bool IsConfigured
        {
            get
            {
                Interlocked.Increment(ref _touches);
                return true;
            }
        }

        public void RequestScan() => Interlocked.Increment(ref _touches);

        public void Replace(IServiceCollection services)
        {
            services.RemoveAll<IInventorySyncTrigger>();
            services.AddSingleton<IInventorySyncTrigger>(this);
        }
    }
}
