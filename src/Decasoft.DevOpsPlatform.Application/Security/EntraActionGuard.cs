using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <param name="Application">Null only in Development, where the check is off.</param>
public sealed record EntraCheckSettings(EntraApplication? Application);

internal sealed partial class EntraActionGuard(
    IAuthorizer authorizer,
    ICurrentUser user,
    IEntraDirectory directory,
    UserSessions sessions,
    EntraCheckSettings settings,
    StepUpCheck stepUps,
    ILogger<EntraActionGuard> logger) : IActionGuard
{
    private enum Refusal
    {
        AccountMissing,
        AccountDisabled,
        RoleNotAssigned,
    }

    public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken) =>
        DemandCheckedAsync(action, stepUp: null, cancellationToken);

    public Task<IReadOnlyList<string>> DemandAsync(AppAction action, StepUpSubject stepUp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stepUp);
        return DemandCheckedAsync(action, stepUp, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> DemandCheckedAsync(AppAction action, StepUpSubject? stepUp, CancellationToken cancellationToken)
    {
        if (!authorizer.IsAllowed(action))
        {
            throw RoleAuthorizer.Forbidden();
        }

        // Before Entra ID is asked: the person is sent to verify, and the action asks Entra ID once they are back.
        if (stepUp is not null)
        {
            stepUps.Demand(action, stepUp);
        }

        if (!AuthorizationTable.IsWrite(action) || settings.Application is not { } application)
        {
            return user.Roles;
        }

        EntraAccount? account;
        try
        {
            account = await directory.FindAccountAsync(user.ObjectId, application, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogUnverified(error, action);
            throw new DomainException(AuthErrorCodes.AccountUnverified, DomainErrorKind.Conflict, "The account couldn't be checked in Entra ID; nothing was done. Try again.");
        }

        Refusal? refusal = account switch
        {
            null => Refusal.AccountMissing,
            { AccountEnabled: false } => Refusal.AccountDisabled,
            _ when !account.AssignedRoles.Any(AuthorizationTable.Rows[action].Contains) => Refusal.RoleNotAssigned,
            _ => null,
        };
        if (refusal is not { } reason)
        {
            // Both must hold a role: one Entra ID assigned since sign-in isn't in the token the action was allowed on.
            return [.. user.Roles.Where(account!.AssignedRoles.Contains)];
        }

        try
        {
            await sessions.RevokeAllAsync(user.UserId, SessionEndReason.EntraRefused, cancellationToken).ConfigureAwait(false);
            LogRevoked(logger, action, user.UserId, reason);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogRevokeFailed(logger, action, user.UserId, reason, error.GetType().Name);
        }

        throw new DomainException(AuthErrorCodes.AccountRevoked, DomainErrorKind.Forbidden, "Entra ID no longer allows this account the action; its sessions are being ended.");
    }

    private void LogUnverified(Exception error, AppAction action)
    {
        if (error is not EntraDirectoryException directoryError)
        {
            LogUnverifiedFailure(logger, action, user.UserId, "Unexpected", statusCode: null, error.GetType().Name);
        }
        else if (directoryError.Failure is EntraDirectoryFailure.OtherApplication or EntraDirectoryFailure.TooManyAssignments)
        {
            LogUnverifiedNeedsOperator(logger, action, user.UserId, directoryError.Failure.ToString());
        }
        else
        {
            LogUnverifiedFailure(logger, action, user.UserId, directoryError.Failure.ToString(), directoryError.StatusCode, directoryError.InnerException?.GetType().Name ?? "none");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Action} refused for user {UserId}: {Reason} in Entra ID; every session of the user was ended.")]
    private static partial void LogRevoked(ILogger logger, AppAction action, int userId, Refusal reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} refused for user {UserId}: {Reason} in Entra ID, but the sessions could not be ended: {ErrorType}; they end at their lifetime, and every write is checked again.")]
    private static partial void LogRevokeFailed(ILogger logger, AppAction action, int userId, Refusal reason, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} refused for user {UserId}: Entra ID couldn't be asked ({Failure}, status {StatusCode}, {ErrorType}); nobody was signed out.")]
    private static partial void LogUnverifiedFailure(ILogger logger, AppAction action, int userId, string failure, int? statusCode, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Action} refused for user {UserId}: Entra ID's answer can't be trusted ({Failure}); every write is refused until EntraCheck:ServicePrincipalId, AzureAd:ClientId and the Azure credential's tenant agree, or the assignments fit the page cap.")]
    private static partial void LogUnverifiedNeedsOperator(ILogger logger, AppAction action, int userId, string failure);
}
