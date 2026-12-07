using System.Reflection;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Web.UI;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>The Projects page picks subscriptions and groups through an Application port; no Azure SDK type reaches the UI.</summary>
[TestClass]
public sealed class AzureScopeDirectoryTests
{
    [TestMethod]
    public void TheScopeDirectoryPortIsDeclaredInApplication() =>
        Assert.AreEqual("Decasoft.DevOpsPlatform.Application", typeof(IAzureScopeDirectory).Assembly.GetName().Name);

    [TestMethod]
    public void TheScopeDirectoryPortSpeaksOnlyApplicationAndSystemTypes()
    {
        var offenders = TypesSpokenBy(typeof(IAzureScopeDirectory))
            .Where(type => type.Assembly != typeof(IAzureScopeDirectory).Assembly && type.Namespace?.StartsWith("System", StringComparison.Ordinal) != true)
            .Select(type => type.FullName)
            .ToList();

        Assert.IsEmpty(offenders, $"IAzureScopeDirectory exposes {string.Join(", ", offenders)}: SDK types stay in Infrastructure.Azure.");
    }

    [TestMethod]
    public void WebUiReferencesNoAzureSdkAssembly()
    {
        var azure = typeof(TestIds).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name ?? string.Empty)
            .Where(name => name.StartsWith("Azure.", StringComparison.Ordinal) || name.StartsWith("Microsoft.Azure.", StringComparison.Ordinal))
            .ToList();

        Assert.IsEmpty(azure, $"Web.UI references {string.Join(", ", azure)}: pages see ViewModels only.");
    }

    [TestMethod]
    public void TheCheckSeesTheTypesInsideAPortsGenericResult() =>
        Assert.Contains(typeof(Uri), TypesSpokenBy(typeof(IPortOverAnotherType)));

    private static HashSet<Type> TypesSpokenBy(Type port)
    {
        var seen = new HashSet<Type>();
        var pending = new Queue<Type>([port]);
        while (pending.TryDequeue(out var type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            foreach (var next in Parts(type))
            {
                pending.Enqueue(next);
            }
        }

        return seen;
    }

    // A type's generic arguments and elements, and, for the platform's own types, what their public members take and give.
    private static IEnumerable<Type> Parts(Type type)
    {
        if (type.HasElementType)
        {
            yield return type.GetElementType()!;
        }

        foreach (var argument in type.IsGenericType ? type.GetGenericArguments() : [])
        {
            yield return argument;
        }

        if (type.Namespace?.StartsWith("Decasoft.DevOpsPlatform", StringComparison.Ordinal) != true)
        {
            yield break;
        }

        const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var method in type.GetMethods(Public))
        {
            yield return method.ReturnType;
            foreach (var parameter in method.GetParameters())
            {
                yield return parameter.ParameterType;
            }
        }

        foreach (var property in type.GetProperties(Public))
        {
            yield return property.PropertyType;
        }
    }

    internal interface IPortOverAnotherType
    {
        Task<IReadOnlyList<Uri>> ListAsync(CancellationToken cancellationToken);
    }
}
