using Decasoft.DevOpsPlatform.Application.Azure.Changes;
using global::Azure.Core;
using global::Azure.Storage.Queues;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Changes;

/// <summary>
/// The change feed queue, read with the host's Entra identity (no account keys or SAS).
/// Event Grid writes messages Base64-encoded, so the client decodes them (checked against the test queue).
/// Singleton: queue clients are thread-safe and reused (Azure SDK client lifetime guidance).
/// </summary>
internal sealed class StorageQueueChangeFeed : IChangeFeed
{
    /// <summary>How long a received message stays hidden while it is processed; it reappears if the job dies.</summary>
    private static readonly TimeSpan VisibilityTimeout = TimeSpan.FromMinutes(5);

    private readonly Lazy<(QueueClient Changes, QueueClient Poison)> _queues;

    public StorageQueueChangeFeed(IOptions<AzureAdapterOptions> options, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = options.Value;
        _queues = new Lazy<(QueueClient, QueueClient)>(() =>
        {
            if (settings.ChangeQueueUri is null || settings.ChangePoisonQueueUri is null)
            {
                throw new InvalidOperationException("The change feed is not configured (Azure:ChangeQueueUri).");
            }

            var clientOptions = new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 };
            return (new QueueClient(settings.ChangeQueueUri, credential, clientOptions),
                    new QueueClient(settings.ChangePoisonQueueUri, credential, clientOptions));
        });
    }

    public async Task<IReadOnlyList<ChangeFeedMessage>> ReceiveAsync(int maxMessages, CancellationToken cancellationToken)
    {
        var response = await _queues.Value.Changes.ReceiveMessagesAsync(maxMessages, VisibilityTimeout, cancellationToken).ConfigureAwait(false);
        return [.. response.Value.Select(message => new ChangeFeedMessage(
            message.MessageId,
            message.PopReceipt,
            message.DequeueCount,
            ResourceEventParser.TryParse(message.Body),
            message.Body.ToMemory()))];
    }

    public Task CompleteAsync(ChangeFeedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        return _queues.Value.Changes.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken);
    }

    public async Task MoveToPoisonAsync(ChangeFeedMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Copy first, then delete: a crash in between leaves a duplicate in the poison queue, never a lost message.
        await _queues.Value.Poison.SendMessageAsync(BinaryData.FromBytes(message.Body), cancellationToken: cancellationToken).ConfigureAwait(false);
        await _queues.Value.Changes.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancellationToken).ConfigureAwait(false);
    }
}
