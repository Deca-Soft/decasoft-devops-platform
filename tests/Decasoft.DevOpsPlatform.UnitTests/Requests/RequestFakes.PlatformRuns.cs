using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

// The PlatformRuns table: a row joins on save, its unique indexes refuse a duplicate key and a second open run for a request, and a
// transaction that throws takes back what it inserted.
internal sealed partial class FakeRequestStore
{
    private readonly List<PlatformRun> _pendingPlatformRuns = [];
    private readonly List<PlatformRun> _uncommittedPlatformRuns = [];

    public List<PlatformRun> PlatformRuns { get; } = [];

    public void Add(PlatformRun run) => _pendingPlatformRuns.Add(run);

    Task<PlatformRun?> IPlatformRunRepository.GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) =>
        Task.FromResult(PlatformRuns.SingleOrDefault(r => r.Id == platformRunId));

    Task<PlatformRun?> IPlatformRunRepository.GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        Task.FromResult(PlatformRuns.SingleOrDefault(r => r.ClaimKey == claimKey));

    Task<PlatformRun?> IPlatformRunRepository.GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        Task.FromResult(PlatformRuns
            .Where(r => r.Status == PlatformRunStatus.Queued || (r.Status == PlatformRunStatus.Running && !skippedIds.Contains(r.Id)))
            .OrderBy(r => r.Id)
            .FirstOrDefault());

    public Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(PlatformRuns.Any(r => r.ChangeRequestId == changeRequestId && IsOpenRow(r) && r.ExpiresAtUtc > nowUtc));

    Task<DateTimeOffset?> IPlatformRunRepository.GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        Task.FromResult(PlatformRuns.Where(IsOpenRow).Select(r => (DateTimeOffset?)r.ExpiresAtUtc).Min());

    Task<TResult?> IPlatformRunRepository.GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<PlatformRun, TResult>> selector, CancellationToken cancellationToken)
        where TResult : default =>
        Task.FromResult(PlatformRuns.Where(r => r.ChangeRequestId == changeRequestId).OrderByDescending(r => r.Id).AsQueryable().Select(selector).FirstOrDefault());

    private static bool IsOpenRow(PlatformRun run) => run.Status is PlatformRunStatus.Queued or PlatformRunStatus.Running;

    private void SavePlatformRuns()
    {
        foreach (var run in _pendingPlatformRuns)
        {
            if (PlatformRuns.Any(r => r.CreationKey == run.CreationKey))
            {
                throw Duplicate();
            }

            if (PlatformRuns.Any(r => r.ChangeRequestId == run.ChangeRequestId && IsOpenRow(r)))
            {
                throw new DomainException(PlatformRunCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a platform run queued or deploying.");
            }

            typeof(PlatformRun).GetProperty(nameof(PlatformRun.Id))!.SetValue(run, PlatformRuns.Count + 1);
            PlatformRuns.Add(run);
            _uncommittedPlatformRuns.Add(run);
        }

        _pendingPlatformRuns.Clear();
    }

    private void RollBackPlatformRuns()
    {
        PlatformRuns.RemoveAll(_uncommittedPlatformRuns.Contains);
        _uncommittedPlatformRuns.Clear();
        _pendingPlatformRuns.Clear();
    }
}

/// <summary>
/// Azure's deployment stacks as the execution identity sees them: a send tags the bundle's stack with the run and leaves it deploying
/// until a test ends it; reads answer with the stack's state while it carries the run asked about.
/// </summary>
internal sealed class FakeDeploymentStacks : Application.Azure.Executions.IDeploymentExecutor
{
    private readonly Dictionary<string, (Guid Run, string State, string? ErrorCode)> _stacks = new(StringComparer.Ordinal);

    public bool SignInFails { get; set; }

    /// <summary>Thrown by the next send, which then reaches no stack unless <see cref="SendFailureAfterAccepting"/>.</summary>
    public Application.Azure.Executions.ExecutionFailedException? SendFailure { get; set; }

    /// <summary>The failing send reaches its stack first, as a resent PUT answered 409 after the first one was taken.</summary>
    public bool SendFailureAfterAccepting { get; set; }

    /// <summary>Thrown by every read while set.</summary>
    public Exception? ReadFailure { get; set; }

    /// <summary>Each send, in order: the bundle sent and the run named in the stack's tag.</summary>
    public List<(Application.Deployments.ApprovalBundle Bundle, Guid Run)> Sent { get; } = [];

    /// <summary>Called at each send, before Azure takes it: what a test wants to see at that moment.</summary>
    public Action<Application.Deployments.ApprovalBundle>? AtSend { get; set; }

    public int SignIns { get; private set; }

    public int Reads { get; private set; }

    public Task CheckSignInAsync(CancellationToken cancellationToken)
    {
        SignIns++;
        return SignInFails
            ? Task.FromException(new Application.Azure.Executions.ExecutionFailedException(PlatformRunCodes.IdentityUnavailable))
            : Task.CompletedTask;
    }

    public Task StartAsync(Application.Deployments.ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken)
    {
        AtSend?.Invoke(bundle);
        if (SendFailure is { } failure)
        {
            SendFailure = null;
            if (SendFailureAfterAccepting)
            {
                Sent.Add((bundle, runKey));
                _stacks[bundle.StackName.Value] = (runKey, "deploying", null);
            }

            return Task.FromException(failure);
        }

        Sent.Add((bundle, runKey));
        _stacks[bundle.StackName.Value] = (runKey, "deploying", null);
        return Task.CompletedTask;
    }

    public Task<Application.Azure.Executions.DeploymentProgress?> ReadAsync(Application.Azure.Executions.DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken)
    {
        Reads++;
        if (ReadFailure is { } failure)
        {
            return Task.FromException<Application.Azure.Executions.DeploymentProgress?>(failure);
        }

        return Task.FromResult(_stacks.TryGetValue(target.StackName.Value, out var stack) && stack.Run == runKey
            ? new Application.Azure.Executions.DeploymentProgress(stack.State, stack.ErrorCode)
            : null);
    }

    /// <summary>Azure ends every stack still deploying: <c>succeeded</c>, or <c>failed</c> with an error code.</summary>
    public void End(string state = "succeeded", string? errorCode = null)
    {
        foreach (var name in _stacks.Keys.ToList())
        {
            _stacks[name] = _stacks[name] with { State = state, ErrorCode = errorCode };
        }
    }

    /// <summary>Someone else redeploys the stack: it no longer carries the run.</summary>
    public void Redeploy() =>
        _stacks.Keys.ToList().ForEach(name => _stacks[name] = _stacks[name] with { Run = Guid.NewGuid() });
}
