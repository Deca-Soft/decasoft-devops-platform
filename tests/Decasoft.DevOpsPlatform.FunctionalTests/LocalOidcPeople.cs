using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.FunctionalTests;

/// <summary>Stands in for the Entra ID people search: the provider's own users with their fixed oids, so a member added here can sign in.</summary>
internal sealed class LocalOidcPeople : IEntraPeopleSearch
{
    public Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken)
    {
        IReadOnlyList<EntraPerson> found = [.. LocalOidcUsers.All
            .Where(user => user.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || user.UserName.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Take(IEntraPeopleSearch.MaxResults)
            .Select(user => new EntraPerson(user.ObjectId, user.Name, user.UserName, user.UserName))];
        return Task.FromResult(found);
    }
}
