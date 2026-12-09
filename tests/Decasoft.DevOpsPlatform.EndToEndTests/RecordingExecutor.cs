using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Deployments;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>The platform's deployment in the browser tests: each bundle the job sends is recorded, and Azure reports it done at once.</summary>
internal sealed class RecordingExecutor : IDeploymentExecutor
{
    private readonly ConcurrentDictionary<Guid, bool> _sent = new();

    public ConcurrentQueue<string> Deployed { get; } = new();

    public Task CheckSignInAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        Deployed.Enqueue(bundle.Sha256);
        _sent[runKey] = true;
        return Task.CompletedTask;
    }

    public Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken) =>
        Task.FromResult(_sent.ContainsKey(runKey) ? new DeploymentProgress("succeeded", AzureErrorCode: null) : null);
}
