using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Whether a new request's instance name is free in Azure, for blueprints whose instance names a resource unique across Azure
/// (DOP-213): the form asks when the name field loses focus, and Create asks again before it writes anything.
/// </summary>
public sealed partial class RequestNameChecks(
    IProjectEnvironmentRepository environments,
    IAzureNameCheck azure,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility,
    TimeProvider time,
    ILogger<RequestNameChecks> logger)
{
    /// <summary>One answer from Azure is a few hundred milliseconds; past this the person is told it couldn't be checked.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    /// <returns>Available for a blueprint with no name to check; not found reads as available, which Create then refuses.</returns>
    public async Task<NameCheckResult> CheckAsync(int environmentId, string blueprintKey, string instanceName, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        ArgumentException.ThrowIfNullOrEmpty(instanceName);
        return await CheckInScopeAsync(environmentId, blueprintKey, instanceName, visibility.ResolveRequests(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>For Create, which has already demanded its action and resolved its scope from the verified roles.</summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NameInUse"/>; <see cref="ChangeRequestErrorCodes.NameNotChecked"/> when Azure didn't answer in time, or
    /// the <see cref="NameCheckFailureCodes"/> code of any other reason it couldn't say: a request is never created on a name nobody checked.
    /// </exception>
    internal async Task DemandFreeAsync(int environmentId, string blueprintKey, string instanceName, RequestScope scope, CancellationToken cancellationToken)
    {
        var result = await CheckInScopeAsync(environmentId, blueprintKey, instanceName, scope, cancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case NameCheckOutcome.InUse:
                throw new DomainException(ChangeRequestErrorCodes.NameInUse, DomainErrorKind.Conflict, "The name is already in use in Azure.");
            case NameCheckOutcome.NotChecked:
                throw new DomainException(
                    result.FailureCode is null or NameCheckFailureCodes.NoAnswer or NameCheckFailureCodes.TimedOut ? ChangeRequestErrorCodes.NameNotChecked : result.FailureCode,
                    DomainErrorKind.Conflict,
                    "The name couldn't be checked in Azure.");
        }
    }

    private async Task<NameCheckResult> CheckInScopeAsync(int environmentId, string blueprintKey, string instanceName, RequestScope scope, CancellationToken cancellationToken)
    {
        var kind = BlueprintRegistry.All.FirstOrDefault(blueprint => string.Equals(blueprint.Key, blueprintKey, StringComparison.Ordinal))?.GlobalInstanceName;
        if (kind is null)
        {
            return NameCheckResult.Available;
        }

        var found = await environments.ListAmongAsync(
            [environmentId], scope, e => new EnvironmentGroup(e.SubscriptionId, e.ResourceGroup), cancellationToken).ConfigureAwait(false);
        if (found is not [var environment])
        {
            return NameCheckResult.Available;
        }

        using var deadline = new CancellationTokenSource(Deadline, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        NameCheckResult result;
        try
        {
            result = await azure.CheckAsync(kind.Value, ResourceGroupScope.Create(environment.SubscriptionId, environment.ResourceGroup), instanceName, linked.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            result = NameCheckResult.NotChecked(NameCheckFailureCodes.TimedOut);
        }

        if (result.Outcome == NameCheckOutcome.NotChecked)
        {
            LogNotChecked(logger, result.FailureCode ?? string.Empty);
        }

        return result;
    }

    private sealed record EnvironmentGroup(Guid SubscriptionId, string ResourceGroup);

    [LoggerMessage(EventId = 1, EventName = "RequestNameNotChecked", Level = LogLevel.Warning, Message = "The instance name couldn't be checked in Azure ({FailureCode}).")]
    private static partial void LogNotChecked(ILogger logger, string failureCode);
}
