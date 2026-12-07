using Bunit;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

/// <summary>A bUnit context with the services the host's Program.cs gives a page, the runner replaced by the test's.</summary>
internal static class PageContext
{
    public static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    public static BunitContext Create(FakeOperationRunner runner)
    {
        var context = new BunitContext();
        // Fluent's web components and the page's own modules call JS that no test browser answers; Loose answers each with default.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddFluentUIComponents();
        context.Services.AddSingleton<IOperationRunner>(runner);
        context.Services.AddScoped<IUserTimeZone, UserTimeZone>();
        context.Services.AddSingleton(new InventoryRunNotifier(NullLogger<InventoryRunNotifier>.Instance).Events);
        context.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        return context;
    }
}
