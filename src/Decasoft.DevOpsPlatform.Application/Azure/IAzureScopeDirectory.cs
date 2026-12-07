namespace Decasoft.DevOpsPlatform.Application.Azure;

/// <summary>
/// The subscriptions and resource groups the platform's read-only identity can see, for an Admin mapping an environment.
/// Implemented in Infrastructure.Azure over Resource Graph.
/// </summary>
public interface IAzureScopeDirectory
{
    public const int MaxSubscriptions = 100;
    public const int MaxResourceGroups = 1000;

    /// <returns>
    /// At most <see cref="MaxSubscriptions"/> subscriptions and <see cref="MaxResourceGroups"/> groups, each ordered by name, then
    /// ID. Reader on a group alone shows the group but not its subscription, so groups can come without their subscription.
    /// </returns>
    /// <exception cref="AzureScopeDirectoryException">Azure didn't answer, or its answer can't be fully read.</exception>
    Task<AzureScopeList> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Names come from Azure: untrusted text, shown as plain text only.</summary>
public sealed record AzureSubscription(Guid SubscriptionId, string Name);

/// <summary>Names come from Azure: untrusted text, shown as plain text only.</summary>
public sealed record AzureResourceGroup(Guid SubscriptionId, string Name);

/// <param name="MoreThanListed">Either list reached its cap, or Azure had more than the reads looked at.</param>
public sealed record AzureScopeList(IReadOnlyList<AzureSubscription> Subscriptions, IReadOnlyList<AzureResourceGroup> ResourceGroups, bool MoreThanListed);

public enum AzureScopeFailure
{
    NoAnswer,
    ErrorStatus,
    Truncated,
    UnreadableAnswer,
}

/// <summary>Carries the kind and the HTTP status only: an Azure error message can name resources.</summary>
public sealed class AzureScopeDirectoryException : Exception
{
    public AzureScopeDirectoryException()
    {
    }

    public AzureScopeDirectoryException(string message)
        : base(message)
    {
    }

    public AzureScopeDirectoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public AzureScopeDirectoryException(AzureScopeFailure failure, int? statusCode = null, Exception? innerException = null)
        : base(statusCode is { } code ? $"Resource Graph read failed: {failure} ({code})." : $"Resource Graph read failed: {failure}.", innerException)
    {
        Failure = failure;
        StatusCode = statusCode;
    }

    public AzureScopeFailure Failure { get; }

    /// <summary>Set for <see cref="AzureScopeFailure.ErrorStatus"/> only.</summary>
    public int? StatusCode { get; }
}
