using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// Stands in for every Azure port: a call is recorded and fails, so a screen that starts reaching Azure fails its test. The one
/// exception is the name check before a request is created, which answers every name as free.
/// </summary>
internal sealed class RefusedAzure : IInventoryReader, IChangeFeed, IPreviewService, IRunVerificationReader, IAzureNameCheck, IDeploymentExecutor
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IInventoryReader));

    public Task<IReadOnlyList<ChangeFeedMessage>> ReceiveAsync(int maxMessages, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IChangeFeed));

    public Task CompleteAsync(ChangeFeedMessage message, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IChangeFeed));

    public Task MoveToPoisonAsync(ChangeFeedMessage message, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IChangeFeed));

    public Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IPreviewService));

    public Task<Domain.Verifications.StackReading?> ReadStackAsync(ResourceGroupScope scope, Domain.Deployments.StackName stackName, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IRunVerificationReader));

    public Task<IReadOnlyList<Domain.Verifications.ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken) =>
        throw Refuse(nameof(IRunVerificationReader));

    public Task CheckSignInAsync(CancellationToken cancellationToken) => throw Refuse(nameof(IDeploymentExecutor));

    public Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken) => throw Refuse(nameof(IDeploymentExecutor));

    public Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken) => throw Refuse(nameof(IDeploymentExecutor));

    public Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken) =>
        Task.FromResult(NameCheckResult.Available);

    private InvalidOperationException Refuse(string port)
    {
        Calls.Enqueue(port);
        return new InvalidOperationException($"The end-to-end tests never reach Azure, but the host called {port}.");
    }
}
