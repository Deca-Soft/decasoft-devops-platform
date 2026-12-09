using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ArchitectureTests;

/// <summary>
/// DOP-232: a child component with [SupplyParameterFromQuery], first rendered while the address changes, subscribes to the query
/// provider while it enumerates its subscribers, and the navigation fails. Only routable pages use it
/// (https://learn.microsoft.com/aspnet/core/blazor/fundamentals/navigation#query-strings); a child gets the value as a [Parameter].
/// </summary>
[TestClass]
public sealed class QueryParameterTests
{
    private static readonly Assembly[] ComponentAssemblies =
    [
        typeof(Web.UI.Pages.Inventory).Assembly,
        typeof(Hosts.Web.Components.Layout.MainLayout).Assembly,
    ];

    [TestMethod]
    public void OnlyRoutablePagesTakeAValueFromTheQueryString()
    {
        var takers = ComponentAssemblies.SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(property => property.IsDefined(typeof(SupplyParameterFromQueryAttribute), inherit: true)))
            .ToList();

        var children = takers.Where(type => !type.IsDefined(typeof(RouteAttribute), inherit: false)).Select(type => type.FullName).ToList();

        Assert.Contains(typeof(Web.UI.Pages.Approvals), takers, "The check no longer sees the pages that read the query string.");
        Assert.IsEmpty(children, $"Only a routable page may use [SupplyParameterFromQuery]; pass the value down as a [Parameter]: {string.Join(", ", children)}.");
    }
}
