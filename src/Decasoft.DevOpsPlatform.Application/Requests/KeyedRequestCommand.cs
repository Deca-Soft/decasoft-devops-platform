using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Changed">The request as the command left it, published once committed; null publishes no change.</param>
/// <param name="Told">Whose bells the command changed.</param>
internal sealed record KeyedOutcome(ChangedRequest? Changed, IReadOnlyList<int> Told)
{
    public static KeyedOutcome Nothing { get; } = new(null, []);
}

/// <summary>The audit ledger's record of a step: its key counts as done only for the same action, request and person.</summary>
internal sealed record StepKey(Guid Key, string Action, int ChangeRequestId, int ActorUserId);

/// <summary>
/// The transaction of a request command keyed by its client-created key (docs/17 "Idempotency everywhere"): each attempt first
/// looks for what the key already did, and a duplicate key or a conflict counts as done only when the key is this command's.
/// </summary>
internal static class KeyedRequestCommand
{
    /// <param name="replay">
    /// Inside each attempt: what the key already did, or null when it did nothing yet. True when an earlier attempt of this call
    /// ran, whose commit may have lost its answer.
    /// </param>
    /// <param name="act">Inside the attempt, when the key did nothing yet.</param>
    /// <param name="settle">
    /// After a duplicate key or a conflict, given the last attempt's outcome: the outcome when the key is this command's; null
    /// rethrows the error.
    /// </param>
    public static async Task<KeyedOutcome> RunAsync(
        IUnitOfWork unitOfWork,
        Func<bool, CancellationToken, Task<KeyedOutcome?>> replay,
        Func<CancellationToken, Task<KeyedOutcome>> act,
        Func<KeyedOutcome?, CancellationToken, Task<KeyedOutcome?>> settle,
        CancellationToken cancellationToken)
    {
        var attempts = 0;
        KeyedOutcome? outcome = null;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    attempts++;
                    outcome = null;
                    outcome = await replay(attempts > 1, ct).ConfigureAwait(false) ?? await act(ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            outcome = await settle(outcome, cancellationToken).ConfigureAwait(false);
            if (outcome is null)
            {
                throw;
            }
        }

        return outcome ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    /// <summary>A step whose key is looked up in the audit ledger (<see cref="CommandKeys"/>).</summary>
    /// <param name="replay">For a re-run that found the step's entry: what to publish again, read inside the re-run.</param>
    /// <param name="otherwise">What a duplicate key or a conflict that isn't this step's throws; null rethrows it.</param>
    public static Task<KeyedOutcome> RunStepAsync(
        IUnitOfWork unitOfWork,
        IAuditEntryRepository audit,
        StepKey key,
        Func<int, CancellationToken, Task<KeyedOutcome>> replay,
        Func<CancellationToken, Task<KeyedOutcome>> act,
        Func<DomainException>? otherwise,
        CancellationToken cancellationToken) =>
        RunAsync(
            unitOfWork,
            async (rerun, ct) => await CommandKeys.EntryOfAsync(audit, key.Key, key.Action, key.ChangeRequestId, key.ActorUserId, ct).ConfigureAwait(false) switch
            {
                null => null,
                // Only a re-run within this call publishes again. A separate repeat publishes nothing: its first call did, unless
                // that call's retries gave up after the commit, and then open pages and bells catch up only on their next read.
                { } entryId when rerun => await replay(entryId, ct).ConfigureAwait(false),
                _ => KeyedOutcome.Nothing,
            },
            act,
            async (last, ct) =>
                await CommandKeys.RanBeforeAsync(audit, key.Key, key.Action, key.ChangeRequestId, key.ActorUserId, ct).ConfigureAwait(false)
                    ? new KeyedOutcome(last?.Changed, [])
                    : otherwise is null ? null : throw otherwise(),
            cancellationToken);
}
