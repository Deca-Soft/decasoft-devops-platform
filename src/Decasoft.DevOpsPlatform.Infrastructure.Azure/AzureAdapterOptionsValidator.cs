using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>Fails the host at start when the Azure section is incomplete, instead of on the first call.</summary>
internal sealed class AzureAdapterOptionsValidator : IValidateOptions<AzureAdapterOptions>
{
    public ValidateOptionsResult Validate(string? name, AzureAdapterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.ChangeFeedDeliveryPrincipalId == Guid.Empty)
        {
            failures.Add("Azure:ChangeFeedDeliveryPrincipalId must be the object ID of Event Grid's delivery identity, or unset.");
        }
        else if (options.ChangeFeedDeliveryPrincipalId is not null && AzureAdapterOptions.StorageAccountOf(options.ChangeQueueUri) is null)
        {
            failures.Add("Azure:ChangeFeedDeliveryPrincipalId needs Azure:ChangeQueueUri on a storage account queue host ({account}.queue...).");
        }

        if (options.Credential == AzureCredentialKind.None)
        {
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }

        if (options.TenantId == Guid.Empty)
        {
            failures.Add("Azure:TenantId is required.");
        }

        if (options.Credential is AzureCredentialKind.ManagedIdentity or AzureCredentialKind.CertificateFromUserStore
            && options.ClientId == Guid.Empty)
        {
            failures.Add("Azure:ClientId is required for this credential.");
        }

        if (options.Credential == AzureCredentialKind.CertificateFromUserStore
            && string.IsNullOrWhiteSpace(options.CertificateThumbprint))
        {
            failures.Add("Azure:CertificateThumbprint is required for CertificateFromUserStore.");
        }

        if (options.ChangeQueueUri is { Scheme: not "https" } || options.ChangePoisonQueueUri is { Scheme: not "https" })
        {
            failures.Add("Queue URIs must use https.");
        }

        if ((options.ChangeQueueUri is null) != (options.ChangePoisonQueueUri is null))
        {
            failures.Add("Azure:ChangeQueueUri and Azure:ChangePoisonQueueUri go together.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
