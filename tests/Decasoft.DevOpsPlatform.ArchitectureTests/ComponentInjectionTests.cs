using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.ArchitectureTests.Probes;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A service injected straight into a component runs outside the runner's per-operation scope, and
/// OperationAuthorizationTests never sees it; components reach services only through IOperationRunner.
/// </summary>
[TestClass]
public sealed class ComponentInjectionTests
{
    private static readonly Assembly[] ComponentAssemblies =
    [
        typeof(Web.UI.Pages.Inventory).Assembly,
        typeof(Hosts.Web.Components.Layout.MainLayout).Assembly,
    ];

    [TestMethod]
    public void ComponentsTakeNoConstructorArgumentsAndInjectOnlyTheRunnerNavigationAndLoggers()
    {
        var components = ComponentAssemblies.SelectMany(assembly => assembly.GetTypes()).Where(IsComponent).ToList();

        var offenders = Offenders(components);

        Assert.IsTrue(components.Any(component => InjectedProperties(component).Any(property => property.PropertyType == typeof(IOperationRunner))),
            "No component injects IOperationRunner: the check no longer sees the components.");
        Assert.IsEmpty(offenders,
            $"Components may take no constructor arguments and may inject only IOperationRunner, NavigationManager and ILogger<T>; found: {string.Join(", ", offenders)}.");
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
        ];
        string[] expected =
        [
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

    private static bool IsComponent(Type type) =>
        type is { IsClass: true, IsAbstract: false } && typeof(IComponent).IsAssignableFrom(type);

    private static IReadOnlyList<string> Offenders(IEnumerable<Type> components) =>
        [.. components.SelectMany(component => component
            .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(constructor => constructor.GetParameters().Length > 0)
            .Select(constructor => $"{component.Name}: constructor({string.Join(", ", constructor.GetParameters().Select(parameter => parameter.ParameterType.Name))})")
            .Concat(InjectedProperties(component)
                .Where(property => !IsAllowed(property.PropertyType))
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

    private static bool IsAllowed(Type type) =>
        type == typeof(IOperationRunner)
        || type == typeof(NavigationManager)
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ILogger<>));
}
