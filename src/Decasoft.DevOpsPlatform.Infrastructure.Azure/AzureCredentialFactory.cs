using System.Security.Cryptography.X509Certificates;
using global::Azure.Core;
using global::Azure.Identity;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>
/// Builds the one credential a host uses. A specific credential per environment instead of
/// <c>DefaultAzureCredential</c>, as Learn recommends for production
/// (https://learn.microsoft.com/dotnet/azure/sdk/authentication/best-practices).
/// </summary>
internal static class AzureCredentialFactory
{
    public static TokenCredential Create(AzureAdapterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var tenantId = options.TenantId.ToString();

        return options.Credential switch
        {
            AzureCredentialKind.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = tenantId }),
            AzureCredentialKind.ManagedIdentity => new ManagedIdentityCredential(
                ManagedIdentityId.FromUserAssignedClientId(options.ClientId.ToString())),
            AzureCredentialKind.CertificateFromUserStore => new ClientCertificateCredential(
                tenantId, options.ClientId.ToString(), LoadFromUserStore(options.CertificateThumbprint!)),
            _ => throw new InvalidOperationException("Azure credential is not configured (Azure:Credential)."),
        };
    }

    private static X509Certificate2 LoadFromUserStore(string thumbprint) =>
        FindInUserStore(thumbprint) ?? throw new InvalidOperationException("The test certificate was not found in CurrentUser\\My.");

    /// <returns>The one certificate with this thumbprint in <c>CurrentUser\My</c>; null when there is none or several.</returns>
    internal static X509Certificate2? FindInUserStore(string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        return found.Count == 1 ? found[0] : null;
    }
}
