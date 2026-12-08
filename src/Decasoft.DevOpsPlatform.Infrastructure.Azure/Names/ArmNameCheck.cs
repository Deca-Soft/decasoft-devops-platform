using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using global::Azure;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.Resources;
using global::Azure.ResourceManager.Storage;
using global::Azure.ResourceManager.Storage.Models;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Names;

/// <summary>
/// The storage provider's name check (https://learn.microsoft.com/rest/api/storagerp/storage-accounts/check-name-availability),
/// as the host's read-only identity: the preview identity's role is assignable only to resource groups, and the check is a
/// subscription action (<c>Microsoft.Storage/checknameavailability/read</c>). A name Azure reports as existing is still free
/// for a request when the account is in the environment's own group, which the request's stack changes.
/// </summary>
internal sealed class ArmNameCheck(Lazy<ArmClient> arm) : IAzureNameCheck
{
    private const int Forbidden = 403;
    private const int NoAnswer = 0;

    public async Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (kind != GlobalNameKind.StorageAccount)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "No name check for this kind.");
        }

        ArmClient client;
        try
        {
            client = arm.Value;
        }
        catch (InvalidOperationException)
        {
            return NameCheckResult.NotChecked(NameCheckFailureCodes.IdentityUnavailable);
        }

        try
        {
            var subscription = client.GetSubscriptionResource(SubscriptionResource.CreateResourceIdentifier(scope.SubscriptionId.ToString()));
            var answer = await subscription.CheckStorageAccountNameAvailabilityAsync(new StorageAccountNameAvailabilityContent(name), cancellationToken).ConfigureAwait(false);
            return await ToResultAsync(answer.Value, () => InGroupAsync(client, scope, name, cancellationToken)).ConfigureAwait(false);
        }
        catch (RequestFailedException error)
        {
            return NameCheckResult.NotChecked(error.Status switch
            {
                NoAnswer => NameCheckFailureCodes.NoAnswer,
                Forbidden => NameCheckFailureCodes.PermissionMissing,
                _ => NameCheckFailureCodes.AzureRefused,
            });
        }
        catch (AuthenticationFailedException)
        {
            return NameCheckResult.NotChecked(NameCheckFailureCodes.IdentityUnavailable);
        }
    }

    internal static async Task<NameCheckResult> ToResultAsync(StorageAccountNameAvailabilityResult answer, Func<Task<bool>> inOwnGroup) =>
        answer.IsNameAvailable switch
        {
            true => NameCheckResult.Available,
            false when answer.Reason == StorageAccountNameUnavailableReason.AlreadyExists =>
                await inOwnGroup().ConfigureAwait(false) ? NameCheckResult.Available : NameCheckResult.InUse,
            false => NameCheckResult.NotChecked(NameCheckFailureCodes.NameNotAccepted),
            null => NameCheckResult.NotChecked(NameCheckFailureCodes.AzureRefused),
        };

    private static async Task<bool> InGroupAsync(ArmClient client, ResourceGroupScope scope, string name, CancellationToken cancellationToken)
    {
        var group = client.GetResourceGroupResource(ResourceGroupResource.CreateResourceIdentifier(scope.SubscriptionId.ToString(), scope.ResourceGroupName));
        var exists = await group.GetStorageAccounts().ExistsAsync(name, cancellationToken: cancellationToken).ConfigureAwait(false);
        return exists.Value;
    }
}
