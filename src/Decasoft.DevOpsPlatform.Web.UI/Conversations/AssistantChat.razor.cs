using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

/// <summary>
/// The assistant column of the New request page (docs/23 §13): the owner's conversation as plain text, Send and Stop, and
/// each reply pushed in by the Internal Agent API's notifier (no polling). Every read and command runs through the runner.
/// </summary>
public sealed partial class AssistantChat : IDisposable
{
    /// <summary>A conversation's messages are read in pages; past this many, the rest wait for the next change.</summary>
    private const int MaxPagesPerRead = 20;

    private readonly List<ChatLine> lines = [];
    private readonly CancellationTokenSource disposed = new();
    private Guid? conversation;
    private ChatStateDto? state;
    private int lastSequence;
    private string draft = string.Empty;
    private Guid sendKey = Guid.NewGuid();
    private bool sending;
    private bool stopping;
    private bool refreshing;
    private bool refreshAgain;
    private ChatNotice? refusal;
    private IDisposable? subscription;
    private int? subscribedTo;
    private ITimer? queuedAlert;

    [Parameter]
    public Guid? ConversationPublicId { get; set; }

    [Parameter]
    public int MaxCharacters { get; set; } = 4_000;

    /// <summary>Called with the conversation's public id once its first message is stored, and with null on New conversation.</summary>
    [Parameter]
    public EventCallback<Guid?> ConversationChanged { get; set; }

    [Inject]
    private IOperationRunner Runner { get; set; } = default!;

    [Inject]
    private IAgentConversationEvents Events { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    [Inject]
    private ILogger<AssistantChat> Logger { get; set; } = default!;

    private bool Active => state?.LatestTurn?.Status is AgentTurnStatus.Queued or AgentTurnStatus.Running;

    private bool ReadOnly => state is { Status: not ConversationStatus.Open };

    private bool CanSend => !sending && !Active && !ReadOnly && !string.IsNullOrWhiteSpace(draft) && draft.Length <= MaxCharacters;

    private string? Progress => state?.LatestTurn switch
    {
        { Status: AgentTurnStatus.Queued } turn when Time.GetUtcNow() - turn.CreatedAtUtc >= ChatText.QueuedAlertAfter => ChatText.NotPickedUp,
        { Status: AgentTurnStatus.Queued } => ChatText.Waiting,
        { Status: AgentTurnStatus.Running } => ChatText.Answering,
        _ => null,
    };

    private ChatNotice? Notice => refusal ?? (ReadOnly ? ChatText.NotOpen(state!.Status) : null) ?? (state?.LatestTurn is { } turn && !Active ? ChatText.Ended(turn) : null);

    public void Dispose()
    {
        subscription?.Dispose();
        queuedAlert?.Dispose();
        disposed.Cancel();
        disposed.Dispose();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (ConversationPublicId == conversation)
        {
            return;
        }

        Reset(ConversationPublicId);
        await RefreshAsync();
    }

    private void Reset(Guid? publicId)
    {
        conversation = publicId;
        state = null;
        lines.Clear();
        lastSequence = 0;
        refusal = null;
        subscription?.Dispose();
        subscription = null;
        subscribedTo = null;
    }

    private async Task SendAsync()
    {
        if (!CanSend)
        {
            return;
        }

        sending = true;
        refusal = null;
        var command = new SendMessage(conversation, sendKey, draft);
        try
        {
            var sent = await Runner.RunAsync<AgentChat, MessageSent>((chat, ct) => chat.SendAsync(command, ct), disposed.Token);
            draft = string.Empty;
            sendKey = Guid.NewGuid();
            if (conversation != sent.ConversationPublicId)
            {
                conversation = sent.ConversationPublicId;
                await ConversationChanged.InvokeAsync(conversation);
            }

            await RefreshAsync();
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
            sendKey = Guid.NewGuid();
            refusal = new ChatNotice(ChatText.Refused(exception.Code), IsError: true);
        }
        catch (OperationCanceledException) when (disposed.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // The message may be stored: a retry sends the same key, which the server answers as the same Send.
            ChatLog.Failed(Logger, exception.GetType().Name);
            refusal = new ChatNotice(ChatText.Refused(string.Empty), IsError: true);
        }
        finally
        {
            sending = false;
        }
    }

    private async Task StopAsync()
    {
        if (conversation is not { } publicId || state?.LatestTurn is not { } turn)
        {
            return;
        }

        stopping = true;
        try
        {
            await Runner.RunAsync<AgentChat, bool>((chat, ct) => chat.StopAsync(publicId, turn.TurnId, ct), disposed.Token);
            await RefreshAsync();
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
            refusal = new ChatNotice(ChatText.Refused(exception.Code), IsError: true);
        }
        catch (OperationCanceledException) when (disposed.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChatLog.Failed(Logger, exception.GetType().Name);
        }
        finally
        {
            stopping = false;
        }
    }

    private async Task StartOverAsync()
    {
        Reset(null);
        draft = string.Empty;
        sendKey = Guid.NewGuid();
        await ConversationChanged.InvokeAsync(null);
    }

    // A push can arrive while a read runs: the read runs once more afterwards, so nothing pushed is missed.
    private async Task RefreshAsync()
    {
        if (refreshing)
        {
            refreshAgain = true;
            return;
        }

        refreshing = true;
        try
        {
            do
            {
                refreshAgain = false;
                await ReadAsync();
            }
            while (refreshAgain && !disposed.IsCancellationRequested);
        }
        finally
        {
            refreshing = false;
        }
    }

    private async Task ReadAsync()
    {
        if (conversation is not { } publicId)
        {
            return;
        }

        try
        {
            for (var page = 0; page < MaxPagesPerRead; page++)
            {
                var after = lastSequence;
                var read = await Runner.RunAsync<ConversationReads, ConversationDto>((reads, ct) => reads.GetAsync(publicId, after, ct), disposed.Token);
                foreach (var message in read.Messages.Where(m => m.Sequence > lastSequence))
                {
                    lines.AddRange(ChatTranscript.Lines(message));
                    lastSequence = Math.Max(lastSequence, message.Sequence);
                }

                if (!read.MoreMessages)
                {
                    break;
                }
            }

            state = await Runner.RunAsync<ConversationReads, ChatStateDto>((reads, ct) => reads.GetChatStateAsync(publicId, ct), disposed.Token);
            Subscribe(state.ConversationId);
            ScheduleQueuedAlert();
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
            refusal = new ChatNotice(ChatText.Refused(exception.Code), IsError: true);
        }
        catch (OperationCanceledException) when (disposed.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChatLog.Failed(Logger, exception.GetType().Name);
            refusal = new ChatNotice("The conversation couldn't be read. Reload the page.", IsError: true);
        }
    }

    private void Subscribe(int conversationId)
    {
        if (subscribedTo == conversationId)
        {
            return;
        }

        subscription?.Dispose();
        subscribedTo = conversationId;
        subscription = Events.Subscribe(conversationId, () => _ = InvokeAsync(async () =>
        {
            await RefreshAsync();
            StateHasChanged();
        }));
    }

    // One re-render when a waiting message passes the alert time; nothing is read again for it.
    private void ScheduleQueuedAlert()
    {
        queuedAlert?.Dispose();
        queuedAlert = null;
        if (state?.LatestTurn is { Status: AgentTurnStatus.Queued } turn && turn.CreatedAtUtc + ChatText.QueuedAlertAfter - Time.GetUtcNow() is { } left && left > TimeSpan.Zero)
        {
            queuedAlert = Time.CreateTimer(_ => _ = InvokeAsync(StateHasChanged), null, left, Timeout.InfiniteTimeSpan);
        }
    }

    // The submit check links a finding to its message as #msg-<sequence>; a message shown as several lines gets one anchor.
    private static string? Anchor(HashSet<int> anchored, ChatLine line) =>
        anchored.Add(line.Sequence) ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"msg-{line.Sequence}") : null;
}
