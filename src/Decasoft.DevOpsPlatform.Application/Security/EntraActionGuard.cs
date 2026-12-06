using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <param name="ServicePrincipalId">The app's service principal in Entra ID; null only in Development, where the check is off.</param>
public sealed record EntraCheckSettings(Guid? ServicePrincipalId);

internal sealed partial class EntraActionGuard(
    IAuthorizer authorizer,
    ICurrentUser user,
    IEntraDirectory directory,
    UserSessions sessions,
    EntraCheckSettings settings,
    ILogger<EntraActionGuard> logger) : IActionGuard
{
    private enum Refusal
    {
        AccountMissing,
        AccountDisabled,
        RoleNotAssigned,
    }

    public async Task DemandAsync(AppAction action, CancellationToken cancellationToken)
    {
        if (!authorizer.IsAllowed(action))
        {
            throw RoleAuthorizer.Forbidden();
        }

        if (!AuthorizationTable.IsWrite(action) || settings.ServicePrincipalId is not { } servicePrincipalId)
        {
            return;
        }

        EntraAccount? account;
        try
        {
            account = await directory.FindAccountAsync(user.ObjectId, servicePrincipalId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // Fails closed for this action only: an outage refuses writes but signs nobody out.
            if (error is EntraDirectoryException directoryError)
            {
                LogUnverified(logger, action, user.UserId, directoryError.StatusCode);
            }
            else
            {
                LogUnverifiedWithError(logger, action, user.UserId, error.GetType().Name);
            }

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
            return;
        }

        LogRevoking(logger, action, user.UserId, reason);
        try
        {
            await sessions.RevokeAllAsync(user.UserId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // The refusal stands; the session still ends at its lifetime, and the next write is checked again.
            LogRevokeFailed(logger, user.UserId, error.GetType().Name);
        }

        throw new DomainException(AuthErrorCodes.AccountRevoked, DomainErrorKind.Forbidden, "Entra ID no longer allows this account the action; its sessions were ended.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Action} refused for user {UserId}: {Reason} in Entra ID; every session of the user is ended.")]
    private static partial void LogRevoking(ILogger logger, AppAction action, int userId, Refusal reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} refused for user {UserId}: Entra ID couldn't be asked (status {StatusCode}); nobody was signed out.")]
    private static partial void LogUnverified(ILogger logger, AppAction action, int userId, int? statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Action} refused for user {UserId}: Entra ID couldn't be asked ({ErrorType}); nobody was signed out.")]
    private static partial void LogUnverifiedWithError(ILogger logger, AppAction action, int userId, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sessions of user {UserId} could not be ended after Entra ID refused an action: {ErrorType}; they end at their lifetime, and every write is checked again.")]
    private static partial void LogRevokeFailed(ILogger logger, int userId, string errorType);
}
