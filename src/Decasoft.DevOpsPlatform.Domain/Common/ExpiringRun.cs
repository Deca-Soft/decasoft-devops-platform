namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>
/// The expiry rule of a run a job takes (previews and run verifications, docs/17): a run still queued or running at its expiry
/// has not finished, whatever its row says, and why depends only on whether a pass took it (CLAUDE.md invariant 17).
/// </summary>
public sealed class ExpiringRun<TStatus>
    where TStatus : struct, Enum
{
    // A call given less would mostly be cut off and stored as "took too long", though the wait or a restart used the time up.
    // A minute is a fifth of the default half-lease a call gets, and leaves 14 of the 15 minutes to take the run.
    public static readonly TimeSpan MinimumTimeToStart = TimeSpan.FromMinutes(1);

    private readonly TStatus _queued;
    private readonly TStatus _running;
    private readonly TStatus _notFinished;
    private readonly string _notStartedCode;
    private readonly string _interruptedCode;
    private readonly string _notAllowedCode;
    private readonly string _what;

    /// <param name="what">The run's name in a refusal's message, such as "preview".</param>
    public ExpiringRun(TStatus queued, TStatus running, TStatus notFinished, string notStartedCode, string interruptedCode, string notAllowedCode, string what)
    {
        _queued = queued;
        _running = running;
        _notFinished = notFinished;
        _notStartedCode = notStartedCode;
        _interruptedCode = interruptedCode;
        _notAllowedCode = notAllowedCode;
        _what = what;
    }

    public bool IsOpen(TStatus status) => EqualityComparer<TStatus>.Default.Equals(status, _queued) || EqualityComparer<TStatus>.Default.Equals(status, _running);

    /// <summary>What a reader sees: a run still queued or running at its expiry has not finished, whatever its row says.</summary>
    public TStatus StatusAt(TStatus stored, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        IsOpen(stored) && nowUtc >= expiresAtUtc ? _notFinished : stored;

    public string NotFinishedReason(DateTimeOffset? startedAtUtc) => startedAtUtc is null ? _notStartedCode : _interruptedCode;

    /// <exception cref="DomainException">Less than <see cref="MinimumTimeToStart"/> is left before the run expires.</exception>
    public void RequireTimeToStart(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc)
    {
        if (expiresAtUtc - nowUtc < MinimumTimeToStart)
        {
            throw new DomainException(_notAllowedCode, DomainErrorKind.Rule, $"The {_what} has too little time left before it expires to start.");
        }
    }

    /// <returns>Why the run, open at its expiry, didn't finish.</returns>
    /// <exception cref="DomainException">The run hasn't expired.</exception>
    public string ExpiredReason(DateTimeOffset? startedAtUtc, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        nowUtc < expiresAtUtc
            ? throw new DomainException(_notAllowedCode, DomainErrorKind.Rule, $"The {_what} hasn't expired.")
            : NotFinishedReason(startedAtUtc);
}
