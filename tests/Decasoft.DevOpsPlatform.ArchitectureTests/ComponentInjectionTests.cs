using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.ArchitectureTests.Probes;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components.Localization;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A service injected straight into a component runs outside the runner's per-operation scope, and
/// OperationAuthorizationTests never sees it; components reach services only through IOperationRunner.
/// The UI-only Fluent services, the viewer's time zone, the inventory's run-end events, the request events and the clock are
/// the exceptions docs/17 "UI component library" allows.
/// </summary>
[TestClass]
public sealed class ComponentInjectionTests
{
    private static readonly Assembly[] ComponentAssemblies =
    [
        typeof(Web.UI.Pages.Inventory).Assembly,
        typeof(Hosts.Web.Components.Layout.MainLayout).Assembly,
    ];

    private static readonly Type[] AllowedServices =
    [
        typeof(IOperationRunner),
        typeof(NavigationManager),
        typeof(IDialogService),
        typeof(INotificationService),
        typeof(IThemeService),
        typeof(IUserTimeZone),
        typeof(IInventoryRunEvents),
        typeof(IRequestEvents),
        typeof(Application.Conversations.IAgentConversationEvents),
        typeof(TimeProvider),
    ];

    [TestMethod]
    public void ComponentsTakeNoConstructorArgumentsAndInjectOnlyTheRunnerNavigationLoggersTheTimeZoneAndTheUiOnlyFluentServices()
    {
        var components = ComponentAssemblies.SelectMany(assembly => assembly.GetTypes()).Where(IsComponent).ToList();

        var offenders = Offenders(components);

        Assert.IsTrue(components.Any(component => InjectedProperties(component).Any(property => property.PropertyType == typeof(IOperationRunner))),
            "No component injects IOperationRunner: the check no longer sees the components.");
        Assert.IsEmpty(offenders,
            $"Components may take no constructor arguments and may inject only IOperationRunner, NavigationManager, ILogger<T>, IUserTimeZone, IInventoryRunEvents, IRequestEvents, IAgentConversationEvents, TimeProvider, IDialogService, INotificationService and IThemeService; found: {string.Join(", ", offenders)}.");
    }

    [TestMethod]
    public void TheCheckFindsConstructorsAttributeListsBaseClassesAliasesAndLookalikeTypes()
    {
        Type[] probes =
        [
            typeof(ConstructorInjectionProbe),
            typeof(AttributeListProbe),
            typeof(InheritedInjectionProbe),
            typeof(OwningComponentProbe),
            typeof(AliasProbe),
            typeof(LookalikeRunnerProbe),
            typeof(AllowedInjectionProbe),
            typeof(RunNotifierProbe),
            typeof(RequestNotifierProbe),
        ];
        string[] expected =
        [
            "RunNotifierProbe.Notifier: InventoryRunNotifier",
            "RunNotifierProbe.Publisher: IInventoryRunPublisher",
            "RequestNotifierProbe.Notifier: RequestEventNotifier",
            "RequestNotifierProbe.Publisher: IRequestEventPublisher",
            "ConstructorInjectionProbe: constructor(InventoryQueries)",
            "AttributeListProbe.Queries: InventoryQueries",
            "AttributeListProbe.Sessions: UserSessions",
            "InheritedInjectionProbe.Services: IServiceProvider",
            "OwningComponentProbe.ScopeFactory: IServiceScopeFactory",
            "AliasProbe.Navigation: InventoryQueries",
            "LookalikeRunnerProbe.Runner: IOperationRunner`1",
        ];

        var offenders = Offenders(probes);

        CollectionAssert.AreEquivalent(expected, offenders.ToArray());
    }

    [TestMethod]
    public void TheCheckAllowsTheUiOnlyFluentServicesAndTheDialogBaseButNotTheFluentComponentBaseOrTheJsRuntime()
    {
        Type[] probes =
        [
            typeof(FluentServicesProbe),
            typeof(DialogContentProbe),
            typeof(LocalizerOverrideProbe),
            typeof(FluentBaseProbe),
            typeof(JsRuntimeProbe),
        ];
        string[] expected =
        [
            "LocalizerOverrideProbe.Localizer: IFluentLocalizer",
            "FluentBaseProbe: constructor(LibraryConfiguration)",
            "FluentBaseProbe.ServiceProvider: IServiceProvider",
            "FluentBaseProbe.JSRuntime: IJSRuntime",
            "FluentBaseProbe.Localizer: IFluentLocalizer",
            "JsRuntimeProbe.Js: IJSRuntime",
        ];

        var offenders = Offenders(probes);

        CollectionAssert.AreEquivalent(expected, offenders.ToArray());
    }

    private static bool IsComponent(Type type) =>
        type is { IsClass: true, IsAbstract: false } && typeof(IComponent).IsAssignableFrom(type);

    private static IReadOnlyList<string> Offenders(IEnumerable<Type> components) =>
        [.. components.SelectMany(component => component
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(constructor => constructor.GetParameters().Length > 0)
            .Select(constructor => $"{component.Name}: constructor({string.Join(", ", constructor.GetParameters().Select(parameter => parameter.ParameterType.Name))})")
            .Concat(InjectedProperties(component)
                .Where(property => !IsAllowed(property))
                .Select(property => $"{component.Name}.{property.Name}: {property.PropertyType.Name}")))];

    private static IEnumerable<PropertyInfo> InjectedProperties(Type component)
    {
        for (var type = component; type is not null; type = type.BaseType)
        {
            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (property.IsDefined(typeof(InjectAttribute), inherit: true))
                {
                    yield return property;
                }
            }
        }
    }

    // FluentDialogInstance, the one Fluent base class allowed, brings its localizer and nothing else.
    private static bool IsAllowed(PropertyInfo property) =>
        AllowedServices.Contains(property.PropertyType)
        || (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(ILogger<>))
        || (property.DeclaringType == typeof(FluentDialogInstance) && property.PropertyType == typeof(IFluentLocalizer));
}
