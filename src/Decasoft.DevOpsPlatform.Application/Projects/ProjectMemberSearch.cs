using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Application.Projects;

/// <param name="Email">The person's mail, or their user principal name when they have none.</param>
public sealed record PersonDto(Guid ObjectId, string? DisplayName, string? Email);

/// <summary>
/// An Admin looks people up in Entra ID to add one as a member. A read (<see cref="AppAction.SearchPeople"/>): the token's roles
/// decide and the Entra check does not run; adding the person picked stays a write.
/// </summary>
public sealed class ProjectMemberSearch(IEntraPeopleSearch directory, IAuthorizer authorizer)
{
    public const int MinTermLength = 3;
    public const int MaxTermLength = 100;

    /// <returns>Nobody, without asking Entra ID, for a term shorter than <see cref="MinTermLength"/> or longer than <see cref="MaxTermLength"/>.</returns>
    /// <exception cref="EntraDirectoryException">Entra ID didn't answer, or its answer can't be trusted.</exception>
    public async Task<IReadOnlyList<PersonDto>> SearchPeopleAsync(string term, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.SearchPeople);
        var trimmed = term?.Trim() ?? string.Empty;
        if (trimmed.Length is < MinTermLength or > MaxTermLength)
        {
            return [];
        }

        var people = await directory.SearchAsync(trimmed, cancellationToken).ConfigureAwait(false);
        return [.. people.Take(IEntraPeopleSearch.MaxResults).Select(p => new PersonDto(p.ObjectId, p.DisplayName, p.Mail ?? p.UserPrincipalName))];
    }
}
