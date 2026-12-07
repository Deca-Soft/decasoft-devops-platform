using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using global::Azure.Core;
using global::Azure.Identity;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

/// <summary>How the preview job signs in to Azure: its own identity, never the inventory's (docs/16 V5).</summary>
public enum PreviewCredentialKind
{
    /// <summary>Not configured: every preview fails with <c>previews.identity_unavailable</c>. Allowed only in Development.</summary>
    None,

    /// <summary>
    /// Local tests: the <c>devopsapp-preview-test</c> service principal, its certificate in <c>CurrentUser\My</c> with a private
    /// key that can't be exported (Windows).
    /// </summary>
    CertificateFromUserStore,

    /// <summary>In Azure: a user-assigned managed identity, chosen by client ID.</summary>
    ManagedIdentity,
}

public sealed class PreviewIdentityOptions
{
    public const string SectionName = "Azure:Preview";

    public const string ServiceKey = "preview";

    public PreviewCredentialKind Credential { get; set; } = PreviewCredentialKind.None;

    /// <summary>Required for <see cref="PreviewCredentialKind.CertificateFromUserStore"/>; a managed identity doesn't use it.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Client ID of the preview service principal or managed identity; never the one <c>Azure:ClientId</c> names.</summary>
    public Guid ClientId { get; set; }

    /// <summary>Thumbprint of the certificate in <c>CurrentUser\My</c>. Not a secret: the private key never leaves the store.</summary>
    public string? CertificateThumbprint { get; set; }
}

/// <summary>Fails the host at start when the preview identity is incomplete, or is the inventory's identity.</summary>
internal sealed class PreviewIdentityOptionsValidator(IOptions<AzureAdapterOptions> adapter) : IValidateOptions<PreviewIdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, PreviewIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Credential == PreviewCredentialKind.None)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (!Enum.IsDefined(options.Credential))
        {
            failures.Add("Azure:Preview:Credential must be None, CertificateFromUserStore or ManagedIdentity.");
        }

        if (options.ClientId == Guid.Empty)
        {
            failures.Add("Azure:Preview:ClientId is required.");
        }
        else if (adapter.Value.ClientId == options.ClientId)
        {
            // Whatever Azure:Credential says today: a client ID set there names the inventory's identity.
            failures.Add("Azure:Preview:ClientId names the inventory's identity (Azure:ClientId); previews run under their own identity.");
        }

        if (options.Credential == PreviewCredentialKind.CertificateFromUserStore)
        {
            if (options.TenantId == Guid.Empty)
            {
                failures.Add("Azure:Preview:TenantId is required for CertificateFromUserStore.");
            }

            if (string.IsNullOrWhiteSpace(options.CertificateThumbprint))
            {
                failures.Add("Azure:Preview:CertificateThumbprint is required for CertificateFromUserStore.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

internal static class PreviewCredentialFactory
{
    public static TokenCredential Create(PreviewIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Credential switch
        {
            PreviewCredentialKind.CertificateFromUserStore => FromUserStore(options),
            PreviewCredentialKind.ManagedIdentity => new ManagedIdentityCredential(
                ManagedIdentityId.FromUserAssignedClientId(options.ClientId.ToString())),
            _ => new UnavailableCredential("The preview identity is not configured (Azure:Preview:Credential)."),
        };
    }

    // A missing certificate fails each preview as identity_unavailable instead of failing the job's pass.
    private static TokenCredential FromUserStore(PreviewIdentityOptions options)
    {
        X509Certificate2? certificate;
        try
        {
            certificate = AzureCredentialFactory.FindInUserStore(options.CertificateThumbprint!);
        }
        catch (CryptographicException)
        {
            certificate = null;
        }

        return certificate is null
            ? new UnavailableCredential("The preview identity's certificate is not in CurrentUser\\My.")
            : new ClientCertificateCredential(options.TenantId.ToString(), options.ClientId.ToString(), certificate);
    }

    /// <summary>Fails each token request the way an unavailable credential does, so a preview records the identity as unavailable.</summary>
    private sealed class UnavailableCredential(string reason) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException(reason);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException(reason);
    }
}
