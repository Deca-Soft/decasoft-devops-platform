using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <param name="ResourceId">As Azure returned it: untrusted text.</param>
/// <param name="PropertyPath">As Azure returned it: untrusted text; a property's value is never stored.</param>
public sealed record VerificationChangeDto(string ResourceId, PreviewChangeKind Kind, string? PropertyPath, PropertyChangeKind? PropertyChange);

/// <param name="ResourceId">As Azure returned it: untrusted text.</param>
public sealed record VerificationStackResourceDto(string ResourceId, StackResourceState State, string? ErrorCode);

/// <param name="Status">
/// As a reader should take it: queued or running past <paramref name="ExpiresAtUtc"/> reads as not finished, with its reason in
/// <paramref name="FailureCode"/>.
/// </param>
/// <param name="NotComparedCount">Resources outside the request Azure named but didn't compare; never listed.</param>
/// <param name="Changes">The differences and the resources Azure couldn't compare, deletes first; <paramref name="ChangesOmitted"/> more were not stored.</param>
/// <param name="StackFound">Null until a result was recorded.</param>
public sealed record RunVerificationDto(
    int RunVerificationId,
    int VersionNumber,
    int Attempt,
    VerificationStatus Status,
    DateTimeOffset QueuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int DifferenceCount,
    int NotComparableCount,
    int NotComparedCount,
    int ChangesOmitted,
    IReadOnlyList<VerificationChangeDto> Changes,
    bool? StackFound,
    string? StackProvisioningState,
    int AppliedCount,
    int FailedCount,
    int StackResourcesOmitted,
    IReadOnlyList<VerificationStackResourceDto> StackResources,
    string? TemplateHashCheck,
    string? FailureCode,
    string? AzureErrorCode);

/// <summary>A verification as stored; <see cref="ToDto"/> applies the expiry, which needs the time of the read.</summary>
internal sealed record RunVerificationRow(
    int RunVerificationId,
    int VersionNumber,
    int Attempt,
    VerificationStatus Status,
    DateTimeOffset QueuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    VerificationCounts Counts,
    List<VerificationChangeDto> Changes,
    VerificationStack Stack,
    List<VerificationStackResourceDto> StackResources,
    string? TemplateHashCheck,
    string? FailureCode,
    string? AzureErrorCode)
{
    public RunVerificationDto ToDto(DateTimeOffset nowUtc)
    {
        var status = RunVerification.Expiry.StatusAt(Status, ExpiresAtUtc, nowUtc);
        return new RunVerificationDto(
            RunVerificationId,
            VersionNumber,
            Attempt,
            status,
            QueuedAtUtc,
            ExpiresAtUtc,
            FinishedAtUtc,
            Counts.Differences,
            Counts.NotComparable,
            Counts.NotCompared,
            Counts.Omitted,
            Changes,
            Stack.Found,
            Stack.ProvisioningState,
            Stack.Applied,
            Stack.Failed,
            Stack.Omitted,
            StackResources,
            TemplateHashCheck,
            status == Status ? FailureCode : RunVerification.Expiry.NotFinishedReason(StartedAtUtc),
            AzureErrorCode);
    }
}

internal sealed record VerificationCounts(int Differences, int NotComparable, int NotCompared, int Omitted);

internal sealed record VerificationStack(bool? Found, string? ProvisioningState, int Applied, int Failed, int Omitted);

// Property access and constructors only: the repository translates these to SQL.
internal static class RunVerificationProjections
{
    public static readonly Expression<Func<RunVerification, RunVerificationRow>> Row = v =>
        new RunVerificationRow(
            v.Id,
            v.VersionNumber,
            v.Attempt,
            v.Status,
            v.QueuedAtUtc,
            v.ExpiresAtUtc,
            v.StartedAtUtc,
            v.FinishedAtUtc,
            new VerificationCounts(v.DifferenceCount, v.NotComparableCount, v.NotComparedCount, v.ChangesOmitted),
            v.Changes
                .OrderBy(c => c.Kind == PreviewChangeKind.Delete ? 0 : 1)
                .ThenBy(c => c.Id)
                .Take(RunVerification.MaxStoredChanges)
                .Select(c => new VerificationChangeDto(c.ResourceId, c.Kind, c.PropertyPath, c.PropertyChange))
                .ToList(),
            new VerificationStack(v.StackFound, v.StackProvisioningState, v.AppliedCount, v.FailedCount, v.StackResourcesOmitted),
            v.StackResources
                .OrderBy(r => r.State == StackResourceState.Failed ? 0 : 1)
                .ThenBy(r => r.Id)
                .Take(RunVerification.MaxStoredStackResources)
                .Select(r => new VerificationStackResourceDto(r.ResourceId, r.State, r.ErrorCode))
                .ToList(),
            v.TemplateHashCheck,
            v.FailureCode,
            v.AzureErrorCode);
}
