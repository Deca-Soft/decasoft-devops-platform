using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// A request written as the request services would have left it, with its audit rows, at a fixed time: screens that show
/// times stay the same from run to run. The bundle hash is the one today's script generator gives, as an approval checks.
/// </summary>
internal sealed class RequestSeeds(InMemoryRequests requests, InMemoryInventory audit)
{
    private static readonly TemplateGate Gate = new(new SecretScanner(CanarySet.None, new FakeTimeProvider()));

    public ChangeRequest Previewed(Project project, ProjectEnvironment environment, int requesterUserId, string accountName, DateTimeOffset at) =>
        Created(project, environment, requesterUserId, accountName, at, previewFinished: true);

    /// <summary>A draft whose one version's preview the job has taken and not yet finished.</summary>
    public ChangeRequest Previewing(Project project, ProjectEnvironment environment, int requesterUserId, string accountName, DateTimeOffset at) =>
        Created(project, environment, requesterUserId, accountName, at, previewFinished: false);

    /// <summary>A draft whose one version's preview Azure refused.</summary>
    public ChangeRequest PreviewFailed(Project project, ProjectEnvironment environment, int requesterUserId, string accountName, DateTimeOffset at) =>
        Created(project, environment, requesterUserId, accountName, at, previewFinished: true, previewFailed: true);

    /// <summary>A further version of the request with other values, previewed: an approved request goes back to Draft.</summary>
    public void PreviewedVersion(ChangeRequest request, Project project, ProjectEnvironment environment, int requesterUserId, string accountName, string sku, DateTimeOffset at) =>
        AddVersion(request, project, environment, requesterUserId, accountName, sku, at, previewFinished: true);

    private ChangeRequest Created(
        Project project, ProjectEnvironment environment, int requesterUserId, string accountName, DateTimeOffset at, bool previewFinished, bool previewFailed = false)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);
        var request = ChangeRequest.Create(Guid.NewGuid(), project, environment.Id, BlueprintRegistry.StoragePrivate.Key, accountName, requesterUserId);
        requests.Insert(request, at);
        audit.Add(AuditEntry.RequestCreated(Guid.NewGuid(), requesterUserId, request, at));
        AddVersion(request, project, environment, requesterUserId, accountName, "Standard_LRS", at, previewFinished, previewFailed);
        return request;
    }

    private void AddVersion(
        ChangeRequest request,
        Project project,
        ProjectEnvironment environment,
        int requesterUserId,
        string accountName,
        string sku,
        DateTimeOffset at,
        bool previewFinished,
        bool previewFailed = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(environment);
        var inputs = new DeploymentInputs(
            BlueprintRegistry.StoragePrivate.Key,
            BlueprintRegistry.StoragePrivate.Version,
            project.Key,
            environment.Id,
            environment.Name,
            ResourceGroupScope.Create(environment.SubscriptionId, environment.ResourceGroup),
            request.Id,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["accountName"] = accountName, ["sku"] = sku });
        var prepared = PreparedDeployment.Prepare(Gate, inputs);
        var bundleHash = ApprovalBundle.Create(prepared, StackSettings.Default, DeploymentScriptGenerator.Version).Sha256;
        request.AddVersion(request.Version, Guid.NewGuid(), requesterUserId, bundleHash, [.. prepared.Blueprint.Fields.Select(f => new ParameterSource(f.Name, ParameterProvenance.Person))], at);
        audit.Add(AuditEntry.RequestVersionAdded(Guid.NewGuid(), requesterUserId, request, at));

        var run = PreviewRun.Queue(Guid.NewGuid(), request.Id, request.VersionCount, bundleHash, requesterUserId, PreviewDeployment.Write(inputs, StackSettings.Default), at);
        requests.Insert(run);
        run.Start(run.Version, Guid.NewGuid(), at);
        if (!previewFinished)
        {
            return;
        }

        if (previewFailed)
        {
            run.Fail(run.Version, PreviewFailureCodes.AzureError, "InvalidTemplateDeployment", at);
            return;
        }

        run.Succeed(
            run.Version,
            [new PreviewChange($"/subscriptions/{environment.SubscriptionId:D}/resourceGroups/{environment.ResourceGroup}/providers/Microsoft.Storage/storageAccounts/{accountName}", PreviewChangeKind.Create)],
            at);
    }

    public ChangeRequest Submitted(Project project, ProjectEnvironment environment, int requesterUserId, string accountName, DateTimeOffset at)
    {
        var request = Previewed(project, environment, requesterUserId, accountName, at);
        request.Submit(request.Version);
        audit.Add(AuditEntry.RequestSubmitted(Guid.NewGuid(), requesterUserId, request, at));
        return request;
    }

    public void Approve(ChangeRequest request, ProjectEnvironment environment, int approverUserId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        var key = Guid.NewGuid();
        var decision = request.Approve(request.Version, key, approverUserId, request.LatestBundleHash!, environment.IsProduction, at);
        audit.Add(AuditEntry.RequestApproved(key, decision, at));
    }

    /// <summary>An approved request marked as run whose verification recorded <paramref name="changes"/>, as the preview job does.</summary>
    public void RunAndVerify(ChangeRequest request, int markedByUserId, DateTimeOffset at, params ComparedChange[] changes)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = Guid.NewGuid();
        request.MarkRun(request.Version, key, markedByUserId, approvals: 1, isProduction: false, at);
        audit.Add(AuditEntry.RequestMarkedRun(key, markedByUserId, request, at));
        var verification = RunVerification.Queue(key, request.Id, request.VersionCount, request.LatestVersionRuns, request.LatestBundleHash!, markedByUserId, at);
        requests.Verifications.Add(verification);
        verification.Start(verification.Version, Guid.NewGuid(), at.AddSeconds(5));
        verification.Record(verification.Version, changes, new StackReading("Succeeded", [.. changes.Select(c => new StackResource(c.ResourceId, StackResourceState.Applied, ErrorCode: null))]), at.AddSeconds(20));
        if (verification.Status == VerificationStatus.Verified)
        {
            request.MarkVerified(request.Version);
            audit.Add(AuditEntry.RequestVerified(Guid.NewGuid(), markedByUserId, request, at.AddSeconds(20)));
        }
        else if (verification.Status == VerificationStatus.Differences)
        {
            request.MarkFailed(request.Version);
            audit.Add(AuditEntry.RequestFailed(Guid.NewGuid(), markedByUserId, request, at.AddSeconds(20)));
        }
    }
}
