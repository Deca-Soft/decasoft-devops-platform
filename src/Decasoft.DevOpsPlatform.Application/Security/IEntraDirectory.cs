namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>Read-only questions to Microsoft Entra ID about one signed-in person, asked right before a write action.</summary>
public interface IEntraDirectory
{
    /// <returns>Null when the directory has no account with <paramref name="objectId"/>.</returns>
    /// <exception cref="EntraDirectoryException">The directory didn't answer, or answered with an error.</exception>
    Task<EntraAccount?> FindAccountAsync(Guid objectId, Guid servicePrincipalId, CancellationToken cancellationToken);
}

/// <param name="AssignedRoles">The values of the enabled app roles assigned to the account itself on the service principal.</param>
public sealed record EntraAccount(bool AccountEnabled, IReadOnlyList<string> AssignedRoles);

/// <summary>Carries the HTTP status only: a directory error body can name the account.</summary>
public sealed class EntraDirectoryException : Exception
{
    public EntraDirectoryException()
    {
    }

    public EntraDirectoryException(string message)
        : base(message)
    {
    }

    public EntraDirectoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public EntraDirectoryException(int? statusCode, Exception? innerException = null)
        : base(statusCode is { } code ? $"Microsoft Graph answered {code}." : "Microsoft Graph did not answer.", innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>Null when no answer came (network failure, timeout, token not issued).</summary>
    public int? StatusCode { get; }
}
