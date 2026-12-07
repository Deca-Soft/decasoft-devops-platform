using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

public sealed record RequestDownloadDto(int ChangeRequestId, int VersionNumber, string BundleHash, IReadOnlyList<DeploymentFile> Files);

/// <summary>
/// An approved request's scripts, template and parameters as one download (docs/07 §4): only the approved version, only while
/// its bundle still hashes to what was approved. The page prepares the download, which writes its audit row and returns a
/// token; the browser then fetches the zip with that token, once.
/// </summary>
public sealed class ChangeRequestDownloads(
    IChangeRequestRepository requests,
    IPreviewRunRepository previews,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    TemplateGate gate,
    DeploymentScriptGenerator generator,
    ScriptDownloadTokens tokens,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    TimeProvider time)
{
    /// <summary>Records the download in the audit ledger, then hands out a token for it, valid once for <see cref="ScriptDownloadTokens.Lifetime"/>.</summary>
    /// <param name="versionNumber">The version the page shows as approved.</param>
    /// <param name="bundleHash">The bundle hash the page shows as approved.</param>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/> for a missing request and a hidden one alike; Forbidden unless the user
    /// requested the change or may read every request's previews; <see cref="ChangeRequestErrorCodes.ScriptsNotApproved"/>
    /// unless the request is approved; <see cref="ChangeRequestErrorCodes.BundleChanged"/> when the approved version or hash is
    /// no longer the one given; <see cref="ChangeRequestErrorCodes.ScriptsChanged"/> when today's scripts no longer hash to it.
    /// </exception>
    public async Task<string> PrepareDownloadAsync(int changeRequestId, int versionNumber, string bundleHash, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DownloadRequestScripts, cancellationToken).ConfigureAwait(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundleHash);
        var readsAnyRequest = roles.Any(AuthorizationTable.Rows[AppAction.ReadAnyRequestPreview].Contains);
        await ApprovedFilesAsync(changeRequestId, versionNumber, bundleHash, visibility.ResolveRequests(roles), readsAnyRequest, cancellationToken).ConfigureAwait(false);

        // New for each download; a retried transaction finds the row its first attempt wrote.
        var key = Guid.NewGuid();
        var actor = user.UserId;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    if (!await CommandKeys.RanBeforeAsync(audit, key, AuditEntry.ChangeRequestScriptDownloaded, changeRequestId, actor, ct).ConfigureAwait(false))
                    {
                        audit.Add(AuditEntry.ScriptDownloaded(key, actor, changeRequestId, versionNumber, bundleHash, time.GetUtcNow()));
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            if (!await CommandKeys.RanBeforeAsync(audit, key, AuditEntry.ChangeRequestScriptDownloaded, changeRequestId, actor, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }
        }

        return tokens.Issue(actor, changeRequestId, versionNumber, bundleHash);
    }

    /// <summary>
    /// The files of a prepared download. The token is used up when its own user presents it for its own request, expired or
    /// not, whatever the later checks answer; presented by another user or for another request, it is refused and kept.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.DownloadTokenInvalid"/> (Forbidden) for a token never issued, used, expired, or another
    /// user's or request's; then as <see cref="PrepareDownloadAsync"/>, checked again.
    /// </exception>
    public async Task<RequestDownloadDto> DownloadAsync(int changeRequestId, string? token, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var grant = tokens.Redeem(token, user.UserId, changeRequestId)
            ?? throw new DomainException(ChangeRequestErrorCodes.DownloadTokenInvalid, DomainErrorKind.Forbidden, "The download link is not valid for this user and request, or was used or expired.");
        var files = await ApprovedFilesAsync(
            changeRequestId, grant.VersionNumber, grant.BundleHash, visibility.ResolveRequests(), authorizer.IsAllowed(AppAction.ReadAnyRequestPreview), cancellationToken).ConfigureAwait(false);
        return new RequestDownloadDto(changeRequestId, grant.VersionNumber, grant.BundleHash, files);
    }

    private async Task<IReadOnlyList<DeploymentFile>> ApprovedFilesAsync(
        int changeRequestId, int versionNumber, string bundleHash, RequestScope scope, bool readsAnyRequest, CancellationToken cancellationToken)
    {
        var facts = await requests.GetVisibleAsync(
            changeRequestId, scope, r => new DownloadFacts(r.RequesterUserId, r.Status, r.VersionCount, r.LatestBundleHash), cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.NotFoundError();
        if (facts.RequesterUserId != user.UserId && !readsAnyRequest)
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers read a request's scripts.");
        }

        if (facts.Status != ChangeRequestStatus.Approved)
        {
            throw new DomainException(ChangeRequestErrorCodes.ScriptsNotApproved, DomainErrorKind.Rule, "Scripts are downloaded only once their version is approved.");
        }

        if (facts.VersionCount != versionNumber || !string.Equals(facts.LatestBundleHash, bundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.BundleChanged, DomainErrorKind.Conflict, "The approved version is no longer the one asked for.");
        }

        var stored = await previews.GetLatestForVersionAsync(changeRequestId, versionNumber, RequestPreviewProjections.Deployment, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(ChangeRequestErrorCodes.ScriptUnavailable, DomainErrorKind.Rule, "The approved version has no preview to build its scripts from.");
        var (inputs, settings) = PreviewDeployment.Read(stored.Deployment);
        var generated = generator.Generate(PreparedDeployment.Prepare(gate, inputs), settings);
        if (!string.Equals(generated.Bundle.Sha256, bundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ScriptsChanged, DomainErrorKind.Conflict, "The deployment scripts changed since this version was approved; it needs a new version and approval.");
        }

        return [generated.Bash, generated.PowerShell, generated.Template, generated.Parameters];
    }

    private sealed record DownloadFacts(int RequesterUserId, ChangeRequestStatus Status, int VersionCount, string? LatestBundleHash);
}
