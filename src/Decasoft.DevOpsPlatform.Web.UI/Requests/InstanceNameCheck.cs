using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// The new request form's early check of a name unique across Azure, when its field loses focus (DOP-213). Create asks Azure
/// again before it writes anything; this answer only tells the person early.
/// </summary>
public sealed class InstanceNameCheck(IOperationRunner runner, ILogger logger)
{
    /// <param name="values">The form's values; null while the name can't change, which needs no check.</param>
    /// <param name="shown">What the form shows when the answer comes: the answer is dropped once the values or the environment changed.</param>
    /// <returns>The message that replaces the page when the session ended; null otherwise.</returns>
    public async Task<UserMessage?> CheckAsync(
        RequestFieldValues? values, int? environmentId, string? blueprintKey, Func<(RequestFieldValues? Values, int? EnvironmentId)> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (values is not { InstanceField: { } instance, InstanceNameIsWellFormed: true } || environmentId is null || blueprintKey is null)
        {
            return null;
        }

        var name = values.InstanceName!;
        NameCheckResult result;
        try
        {
            result = await runner.RunAsync<RequestNameChecks, NameCheckResult>((s, ct) => s.CheckAsync(environmentId.Value, blueprintKey, name, ct), CancellationToken.None);
        }
        catch (DomainException exception) when (exception.Code is AuthErrorCodes.SessionEnded or AuthErrorCodes.AccountRevoked)
        {
            RequestsLog.Refused(logger, exception.Code);
            return DomainErrorTranslator.Translate(exception);
        }
        catch (DomainException exception)
        {
            RequestsLog.Refused(logger, exception.Code);
            result = NameCheckResult.NotChecked(exception.Code);
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(logger, exception.GetType().Name);
            result = NameCheckResult.NotChecked(NameCheckFailureCodes.NoAnswer);
        }

        if (shown() is var now && ReferenceEquals(now.Values, values) && now.EnvironmentId == environmentId && values.InstanceName == name)
        {
            switch (result.Outcome)
            {
                case NameCheckOutcome.InUse:
                    values.Refuse(instance.Name, DomainErrorTranslator.Describe(ChangeRequestErrorCodes.NameInUse)!);
                    break;
                case NameCheckOutcome.NotChecked:
                    values.SetNote(instance.Name, NameCheckText.Note(result.FailureCode));
                    break;
                default:
                    values.Accept(instance.Name);
                    break;
            }
        }

        return null;
    }

    /// <returns>What the form says about a refused Create; null when Azure has the name in use, which is said under the name field.</returns>
    public static string? Refusal(RequestFieldValues values, DomainException exception)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.Code == ChangeRequestErrorCodes.NameInUse && values.InstanceField is { } instance)
        {
            values.Refuse(instance.Name, DomainErrorTranslator.Describe(exception.Code)!);
            return null;
        }

        return DomainErrorTranslator.Describe(exception.Code) ?? DomainErrorTranslator.Translate(exception)?.Text ?? "The request couldn't be saved. Try again in a moment.";
    }
}

/// <summary>Why a name couldn't be checked: only a timeout or an Azure that didn't answer is worth trying again.</summary>
public static class NameCheckText
{
    public const string NotCheckedYet = "This name couldn't be checked in Azure yet. Create checks it again.";
    public const string NotAccepted = "Azure doesn't accept this name for this kind of resource";

    private const string PermissionMissing = "the platform's Azure account lacks the permission to check names in this subscription. An Admin must grant it.";
    private const string IdentityUnavailable = "the platform couldn't sign in to Azure. An Admin must fix its Azure account.";
    private const string AzureRefused = "Azure refused the check.";
    private const string NotCreated = "The name couldn't be checked, so the request wasn't created: ";

    public static IReadOnlyDictionary<string, string> Refusals { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [NameCheckFailureCodes.PermissionMissing] = NotCreated + PermissionMissing,
        [NameCheckFailureCodes.IdentityUnavailable] = NotCreated + IdentityUnavailable,
        [NameCheckFailureCodes.AzureRefused] = NotCreated + AzureRefused,
        [NameCheckFailureCodes.NameNotAccepted] = NotAccepted + ", so the request wasn't created. Choose a different one.",
    };

    public static string Note(string? failureCode) => failureCode switch
    {
        NameCheckFailureCodes.PermissionMissing => "This name couldn't be checked: " + PermissionMissing,
        NameCheckFailureCodes.IdentityUnavailable => "This name couldn't be checked: " + IdentityUnavailable,
        NameCheckFailureCodes.AzureRefused => "This name couldn't be checked: " + AzureRefused,
        NameCheckFailureCodes.NameNotAccepted => NotAccepted + ". Choose a different one.",
        _ => NotCheckedYet,
    };
}
