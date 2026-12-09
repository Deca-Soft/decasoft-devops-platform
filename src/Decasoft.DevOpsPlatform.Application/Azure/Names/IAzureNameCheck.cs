using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.Application.Azure.Names;

/// <summary>
/// Asks the resource provider whether a name unique across Azure is free, before a request is written. Only reads: it never
/// changes Azure.
/// </summary>
public interface IAzureNameCheck
{
    /// <returns>
    /// Available also when the name is held by a resource of that kind in <paramref name="scope"/>'s own group, which a request
    /// on the same stack changes; never an exception for an Azure that refused or didn't answer.
    /// </returns>
    Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken);
}

public enum NameCheckOutcome
{
    Available = 1,
    InUse = 2,
    NotChecked = 3,
}

/// <param name="FailureCode">One of <see cref="NameCheckFailureCodes"/> when the outcome is <see cref="NameCheckOutcome.NotChecked"/>.</param>
public sealed record NameCheckResult(NameCheckOutcome Outcome, string? FailureCode = null)
{
    public static NameCheckResult Available { get; } = new(NameCheckOutcome.Available);

    public static NameCheckResult InUse { get; } = new(NameCheckOutcome.InUse);

    public static NameCheckResult NotChecked(string failureCode) => new(NameCheckOutcome.NotChecked, failureCode);
}

public static class NameCheckFailureCodes
{
    public const string NoAnswer = "names.no_answer";
    public const string TimedOut = "names.timed_out";
    public const string PermissionMissing = "names.permission_missing";
    public const string AzureRefused = "names.azure_refused";
    public const string NameNotAccepted = "names.name_not_accepted";
    public const string IdentityUnavailable = "names.identity_unavailable";
}
