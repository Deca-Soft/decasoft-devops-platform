using System.Diagnostics.CodeAnalysis;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components.Localization;
using Microsoft.JSInterop;
using NavigationManager = Decasoft.DevOpsPlatform.Application.Inventory.InventoryQueries;

namespace Decasoft.DevOpsPlatform.ArchitectureTests.Probes;

public sealed class ConstructorInjectionProbe(InventoryQueries queries) : ComponentBase
{
    public InventoryQueries Queries { get; } = queries;
}

public sealed class AttributeListProbe : ComponentBase
{
    [EditorRequired, Inject]
    public InventoryQueries Queries { get; set; } = default!;

    [Inject]
    [SuppressMessage("Usage", "CA1000", Justification = "probe")]
    public UserSessions Sessions { get; set; } = default!;
}

public abstract class InjectingBase : ComponentBase
{
    [Inject]
    protected IServiceProvider Services { get; set; } = default!;
}

public sealed class InheritedInjectionProbe : InjectingBase;

public sealed class OwningComponentProbe : OwningComponentBase;

public sealed class AliasProbe : ComponentBase
{
    [Inject]
    public NavigationManager Navigation { get; set; } = default!;
}

public interface IOperationRunner<out T>
{
    T Value { get; }
}

public sealed class LookalikeRunnerProbe : ComponentBase
{
    [Inject]
    public IOperationRunner<string> Runner { get; set; } = default!;
}

public sealed class AllowedInjectionProbe : ComponentBase
{
    [Inject]
    public IOperationRunner Runner { get; set; } = default!;

    [Inject]
    public global::Microsoft.AspNetCore.Components.NavigationManager Navigation { get; set; } = default!;

    [Inject]
    public ILogger<AllowedInjectionProbe> Logger { get; set; } = default!;

    [Inject]
    public Web.UI.Time.IUserTimeZone TimeZone { get; set; } = default!;

    [Inject]
    public IInventoryRunEvents RunEvents { get; set; } = default!;

    [Inject]
    public IRequestEvents RequestEvents { get; set; } = default!;

    [Inject]
    public TimeProvider Time { get; set; } = default!;
}

public sealed class RunNotifierProbe : ComponentBase
{
    [Inject]
    public InventoryRunNotifier Notifier { get; set; } = default!;

    [Inject]
    public IInventoryRunPublisher Publisher { get; set; } = default!;
}

public sealed class RequestNotifierProbe : ComponentBase
{
    [Inject]
    public RequestEventNotifier Notifier { get; set; } = default!;

    [Inject]
    public IRequestEventPublisher Publisher { get; set; } = default!;
}

public sealed class FluentServicesProbe : ComponentBase
{
    [Inject]
    public IDialogService Dialogs { get; set; } = default!;

    [Inject]
    public INotificationService Notifications { get; set; } = default!;

    [Inject]
    public IThemeService Themes { get; set; } = default!;
}

public sealed class DialogContentProbe : FluentDialogInstance
{
    protected override Task OnActionClickedAsync(bool primary) => Task.CompletedTask;
}

public sealed class LocalizerOverrideProbe : FluentDialogInstance
{
    [Inject]
    public override required IFluentLocalizer Localizer { get; set; }

    protected override Task OnActionClickedAsync(bool primary) => Task.CompletedTask;
}

public sealed class FluentBaseProbe(LibraryConfiguration configuration) : FluentComponentBase(configuration);

public sealed class JsRuntimeProbe : ComponentBase
{
    [Inject]
    public IJSRuntime Js { get; set; } = default!;
}

public sealed class ChatNotifierProbe : ComponentBase
{
    [Inject]
    public Application.Conversations.AgentConversationNotifier Notifier { get; set; } = default!;
}
