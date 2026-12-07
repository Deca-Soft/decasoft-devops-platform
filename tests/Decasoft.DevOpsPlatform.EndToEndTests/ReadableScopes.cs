using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.WebTests;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// Stands in for the subscriptions and groups the platform's identity can read: a fixed list, or a failure as Resource Graph
/// gives when it can't be reached. rg-billing is left out, so an environment that maps it is one the platform can't read.
/// </summary>
internal sealed class ReadableScopes : IAzureScopeDirectory
{
    public const string DevelopmentName = "Decasoft Development";
    public const string ProductionName = "Decasoft Production";

    public static readonly Guid Development = InMemoryInventory.Subscription;
    public static readonly Guid Production = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    private int _reads;
    private TaskCompletionSource? _held;

    public bool Unavailable { get; set; }

    /// <summary>The lists say Azure has more than they hold.</summary>
    public bool Capped { get; set; }

    /// <summary>rg-app-prod comes twice, as a row repeated across Resource Graph pages would without the adapter's check.</summary>
    public bool Repeated { get; set; }

    /// <summary>Ten more groups under Development, so the group list scrolls.</summary>
    public bool Crowded { get; set; }

    public int Reads => Volatile.Read(ref _reads);

    /// <summary>Reads wait until <see cref="Release"/>, so a test sees the lists loading.</summary>
    public void Hold() => Volatile.Write(ref _held, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    public void Release() => Volatile.Read(ref _held)?.TrySetResult();

    public async Task<AzureScopeList> ListAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (Volatile.Read(ref _held) is { } held)
        {
            await held.Task.WaitAsync(cancellationToken);
        }

        if (Unavailable)
        {
            throw new InvalidOperationException("Resource Graph answered 503.");
        }

        AzureResourceGroup[] groups =
        [
            new(Production, "rg-app-prod"),
            new(Development, "rg-sandbox"),
            new(Production, "rg-sandbox"),
            new(Development, InMemoryInventory.DefaultGroup),
            .. Crowded ? Enumerable.Range(1, 10).Select(i => new AzureResourceGroup(Development, $"rg-team-{i:00}")) : [],
        ];
        return new AzureScopeList(
            [new AzureSubscription(Development, DevelopmentName), new AzureSubscription(Production, ProductionName)],
            Repeated ? [groups[0], .. groups] : groups,
            MoreThanListed: Capped);
    }
}
