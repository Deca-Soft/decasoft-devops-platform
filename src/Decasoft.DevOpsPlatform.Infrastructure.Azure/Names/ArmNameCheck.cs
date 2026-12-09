using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using global::Azure;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.AppService;
using global::Azure.ResourceManager.AppService.Models;
using global::Azure.ResourceManager.KeyVault;
using global::Azure.ResourceManager.KeyVault.Models;
using global::Azure.ResourceManager.Resources;
using global::Azure.ResourceManager.Sql;
using global::Azure.ResourceManager.Sql.Models;
using global::Azure.ResourceManager.Storage;
using global::Azure.ResourceManager.Storage.Models;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Names;

/// <summary>
/// Each provider's subscription-level name check, as the host's read-only identity: the preview identity's role is assignable
/// only to resource groups, and each check is a subscription action of its own (docs/22). Storage
/// (https://learn.microsoft.com/rest/api/storagerp/storage-accounts/check-name-availability), App Service
/// (https://learn.microsoft.com/rest/api/appservice/check-name-availability/check-name-availability), SQL logical servers
/// (https://learn.microsoft.com/rest/api/sql/servers/check-name-availability) and Key Vault
/// (https://learn.microsoft.com/rest/api/keyvault/keyvault/vaults/check-name-availability). A name Azure reports as existing
/// is still free for a request when the resource is in the environment's own group, which the request's stack changes.
/// </summary>
internal sealed class ArmNameCheck(Lazy<ArmClient> arm) : IAzureNameCheck
{
    private const int Forbidden = 403;
    private const int NoAnswer = 0;

    public async Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!Enum.IsDefined(kind))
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
            var group = client.GetResourceGroupResource(ResourceGroupResource.CreateResourceIdentifier(scope.SubscriptionId.ToString(), scope.ResourceGroupName));
            return kind switch
            {
                GlobalNameKind.WebApp => await ToResultAsync(
                    (await subscription.CheckAppServiceNameAvailabilityAsync(new AppServiceNameAvailabilityContent(name, CheckNameResourceType.MicrosoftWebSites), cancellationToken).ConfigureAwait(false)).Value,
                    async () => (await group.GetWebSites().ExistsAsync(name, cancellationToken).ConfigureAwait(false)).Value).ConfigureAwait(false),
                GlobalNameKind.SqlServer => await ToResultAsync(
                    (await subscription.CheckSqlServerNameAvailabilityAsync(new SqlNameAvailabilityContent(name), cancellationToken).ConfigureAwait(false)).Value,
                    async () => (await group.GetSqlServers().ExistsAsync(name, cancellationToken: cancellationToken).ConfigureAwait(false)).Value).ConfigureAwait(false),
                GlobalNameKind.KeyVault => await ToResultAsync(
                    (await subscription.CheckKeyVaultNameAvailabilityAsync(new KeyVaultNameAvailabilityContent(name), cancellationToken).ConfigureAwait(false)).Value,
                    async () => (await group.GetKeyVaults().ExistsAsync(name, cancellationToken).ConfigureAwait(false)).Value).ConfigureAwait(false),
                _ => await ToResultAsync(
                    (await subscription.CheckStorageAccountNameAvailabilityAsync(new StorageAccountNameAvailabilityContent(name), cancellationToken).ConfigureAwait(false)).Value,
                    async () => (await group.GetStorageAccounts().ExistsAsync(name, cancellationToken: cancellationToken).ConfigureAwait(false)).Value).ConfigureAwait(false),
            };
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

    internal static Task<NameCheckResult> ToResultAsync(StorageAccountNameAvailabilityResult answer, Func<Task<bool>> inOwnGroup) =>
        ToResultAsync(answer.IsNameAvailable, answer.Reason == StorageAccountNameUnavailableReason.AlreadyExists, inOwnGroup);

    internal static Task<NameCheckResult> ToResultAsync(AppServiceNameAvailabilityResult answer, Func<Task<bool>> inOwnGroup) =>
        ToResultAsync(answer.IsNameAvailable, answer.Reason == AppServiceNameUnavailableReason.AlreadyExists, inOwnGroup);

    internal static Task<NameCheckResult> ToResultAsync(SqlNameAvailabilityResponse answer, Func<Task<bool>> inOwnGroup) =>
        ToResultAsync(answer.IsAvailable, answer.Reason == SqlNameUnavailableReason.AlreadyExists, inOwnGroup);

    internal static Task<NameCheckResult> ToResultAsync(KeyVaultNameAvailabilityResult answer, Func<Task<bool>> inOwnGroup) =>
        ToResultAsync(answer.NameAvailable, answer.Reason == KeyVaultNameUnavailableReason.AlreadyExists, inOwnGroup);

    private static async Task<NameCheckResult> ToResultAsync(bool? available, bool alreadyExists, Func<Task<bool>> inOwnGroup) =>
        available switch
        {
            true => NameCheckResult.Available,
            false when alreadyExists => await inOwnGroup().ConfigureAwait(false) ? NameCheckResult.Available : NameCheckResult.InUse,
            false => NameCheckResult.NotChecked(NameCheckFailureCodes.NameNotAccepted),
            null => NameCheckResult.NotChecked(NameCheckFailureCodes.AzureRefused),
        };
}
