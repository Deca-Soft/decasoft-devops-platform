using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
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

    public static Task<RenderedPage> RenderAsync<TComponent>(TestCircuit circuit, string path)
        where TComponent : IComponent => RenderAsync<TComponent>(circuit, path, ParameterView.Empty);

    /// <summary>Also returns the component, so a test can call the handler a click would run.</summary>
    public static async Task<(RenderedPage Page, TComponent Component)> RenderWithComponentAsync<TComponent>(TestCircuit circuit, string path)
        where TComponent : IComponent
    {
        TComponent? component = default;
        var page = await RenderAsync<Capture<TComponent>>(
            circuit, path, ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(Capture<TComponent>.Captured)] = (Action<TComponent>)(c => component = c) }));
        return (page, component ?? throw new InvalidOperationException($"{typeof(TComponent).Name} was not rendered."));
    }

    public Task<string> HtmlAsync() => _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());

    /// <summary>Runs on the renderer's dispatcher, as an event handler would.</summary>
    public Task InvokeAsync(Func<Task> work) => _renderer.Dispatcher.InvokeAsync(work);

    public ValueTask DisposeAsync() => _renderer.DisposeAsync();

    private static async Task<RenderedPage> RenderAsync<TComponent>(TestCircuit circuit, string path, ParameterView parameters)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(circuit);
        var navigation = (IHostEnvironmentNavigationManager)circuit.Services.GetRequiredService<NavigationManager>();
        navigation.Initialize("https://localhost/", "https://localhost" + path);

        var page = new RenderedPage(new HtmlRenderer(circuit.Services, circuit.Services.GetRequiredService<ILoggerFactory>()));
        await page._renderer.Dispatcher.InvokeAsync(async () =>
        {
            page._root = await page._renderer.RenderComponentAsync<TComponent>(parameters);
            await page._root.QuiescenceTask;
        });
        return page;
    }

    private sealed class Capture<TComponent> : IComponent
        where TComponent : IComponent
    {
        private RenderHandle _handle;

        [Parameter]
        public Action<TComponent>? Captured { get; set; }

        public void Attach(RenderHandle renderHandle) => _handle = renderHandle;

        public Task SetParametersAsync(ParameterView parameters)
        {
            parameters.SetParameterProperties(this);
            _handle.Render(builder =>
            {
                builder.OpenComponent<TComponent>(0);
                builder.AddComponentReferenceCapture(1, component => Captured?.Invoke((TComponent)component));
                builder.CloseComponent();
            });
            return Task.CompletedTask;
        }
    }
}
