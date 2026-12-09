using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Deployments;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>The platform's deployment in the browser tests: each bundle Run deploys is recorded, and the deployment succeeds.</summary>
internal sealed class RecordingExecutor : IDeploymentExecutor
{
    public ConcurrentQueue<string> Deployed { get; } = new();

    public Task DeployAsync(ApprovalBundle bundle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        Deployed.Enqueue(bundle.Sha256);
        return Task.CompletedTask;
    }
}
