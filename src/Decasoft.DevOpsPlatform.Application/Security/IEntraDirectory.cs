namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>Read-only questions to Microsoft Entra ID about one signed-in person, asked right before a write action.</summary>
public interface IEntraDirectory
{
    /// <returns>Null when the directory that holds <paramref name="application"/> has no account with <paramref name="objectId"/>.</returns>
    /// <exception cref="EntraDirectoryException">The directory didn't answer, or its answer can't be trusted.</exception>
    Task<EntraAccount?> FindAccountAsync(Guid objectId, EntraApplication application, CancellationToken cancellationToken);
}

/// <param name="AppId">The app registration's client ID: a service principal of that app proves the directory is the sign-in tenant.</param>
public sealed record EntraApplication(Guid ServicePrincipalId, Guid AppId);

/// <param name="AssignedRoles">The values of the enabled app roles assigned to the account itself on the service principal.</param>
public sealed record EntraAccount(bool AccountEnabled, IReadOnlyList<string> AssignedRoles);

public enum EntraDirectoryFailure
{
    NoAnswer,
    ErrorStatus,
    UnreadableAnswer,
    OtherApplication,
    TooManyAssignments,
}

/// <summary>Carries the kind and the HTTP status only: a directory error body can name the account.</summary>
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

    public EntraDirectoryException(EntraDirectoryFailure failure, int? statusCode = null, Exception? innerException = null)
        : base(statusCode is { } code ? $"Microsoft Graph check failed: {failure} ({code})." : $"Microsoft Graph check failed: {failure}.", innerException)
    {
        Failure = failure;
        StatusCode = statusCode;
    }

    public EntraDirectoryFailure Failure { get; }

    /// <summary>Set for <see cref="EntraDirectoryFailure.ErrorStatus"/> only.</summary>
    public int? StatusCode { get; }
}
