namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>Read-only search of the people in Microsoft Entra ID by name or email, for an Admin picking a project member.</summary>
public interface IEntraPeopleSearch
{
    public const int MaxResults = 10;

    /// <returns>At most <see cref="MaxResults"/> people.</returns>
    /// <exception cref="EntraDirectoryException">The directory didn't answer, or its answer can't be trusted.</exception>
    Task<IReadOnlyList<EntraPerson>> SearchAsync(string term, CancellationToken cancellationToken);
}

/// <summary>Text from the directory: untrusted, shown as plain text only.</summary>
public sealed record EntraPerson(Guid ObjectId, string? DisplayName, string? Mail, string? UserPrincipalName);
