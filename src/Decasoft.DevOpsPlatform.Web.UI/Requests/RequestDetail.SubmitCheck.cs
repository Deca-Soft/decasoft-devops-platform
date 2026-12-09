using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// The submit check of the requester's own assistant draft (docs/23 §13): Submit starts it, the page follows the chain on the
/// draft's conversations while it runs, and Submit itself waits until its findings are answered.
/// </summary>
public partial class RequestDetail
{
    private readonly Dictionary<int, IDisposable> checkSubscriptions = [];
    private SubmitCheckDto? check;
    private bool checkReadFailed;
    private ApproverCheckDto? approverCheck;
    private bool approverCheckReadFailed;
    private int checkLoads;

    private bool IsAssistantDraft =>
        page is { IsMine: true, Request.Summary: { Status: ChangeRequestStatus.Draft, Origin: ChangeRequestOrigin.Assistant } };

    private RenderFragment? SubmitAction => !IsAssistantDraft
        ? Button("Submit for approval", ButtonAppearance.Primary, SubmitAsync, TestIds.RequestSubmit)
        : check switch
        {
            null => null,
            { State: SubmitCheckState.NotStarted } => Button("Submit for approval", ButtonAppearance.Primary, StartCheckAsync, TestIds.RequestSubmit),
            { State: SubmitCheckState.Finished, CanSubmit: true } => Button("Submit for approval", ButtonAppearance.Primary, SubmitAsync, TestIds.RequestSubmit),
            _ => Button("Submit for approval", ButtonAppearance.Primary, SubmitAsync, TestIds.RequestSubmit, disabled: true),
        };

    // Shown in exactly the states that disable Submit above, so the two never disagree.
    private RenderFragment? SubmitCheckStatus => !IsAssistantDraft
        ? null
        : check switch
        {
            { State: SubmitCheckState.Running } => CheckRunningStatus,
            { State: SubmitCheckState.Finished, CanSubmit: false } finished => CheckMissingStatus(SubmitCheckWording.WhatSubmitWaitsFor(finished)),
            _ => null,
        };

    // The action bar announces the requester's preview and check on a draft, so the panels below stay silent: one live region per status.
    private bool StatusInActionBar => page is { IsMine: true, Request.Summary.Status: ChangeRequestStatus.Draft };

    private string CheckAnchor => $"{Navigation.ToBaseRelativePath(Navigation.Uri).Split('#')[0]}#{SubmitCheckWording.Anchor}";

    private async Task LoadCheckAsync()
    {
        if (canDecide && page is { IsMine: false, Request.Summary: { Status: ChangeRequestStatus.Submitted, Origin: ChangeRequestOrigin.Assistant } })
        {
            await OpenForReviewAsync();
            check = null;
            checkReadFailed = false;
            await LoadApproverCheckAsync();
            return;
        }

        approverCheck = null;
        approverCheckReadFailed = false;
        if (!IsAssistantDraft || !PreviewSucceeded)
        {
            check = null;
            checkReadFailed = false;
            StopListeningToCheck();
            return;
        }

        var requestId = ChangeRequestId;
        // A step that ended before the page started listening is read once more after it starts.
        for (var round = 0; round < 2; round++)
        {
            var load = ++checkLoads;
            try
            {
                var read = await Runner.RunAsync<SubmitCheckViews, SubmitCheckDto>((s, ct) => s.GetAsync(requestId, ct), CancellationToken.None);
                if (load != checkLoads || disposed)
                {
                    return;
                }

                check = read;
                checkReadFailed = false;
            }
            catch (DomainException exception) when (DomainErrorTranslator.Translate(exception) is { } message)
            {
                RequestsLog.Refused(Logger, exception.Code);
                Block(message);
                return;
            }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or handler would end the user's circuit.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                RequestsLog.LoadFailed(Logger, exception.GetType().Name);
                check = null;
                checkReadFailed = true;
                StopListeningToCheck();
                return;
            }

            if (!ListenToCheck(check.State == SubmitCheckState.Running, check.ConversationIds))
            {
                return;
            }
        }
    }

    private async Task LoadApproverCheckAsync()
    {
        var requestId = ChangeRequestId;
        for (var round = 0; round < 2; round++)
        {
            var load = ++checkLoads;
            try
            {
                var read = await Runner.RunAsync<ApproverCheckViews, ApproverCheckDto?>((s, ct) => s.GetAsync(requestId, ct), CancellationToken.None);
                if (load != checkLoads || disposed)
                {
                    return;
                }

                approverCheck = read;
                approverCheckReadFailed = false;
            }
            catch (DomainException exception) when (DomainErrorTranslator.Translate(exception) is { } message)
            {
                RequestsLog.Refused(Logger, exception.Code);
                Block(message);
                return;
            }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or handler would end the user's circuit.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                RequestsLog.LoadFailed(Logger, exception.GetType().Name);
                approverCheck = null;
                approverCheckReadFailed = true;
                StopListeningToCheck();
                return;
            }

            if (!ListenToCheck(approverCheck is { Running: true }, approverCheck?.ConversationIds ?? []))
            {
                return;
            }
        }
    }

    /// <returns>Whether a conversation was added: the page then reads the check once more.</returns>
    private bool ListenToCheck(bool running, IReadOnlyList<int> conversationIds)
    {
        if (!running)
        {
            StopListeningToCheck();
            return false;
        }

        var added = false;
        foreach (var conversationId in conversationIds.Where(id => !checkSubscriptions.ContainsKey(id)))
        {
            checkSubscriptions[conversationId] = ChatEvents.Subscribe(conversationId, OnCheckEvent);
            added = true;
        }

        return added;
    }

    private void StopListeningToCheck()
    {
        foreach (var subscription in checkSubscriptions.Values)
        {
            subscription.Dispose();
        }

        checkSubscriptions.Clear();
    }

    // Called on the publisher's thread: it must neither wait for this circuit nor touch the page's state there.
    private void OnCheckEvent() => _ = InvokeAsync(HearCheckAsync);

    private async Task HearCheckAsync()
    {
        if (disposed || blocked is not null || (check is not { State: SubmitCheckState.Running } && approverCheck is not { Running: true }))
        {
            return;
        }

        if (busy)
        {
            heardWhileBusy = true;
            return;
        }

        await LoadCheckAsync();
        if (!disposed)
        {
            StateHasChanged();
        }
    }

    private Task StartCheckAsync()
    {
        var command = new StartSubmitCheckCommand(Guid.NewGuid(), ChangeRequestId);
        return SendAsync(() => Runner.RunAsync<SubmitCheckViews, SubmitCheckStarted>((s, ct) => s.StartAsync(command, ct), CancellationToken.None), notice: null, changesRequest: false);
    }

    // An approver opening a submitted assistant draft starts the approver-side review (docs/23 §4.4); the page still shows if it can't.
    private async Task OpenForReviewAsync()
    {
        var command = new OpenForReviewCommand(Guid.NewGuid(), ChangeRequestId);
        try
        {
            await Runner.RunAsync<SubmitCheckViews, SubmitCheckStarted?>((s, ct) => s.OpenForReviewAsync(command, ct), CancellationToken.None);
        }
        catch (DomainException exception)
        {
            RequestsLog.Refused(Logger, exception.Code);
        }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
        }
    }
}
