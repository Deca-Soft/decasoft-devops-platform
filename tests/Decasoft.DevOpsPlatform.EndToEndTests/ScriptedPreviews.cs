using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// The what-if for the request tests: the stack's storage account is created, and an account named <see cref="FailingAccount"/>
/// fails as Azure would refuse it. No call leaves the machine; every other test keeps <see cref="RefusedAzure"/>.
/// </summary>
internal sealed class ScriptedPreviews : IPreviewService
{
    public const string FailingAccount = "stpreviewfails";

    public ConcurrentQueue<string> Previewed { get; } = new();

    public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var account = deployment.StackName.Value[(deployment.StackName.Value.LastIndexOf('.') + 1)..];
        Previewed.Enqueue(account);
        if (account == FailingAccount)
        {
            throw new PreviewFailedException(PreviewFailureCodes.AzureError, "InvalidTemplateDeployment");
        }

        var resourceId = $"/subscriptions/{deployment.Scope.SubscriptionId:D}/resourceGroups/{deployment.Scope.ResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{account}";
        return Task.FromResult(new PreviewResult([new PredictedChange(resourceId, PredictedChangeKind.Create, UnsupportedReason: null)]));
    }
}
