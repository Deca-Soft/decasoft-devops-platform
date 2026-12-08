using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The Home page's read of a person's own drafts' previews (DOP-147), against SQL Server.
public sealed partial class PreviewRunPersistenceTests
{
    [TestMethod]
    public async Task EachRequestsNewestRunIsReadByRequestIdAndOlderRunsAreNot()
    {
        await QueueAsync();
        var succeeded = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.SucceedAsync(succeeded!.PreviewRunId, succeeded.Version, new PreviewResult([]), TestContext.CancellationToken));
        await QueueAsync();
        var failed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(failed!.PreviewRunId, failed.Version, PreviewFailureCodes.AzureError, "InvalidTemplateDeployment", TestContext.CancellationToken));
        var (secondRequestId, secondInputs) = await AddDraftAsync("stpayments02");
        await using (var scope = _services!.CreateAsyncScope())
        {
            await Service(scope.ServiceProvider).QueueAsync(new QueuePreviewCommand(secondRequestId, 1, Guid.NewGuid()), secondInputs, StackSettings.Default, TestContext.CancellationToken);
        }

        var statuses = await ListLatestOfMineAsync(secondRequestId, _requestId, _requestId + secondRequestId + 100);

        Assert.AreEqual(
            $"{_requestId} v1 {PreviewRunStatus.Failed};{secondRequestId} v1 {PreviewRunStatus.Queued}",
            string.Join(';', statuses.Select(s => $"{s.ChangeRequestId} v{s.VersionNumber} {s.Status}")));
    }

    // A stale tab can still preview version 1 after version 2's preview failed: the draft must not read as "Not submitted".
    [TestMethod]
    public async Task APreviewOfAnEarlierVersionQueuedAfterTheLatestOneFailedLeavesTheLatestReadAsFailed()
    {
        var latestInputs = await AddVersionAsync("Standard_ZRS");
        await using (var scope = _services!.CreateAsyncScope())
        {
            await Service(scope.ServiceProvider).QueueAsync(new QueuePreviewCommand(_requestId, 2, Guid.NewGuid()), latestInputs, StackSettings.Default, TestContext.CancellationToken);
        }

        var failed = await InScopeAsync<PreviewRuns, ClaimedPreview?>(runs => runs.ClaimNextAsync(Guid.NewGuid(), [], TestContext.CancellationToken));
        await InScopeAsync<PreviewRuns>(runs => runs.FailAsync(failed!.PreviewRunId, failed.Version, PreviewFailureCodes.AzureError, "InvalidTemplateDeployment", TestContext.CancellationToken));
        await QueueAsync();

        var statuses = await ListLatestOfMineAsync(_requestId);

        Assert.AreEqual($"{_requestId} v2 {PreviewRunStatus.Failed}", string.Join(';', statuses.Select(s => $"{s.ChangeRequestId} v{s.VersionNumber} {s.Status}")));
    }

    [TestMethod]
    public async Task ARequestWithoutARunReadsNothing()
    {
        var statuses = await ListLatestOfMineAsync(_requestId);

        Assert.IsEmpty(statuses);
    }

    private async Task<IReadOnlyList<RequestPreviewStatusDto>> ListLatestOfMineAsync(params int[] changeRequestIds)
    {
        await using var scope = _services!.CreateAsyncScope();
        return await Service(scope.ServiceProvider).ListLatestOfMineAsync(changeRequestIds, TestContext.CancellationToken);
    }

    // A second version of the request every test starts with, with another SKU.
    private async Task<DeploymentInputs> AddVersionAsync(string sku)
    {
        var inputs = _inputs! with { Values = new Dictionary<string, string?> { ["accountName"] = "stpayments01", ["sku"] = sku } };
        var bundleHash = new DeploymentScriptGenerator(Scanner()).Generate(PreparedDeployment.Prepare(Gate(), inputs), StackSettings.Default).Bundle.Sha256;
        await AsAsync(_requesterId, async scope =>
        {
            var request = (await scope.GetRequiredService<IChangeRequestRepository>().GetForUpdateWithVersionsAsync(_requestId, TestContext.CancellationToken))!;
            request.AddVersion(request.Version, Guid.NewGuid(), _requesterId, bundleHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
            await scope.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

        return inputs;
    }

    // Another draft of the same requester, beside the one every test starts with.
    private async Task<(int ChangeRequestId, DeploymentInputs Inputs)> AddDraftAsync(string accountName)
    {
        var first = await InScopeAsync<PlatformDbContext, ChangeRequest>(db => db.Set<ChangeRequest>().SingleAsync(r => r.Id == _requestId, TestContext.CancellationToken));
        var created = (ChangeRequestId: 0, Inputs: _inputs!);
        await AsAsync(_requesterId, async scope =>
        {
            var unitOfWork = scope.GetRequiredService<IUnitOfWork>();
            var project = (await scope.GetRequiredService<IProjectRepository>().GetForUpdateAsync(first.ProjectId, TestContext.CancellationToken))!;
            var request = ChangeRequest.Create(Guid.NewGuid(), project, first.EnvironmentId, BlueprintRegistry.StoragePrivate.Key, accountName, _requesterId);
            scope.GetRequiredService<IChangeRequestRepository>().Add(request);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);

            var inputs = _inputs! with
            {
                RequestId = request.Id,
                Values = new Dictionary<string, string?> { ["accountName"] = accountName, ["sku"] = "Standard_LRS" },
            };
            var bundleHash = new DeploymentScriptGenerator(Scanner()).Generate(PreparedDeployment.Prepare(Gate(), inputs), StackSettings.Default).Bundle.Sha256;
            request.AddVersion(request.Version, Guid.NewGuid(), _requesterId, bundleHash, [new("accountName", ParameterProvenance.Person), new("sku", ParameterProvenance.Person)], At);
            await unitOfWork.SaveAsync(TestContext.CancellationToken);
            created = (request.Id, inputs);
        });

        return created;
    }
}
