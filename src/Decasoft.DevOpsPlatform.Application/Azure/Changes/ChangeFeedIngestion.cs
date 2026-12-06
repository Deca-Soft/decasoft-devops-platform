using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Azure.Changes;

/// <summary>
/// Moves one batch of change messages from the queue into the database, idempotently
/// (Idempotent Consumer pattern: https://learn.microsoft.com/azure/architecture/patterns/idempotent-consumer).
/// Order per message: record → save → remove from the queue. A repeated event (same source and id) is
/// skipped; a unique-key violation on save means another run or a retried commit already stored it.
/// An event the <see cref="ChangeNoiseRule"/> matches is removed from the queue without a row.
/// </summary>
public sealed partial class ChangeFeedIngestion(
    IChangeFeed feed,
    IResourceChangeRecordRepository records,
    IUnitOfWork unitOfWork,
    ChangeNoiseRule noise,
    TimeProvider time,
    ILogger<ChangeFeedIngestion> logger)
{
    /// <summary>Storage queues return at most 32 messages per call.</summary>
    public const int MaxBatchSize = 32;

    public async Task<ChangeIngestionResult> IngestBatchAsync(int maxMessages, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessages, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxMessages, MaxBatchSize);

        var messages = await feed.ReceiveAsync(maxMessages, cancellationToken).ConfigureAwait(false);
        int recorded = 0, duplicates = 0, poisoned = 0, discarded = 0;

        foreach (var message in messages)
        {
            if (message.Change is null)
            {
                await feed.MoveToPoisonAsync(message, cancellationToken).ConfigureAwait(false);
                LogPoisoned(logger, message.MessageId);
                poisoned++;
                continue;
            }

            if (noise.IsNoise(message.Change))
            {
                await feed.CompleteAsync(message, cancellationToken).ConfigureAwait(false);
                LogDiscarded(logger, message.MessageId, message.Change.OperationName);
                discarded++;
                continue;
            }

            if (await RecordAsync(message.Change, cancellationToken).ConfigureAwait(false))
            {
                recorded++;
            }
            else
            {
                duplicates++;
            }

            await feed.CompleteAsync(message, cancellationToken).ConfigureAwait(false);
        }

        return new ChangeIngestionResult(messages.Count, recorded, duplicates, poisoned, discarded);
    }

    /// <returns>False when the event was already recorded.</returns>
    private async Task<bool> RecordAsync(ResourceChange change, CancellationToken cancellationToken)
    {
        if (await records.ExistsAsync(change.EventSource, change.EventId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        records.Add(ResourceChangeRecord.Create(
            change.EventSource,
            change.EventId,
            change.EventType,
            change.OperationName,
            change.ResourceUri,
            change.Status,
            change.OccurredAt,
            time.GetUtcNow(),
            change.CallerPrincipalId,
            change.CallerPrincipalType));

        try
        {
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Change feed message {MessageId} is not a resource event; moved to the poison queue.")]
    private static partial void LogPoisoned(ILogger logger, string messageId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Change feed message {MessageId} ({OperationName}) is delivery noise; removed without a record.")]
    private static partial void LogDiscarded(ILogger logger, string messageId, string operationName);
}

public sealed record ChangeIngestionResult(int Received, int Recorded, int Duplicates, int Poisoned, int Discarded);
