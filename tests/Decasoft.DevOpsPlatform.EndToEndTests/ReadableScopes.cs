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

    public bool Unavailable { get; set; }

    public int Reads => Volatile.Read(ref _reads);

    public Task<AzureScopeList> ListAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (Unavailable)
        {
            throw new InvalidOperationException("Resource Graph answered 503.");
        }

        return Task.FromResult(new AzureScopeList(
            [new AzureSubscription(Development, DevelopmentName), new AzureSubscription(Production, ProductionName)],
            [
                new AzureResourceGroup(Production, "rg-app-prod"),
                new AzureResourceGroup(Development, "rg-sandbox"),
                new AzureResourceGroup(Production, "rg-sandbox"),
                new AzureResourceGroup(Development, InMemoryInventory.DefaultGroup),
            ],
            MoreThanListed: false));
    }
}
