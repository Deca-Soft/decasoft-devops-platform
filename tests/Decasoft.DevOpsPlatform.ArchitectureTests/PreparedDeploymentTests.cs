using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// A template reaches a preview or an approval bundle only as a <see cref="PreparedDeployment"/>, and only
/// <see cref="PreparedDeployment.Prepare"/>, which runs the template gate and the parameter validator, builds one (DOP-97).
/// Reflection (<c>RuntimeHelpers.GetUninitializedObject</c>) is not seen.
/// </summary>
[TestClass]
public sealed class PreparedDeploymentTests
{
    private const BindingFlags Everything = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Assembly[] ProductionAssemblies =
    [
        typeof(Domain.Blueprints.Blueprint).Assembly,
        typeof(PreparedDeployment).Assembly,
        typeof(Infrastructure.Azure.DependencyInjection).Assembly,
        typeof(Infrastructure.Persistence.DependencyInjection).Assembly,
        typeof(Web.UI.Pages.Inventory).Assembly,
        typeof(Hosts.Web.Components.Layout.MainLayout).Assembly,
    ];

    [TestMethod]
    public void OnlyItsOwnPrivateConstructorBuildsOne()
    {
        var type = typeof(PreparedDeployment);

        var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.IsTrue(type.IsSealed, "A subclass could carry any template.");
        Assert.IsNotEmpty(constructors);
        Assert.IsTrue(constructors.All(constructor => constructor.IsPrivate), "Every PreparedDeployment constructor must be private.");
        Assert.IsNull(type.GetMethod("<Clone>$", Everything), "A record's clone lets 'with' change a validated value.");
        Assert.IsEmpty(type.GetProperties(Everything).Where(property => property.SetMethod is not null).Select(property => property.Name).ToList());
    }

    [TestMethod]
    public void PrepareIsTheOnlyProductionMethodThatReturnsOne()
    {
        var returning = ProductionAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => type.GetMethods(Everything).Select(method => (Type: type, Method: method)))
            .Where(entry => Returns(entry.Method.ReturnType))
            .Select(entry => $"{entry.Type.FullName}.{entry.Method.Name}")
            .ToList();

        CollectionAssert.AreEqual(new List<string> { $"{typeof(PreparedDeployment).FullName}.{nameof(PreparedDeployment.Prepare)}" }, returning);
    }

    [TestMethod]
    public void ThePreviewPortTakesAPreparedDeploymentAndNoTemplateText()
    {
        var parameters = typeof(IPreviewService).GetMethods().SelectMany(method => method.GetParameters()).ToList();

        Assert.IsTrue(parameters.Any(parameter => parameter.ParameterType == typeof(PreparedDeployment)));
        Assert.IsFalse(parameters.Any(parameter => parameter.ParameterType == typeof(string)), "A string parameter would let a template skip the gate.");
    }

    // The scope travels inside the prepared deployment, so a preview and a bundle can't name two different groups.
    [TestMethod]
    public void NeitherThePreviewPortNorTheGeneratorTakesAScopeOfItsOwn()
    {
        var parameterTypes = typeof(IPreviewService).GetMethods()
            .Concat(typeof(DeploymentScriptGenerator).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .SelectMany(method => method.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToList();

        Assert.IsNotEmpty(parameterTypes);
        Assert.DoesNotContain(typeof(ResourceGroupScope), parameterTypes);
    }

    private static bool Returns(Type type) =>
        type == typeof(PreparedDeployment)
        || (type.IsGenericType && type.GetGenericArguments().Any(Returns));
}
