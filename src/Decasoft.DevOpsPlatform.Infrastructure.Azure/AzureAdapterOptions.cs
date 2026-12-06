namespace Decasoft.DevOpsPlatform.Infrastructure.Azure;

/// <summary>How a host signs in to Azure. Each host gets its own identity and role (docs/18 §2).</summary>
public enum AzureCredentialKind
{
    /// <summary>Not configured: any Azure call fails at start. The safe default.</summary>
    None,

    /// <summary>Local development only: the developer's <c>az login</c> session.</summary>
    AzureCli,

    /// <summary>Local tests with a test service principal whose certificate sits in the user's certificate store (private key not exportable).</summary>
    CertificateFromUserStore,

    /// <summary>In Azure: a user-assigned managed identity, chosen by client ID.</summary>
    ManagedIdentity,
}

/// <summary>Bound from the <c>Azure</c> configuration section and validated at start.</summary>
public sealed class AzureAdapterOptions
{
    public const string SectionName = "Azure";

    public AzureCredentialKind Credential { get; set; } = AzureCredentialKind.None;

    /// <summary>Entra tenant (required for every kind except <see cref="AzureCredentialKind.None"/>).</summary>
    public Guid TenantId { get; set; }

    /// <summary>Client ID of the managed identity or of the test service principal.</summary>
    public Guid ClientId { get; set; }

    /// <summary>Thumbprint of the test certificate in <c>CurrentUser\My</c>. Not a secret: the private key never leaves the store.</summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>Change feed queue (Event Grid → Storage queue, docs/16 V4).</summary>
    public Uri? ChangeQueueUri { get; set; }

    /// <summary>Queue that receives change messages that can't be read, so they are kept and not lost.</summary>
    public Uri? ChangePoisonQueueUri { get; set; }

    /// <summary>
    /// Object ID of the identity Event Grid delivers with. Its successful <c>listAccountSas</c> calls on the storage
    /// account of <see cref="ChangeQueueUri"/> are discarded as noise when the event's role-assignment principal is this
    /// ID with type <c>ServicePrincipal</c> and the token's <c>oid</c>, when present, is this ID too. Confirm it from a
    /// real event on the queue before setting it. Unset: nothing is discarded.
    /// </summary>
    public Guid? ChangeFeedDeliveryPrincipalId { get; set; }

    /// <returns>The account name of a <c>{account}.queue.core...</c> URI; null for any other host.</returns>
    internal static string? StorageAccountOf(Uri? queueUri) =>
        queueUri is { HostNameType: UriHostNameType.Dns } && queueUri.Host.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
            && queueUri.Host.AsSpan(dot).StartsWith(".queue.", StringComparison.OrdinalIgnoreCase)
            ? queueUri.Host[..dot]
            : null;
}
