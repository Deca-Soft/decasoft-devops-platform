using System.Diagnostics.CodeAnalysis;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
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
}
