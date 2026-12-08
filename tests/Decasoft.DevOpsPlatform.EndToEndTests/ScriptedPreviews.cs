using System.Collections.Concurrent;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Names;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.EndToEndTests;

/// <summary>
/// The what-if for the request tests: the stack's storage account is created, and an account named <see cref="FailingAccount"/>
/// fails as Azure would refuse it. A verification after a run finds the account as approved (no difference), except one named
/// <see cref="DifferingAccount"/>, whose TLS setting differs, and <see cref="DiffersOnceAccount"/>, which differs only the first time.
/// Every storage name is free but <see cref="InUseAccount"/>. No call leaves the machine; every other test keeps
/// <see cref="RefusedAzure"/>.
/// </summary>
internal sealed class ScriptedPreviews : IPreviewService, IRunVerificationReader, IAzureNameCheck
{
    public const string FailingAccount = "stpreviewfails";

    /// <summary>The name check answers it as held by another account in Azure.</summary>
    public const string InUseAccount = "stnameinuse";

    public const string DifferingAccount = "stverifydiffers";

    /// <summary>Differs at its first verification only, as a run fixed by hand and retried would.</summary>
    public const string DiffersOnceAccount = "stdiffersonce";

    private int _differedOnce;

    public ConcurrentQueue<string> Previewed { get; } = new();

    public Task<NameCheckResult> CheckAsync(GlobalNameKind kind, ResourceGroupScope scope, string name, CancellationToken cancellationToken) =>
        Task.FromResult(name == InUseAccount ? NameCheckResult.InUse : NameCheckResult.Available);

    public ConcurrentQueue<string> Verified { get; } = new();

    /// <summary>While set and not completed, every preview waits for it, so a test can watch a page before its preview ends.</summary>
    public TaskCompletionSource? Held { get; set; }

    /// <summary>While set and not completed, every verification waits for it, so a test can watch the page while the check runs.</summary>
    public TaskCompletionSource? VerificationHeld { get; set; }

    public async Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        if (Held is { } held)
        {
            await held.Task.WaitAsync(cancellationToken);
        }

        var account = Account(deployment.StackName);
        Previewed.Enqueue(account);
        if (account == FailingAccount)
        {
            throw new PreviewFailedException(PreviewFailureCodes.AzureError, "InvalidTemplateDeployment");
        }

        return new PreviewResult([new PredictedChange(ResourceId(deployment.Scope, account), PredictedChangeKind.Create, UnsupportedReason: null)]);
    }

    public async Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(stackName);
        if (VerificationHeld is { } held)
        {
            await held.Task.WaitAsync(cancellationToken);
        }

        return new StackReading("Succeeded", [new StackResource(ResourceId(scope, Account(stackName)), StackResourceState.Applied, ErrorCode: null)]);
    }

    public Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var account = Account(deployment.StackName);
        Verified.Enqueue(account);
        var differs = account == DifferingAccount || (account == DiffersOnceAccount && Interlocked.Exchange(ref _differedOnce, 1) == 0);
        ComparedChange change = differs
            ? new(ResourceId(deployment.Scope, account), PreviewChangeKind.Modify, [new("properties.minimumTlsVersion", PropertyChangeKind.Modify)])
            : new(ResourceId(deployment.Scope, account), PreviewChangeKind.NoChange, []);
        return Task.FromResult<IReadOnlyList<ComparedChange>>([change]);
    }

    private static string Account(StackName stackName) => stackName.Value[(stackName.Value.LastIndexOf('.') + 1)..];

    private static string ResourceId(ResourceGroupScope scope, string account) =>
        $"/subscriptions/{scope.SubscriptionId:D}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{account}";
}
