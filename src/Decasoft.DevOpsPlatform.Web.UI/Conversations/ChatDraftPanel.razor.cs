using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

/// <summary>
/// The proposal panel beside the assistant's chat (docs/23 §13): the conversation's draft read from the database, read again whenever
/// the conversation changes, with <b>Confirm this resource</b> and <b>Save draft</b>, each sent with the draft version it showed.
/// </summary>
public sealed partial class ChatDraftPanel : IDisposable
{
    private ChatDraftPanelDto? shown;
    private Guid? loadedFor;
    private IDisposable? subscription;
    private int? subscribedTo;
    private (int ChangeRequestId, int DraftVersion)? saved;
    private string? error;
    private bool busy;
    private bool disposed;
    private int loads;

    [Parameter]
    public Guid? ConversationPublicId { get; set; }

    private bool TurnActive => shown?.TurnActive == true;

    [Inject]
    private IOperationRunner Runner { get; set; } = default!;

    [Inject]
    private IAgentConversationEvents Events { get; set; } = default!;

    [Inject]
    private ILogger<ChatDraftPanel> Logger { get; set; } = default!;

    public void Dispose()
    {
        disposed = true;
        subscription?.Dispose();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (ConversationPublicId == loadedFor)
        {
            return;
        }

        loadedFor = ConversationPublicId;
        shown = null;
        saved = null;
        error = null;
        Unsubscribe();
        await LoadAsync();
    }

    private string SavedLead((int ChangeRequestId, int DraftVersion) save) =>
        shown?.Draft.Request is { SavedAsRequestVersion: { } number } request && request.ChangeRequestId == save.ChangeRequestId && request.SavedDraftVersion == save.DraftVersion
            ? $"Saved as {Requests.RequestText.Version(number)}"
            : "Saved";

    private static string Provenance(string provenance) => provenance switch
    {
        "edited_by_requester" => "edited by you",
        "named_by_requester" => "you wrote this",
        "blueprint_default" => "blueprint default",
        "edited_by_approver" => "edited by an approver",
        _ => "filled by the assistant",
    };

    private async Task LoadAsync()
    {
        if (loadedFor is not { } publicId)
        {
            return;
        }

        var load = ++loads;
        try
        {
            var read = await Runner.RunAsync<ChatDraftViews, ChatDraftPanelDto>((s, ct) => s.GetAsync(publicId, ct), CancellationToken.None);
            if (load != loads || disposed || loadedFor != publicId)
            {
                return;
            }

            shown = read;
            Subscribe(read.ConversationId);
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
            error = DomainErrorTranslator.Translate(exception)?.Text ?? DomainErrorTranslator.Describe(exception.Code) ?? "The proposal couldn't be read. Reload the page to try again.";
        }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChatLog.Failed(Logger, exception.GetType().Name);
            error = "The proposal couldn't be read. Reload the page to try again.";
        }
    }

    private void Subscribe(int conversationId)
    {
        if (subscribedTo == conversationId)
        {
            return;
        }

        Unsubscribe();
        subscribedTo = conversationId;
        // Called on the publisher's thread: it must neither wait for this circuit nor touch the panel's state there.
        subscription = Events.Subscribe(conversationId, () => _ = InvokeAsync(async () =>
        {
            if (disposed || busy)
            {
                return;
            }

            await LoadAsync();
            StateHasChanged();
        }));
    }

    private void Unsubscribe()
    {
        subscription?.Dispose();
        subscription = null;
        subscribedTo = null;
    }

    private Task ConfirmAsync(DraftTargetState target)
    {
        if (loadedFor is not { } publicId || shown is null)
        {
            return Task.CompletedTask;
        }

        var command = new ConfirmDraftTargetCommand(publicId, shown.Draft.DraftVersion, target.ResourceRef);
        return ActAsync(() => Runner.RunAsync<ChatDraftViews>((s, ct) => s.ConfirmTargetAsync(command, ct), CancellationToken.None));
    }

    private Task SaveDraftAsync()
    {
        if (loadedFor is not { } publicId || shown is null)
        {
            return Task.CompletedTask;
        }

        var command = new SaveDraftCommand(publicId, shown.Draft.DraftVersion);
        return ActAsync(async () => saved = (await Runner.RunAsync<ChatDraftViews, int>((s, ct) => s.SaveDraftAsync(command, ct), CancellationToken.None), command.DraftVersion));
    }

    private async Task ActAsync(Func<Task> action)
    {
        busy = true;
        error = null;
        try
        {
            await action();
            await LoadAsync();
        }
        catch (DomainException exception)
        {
            ChatLog.Refused(Logger, exception.Code);
            error = DomainErrorTranslator.Translate(exception)?.Text ?? DomainErrorTranslator.Describe(exception.Code) ?? "The proposal couldn't be changed. Reload the page to try again.";
        }
#pragma warning disable CA1031 // An exception escaping a handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            ChatLog.Failed(Logger, exception.GetType().Name);
            error = "The proposal couldn't be changed. Reload the page to try again.";
        }
        finally
        {
            busy = false;
        }
    }
}
