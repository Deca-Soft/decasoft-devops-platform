using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// A component rendered with a circuit's own services, kept alive so it re-renders when the circuit's state changes.
/// Blazor's HtmlRenderer runs the component's real lifecycle without a browser; no events and no JavaScript.
/// </summary>
internal sealed class RenderedPage : IAsyncDisposable
{
    private readonly HtmlRenderer _renderer;
    private HtmlRootComponent _root;

    private RenderedPage(HtmlRenderer renderer) => _renderer = renderer;

    public static async Task<RenderedPage> RenderAsync<TComponent>(TestCircuit circuit, string path)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(circuit);
        var navigation = (IHostEnvironmentNavigationManager)circuit.Services.GetRequiredService<NavigationManager>();
        navigation.Initialize("https://localhost/", "https://localhost" + path);

        var page = new RenderedPage(new HtmlRenderer(circuit.Services, circuit.Services.GetRequiredService<ILoggerFactory>()));
        await page._renderer.Dispatcher.InvokeAsync(async () =>
        {
            page._root = await page._renderer.RenderComponentAsync<TComponent>();
            await page._root.QuiescenceTask;
        });
        return page;
    }

    public Task<string> HtmlAsync() => _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());

    public ValueTask DisposeAsync() => _renderer.DisposeAsync();
}
