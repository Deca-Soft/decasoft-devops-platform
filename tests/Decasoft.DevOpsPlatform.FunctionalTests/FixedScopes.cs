using Decasoft.DevOpsPlatform.Application.Azure;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>Stands in for the subscriptions and groups the platform's identity can read: a fixed list. A test types its own group names.</summary>
internal sealed class FixedScopes : IAzureScopeDirectory
{
    public static readonly Guid Development = Guid.Parse("00000000-0000-0000-0000-0000000000f1");
    public static readonly Guid Production = Guid.Parse("00000000-0000-0000-0000-0000000000f2");

    public static IReadOnlyList<AzureSubscription> Subscriptions { get; } =
        [new(Development, "Functional Development"), new(Production, "Functional Production")];

    public Task<AzureScopeList> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new AzureScopeList(Subscriptions, [new(Development, "rg-functional-dev"), new(Production, "rg-functional-prod")], MoreThanListed: false));
}
