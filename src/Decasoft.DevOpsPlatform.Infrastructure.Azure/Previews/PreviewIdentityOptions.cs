using global::Azure.Core;
using global::Azure.Identity;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

/// <summary>How the preview job signs in to Azure: its own identity, never the inventory's (docs/16 V5).</summary>
public enum PreviewCredentialKind
{
    /// <summary>Not configured: every preview fails with <c>previews.identity_unavailable</c>. The safe default.</summary>
    None,

    /// <summary>Local tests: the <c>devopsapp-preview-test</c> service principal with a certificate file.</summary>
    CertificateFile,

    /// <summary>In Azure: a user-assigned managed identity, chosen by client ID.</summary>
    ManagedIdentity,
}

/// <summary>Bound from <c>Azure:Preview</c> and validated at start.</summary>
public sealed class PreviewIdentityOptions
{
    public const string SectionName = "Azure:Preview";

    /// <summary>The key of the preview identity's credential and ARM client among the keyed services.</summary>
    public const string ServiceKey = "preview";

    public PreviewCredentialKind Credential { get; set; } = PreviewCredentialKind.None;

    public Guid TenantId { get; set; }

    /// <summary>Client ID of the preview service principal or managed identity; never the one <c>Azure:ClientId</c> names.</summary>
    public Guid ClientId { get; set; }

    /// <summary>
    /// Absolute path of a PEM or PFX file without a password, holding the certificate and its private key. The file is read
    /// by Azure.Identity at the first token request; the path is never logged.
    /// </summary>
    public string? CertificatePath { get; set; }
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
            failures.Add("Azure:Preview:Credential must be None, CertificateFile or ManagedIdentity.");
        }

        if (options.TenantId == Guid.Empty)
        {
            failures.Add("Azure:Preview:TenantId is required.");
        }

        if (options.ClientId == Guid.Empty)
        {
            failures.Add("Azure:Preview:ClientId is required.");
        }
        else if (adapter.Value is { Credential: AzureCredentialKind.ManagedIdentity or AzureCredentialKind.CertificateFromUserStore } inventory
            && inventory.ClientId == options.ClientId)
        {
            failures.Add("Azure:Preview:ClientId names the inventory's identity (Azure:ClientId); previews run under their own identity.");
        }

        // The messages never repeat the path: it names a file that holds a private key.
        if (options.Credential == PreviewCredentialKind.CertificateFile)
        {
            if (string.IsNullOrWhiteSpace(options.CertificatePath) || !Path.IsPathFullyQualified(options.CertificatePath))
            {
                failures.Add("Azure:Preview:CertificatePath must be an absolute path for CertificateFile.");
            }
            else if (!File.Exists(options.CertificatePath))
            {
                failures.Add("Azure:Preview:CertificatePath names no file this process can see.");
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
            PreviewCredentialKind.CertificateFile => new ClientCertificateCredential(
                options.TenantId.ToString(), options.ClientId.ToString(), options.CertificatePath!),
            PreviewCredentialKind.ManagedIdentity => new ManagedIdentityCredential(
                ManagedIdentityId.FromUserAssignedClientId(options.ClientId.ToString())),
            _ => new NotConfiguredCredential(),
        };
    }

    /// <summary>Fails each token request the way an unavailable credential does, so a preview records the identity as unavailable.</summary>
    private sealed class NotConfiguredCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException("The preview identity is not configured (Azure:Preview:Credential).");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            throw new CredentialUnavailableException("The preview identity is not configured (Azure:Preview:Credential).");
    }
}
