using System.Globalization;
using System.Web;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Web.UI.Time;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// One request as its requester and its approvers see it: the docs/23 §13 proposal panel built from the database, with the
/// preview, the scripts, the history and the actions the reader may take. The server decides every action again. The page
/// reads the request again when this process says it changed or its preview finished (docs/17 "Dependency injection").
/// </summary>
public partial class RequestDetail
{
    // The fallback for a preview run by another process, which this process never hears of.
    private static readonly TimeSpan PreviewCheckInterval = TimeSpan.FromSeconds(30);

    private static readonly PlatformRunAccess NoRun = new(ExecutionOn: false, MayRun: false);

    private ChangeRequestPageDto? page;
    private int shownRequestId;
    private int loads;
    private bool notFound;
    private bool stale;
    private bool busy;
    private bool heardWhileBusy;
    private bool editing;
    private bool disposed;
    private bool dialogShown;
    private bool canDecide;
    private PlatformRunAccess runAccess = NoRun;
    private RequestRunPanel? runPanel;
    private bool previewCheckRunning;
    private string? loadError;
    private string? commandError;
    private string? notice;
    private UserMessage? blocked;
    private RequestFieldValues? editValues;
    private Unpreviewed? unpreviewed;
    private IDisposable? eventSubscription;
    private ITimer? previewCheck;
    private int? checkedPreviewRunId;

    [Parameter, EditorRequired]
    public int ChangeRequestId { get; set; }

    /// <summary>The page is this request's own: its title is the page's h1. False inside the approval inbox.</summary>
    [Parameter]
    public bool Standalone { get; set; } = true;

    /// <summary>A command changed the request: the inbox reads its list again.</summary>
    [Parameter]
    public EventCallback Changed { get; set; }

    // Set by the web host on the way back from a step-up verification (StepUpLink). Read from the address, not with
    // [SupplyParameterFromQuery]: the inbox creates this child during a query change, and the provider fails that navigation (DOP-232).
    private string? StepUpOutcome => HttpUtility.ParseQueryString(new Uri(Navigation.Uri).Query)[StepUpLink.OutcomeParameter];

    private ApprovalStepUp StepUp => field ??= new(Navigation);

    private bool PreviewPending => page?.LatestPreview is { Status: PreviewRunStatus.Queued or PreviewRunStatus.Running };

    private bool MayApprove =>
        canDecide && page is { IsMine: false, ApprovedLatest: false, Request.Summary.Status: ChangeRequestStatus.Submitted };

    private bool PreviewSucceeded =>
        page is { LatestPreview: { Status: PreviewRunStatus.Succeeded } preview } && preview.BundleHash == page.Request.Versions[^1].BundleHash;

    // docs/07 §4: only the approved version's scripts leave the platform; before that they are read here.
    private RequestScriptDto? Downloadable =>
        page is { Request.Summary: { Status: ChangeRequestStatus.Approved } request, Deployment.Script: { } script } && script.VersionNumber == request.VersionCount
            ? script
            : null;

    private DetailView View
    {
        get
        {
            var request = page!.Request.Summary;
            var title = RequestText.Title(page.Blueprint?.Title, page.InstanceName, request.StackName);
            return new DetailView(RequestText.Code(request.ChangeRequestId), title, RequestText.Status(request.Status, request.AwaitingSecondApproval),
                RequestDetailText.ProductionLine(page), RequestDetailText.SupersededLine(page.Request.Versions));
        }
    }

    // Where Submit would be, the requester's draft says why it isn't there yet; nobody else submits.
    private string? SubmitHint => page is { IsMine: true, Request.Summary.Status: ChangeRequestStatus.Draft } && !PreviewSucceeded
        ? page.LatestPreview?.Status switch
        {
            PreviewRunStatus.Failed when AzureErrorCodes.IsNameTaken(page.LatestPreview.AzureErrorCode) =>
                "Submit for approval becomes available once a preview succeeds. The name can't change in a request: cancel it and start a new request with a different name.",
            PreviewRunStatus.Failed when FixInParameters =>
                "Submit for approval becomes available once a preview succeeds. Fix the cause in the preview below with Edit parameters, which saves a new version and previews it.",
            PreviewRunStatus.Failed when AzureRefusalText.IsMissingPermission(page.LatestPreview.AzureErrorCode) =>
                "Submit for approval becomes available once a preview succeeds. An Admin must grant the access the preview below names, then use Preview again.",
            PreviewRunStatus.Failed when page.LatestPreview.FailureCode == PreviewFailureCodes.IdentityUnavailable =>
                "Submit for approval becomes available once a preview succeeds. The preview couldn't sign in to Azure: use Preview again later.",
            PreviewRunStatus.Failed => "Submit for approval becomes available once a preview succeeds. Use Preview again.",
            PreviewRunStatus.NotFinished => "The preview didn't finish. Use Preview again.",
            _ => null,
        }
        : null;

    // A refusal a new version can fix; a missing permission, a taken name (the request keeps it) or an unreachable Azure is not.
    private bool FixInParameters => page is { IsMine: true, Request.Summary.Status: ChangeRequestStatus.Draft, LatestPreview: { Status: PreviewRunStatus.Failed } failed }
        && failed.FailureCode is PreviewFailureCodes.AzureError or PreviewFailureCodes.BundleChanged
        && !AzureErrorCodes.IsNameTaken(failed.AzureErrorCode)
        && !AzureRefusalText.IsMissingPermission(failed.AzureErrorCode);

    private List<RenderFragment> Actions
    {
        get
        {
            var actions = new List<RenderFragment>();
            if (page is null)
            {
                return actions;
            }

            var request = page.Request.Summary;
            var open = ChangeRequest.OpenStatuses.Contains(request.Status);
            if (MayApprove)
            {
                actions.Add(Button($"Approve {RequestText.Version(request.VersionCount)}", ButtonAppearance.Primary, ApproveAsync, TestIds.RequestApprove));
                actions.Add(Button("Reject", ButtonAppearance.Outline, RejectAsync, TestIds.RequestReject));
            }

            if (page.IsMine && request.Status == ChangeRequestStatus.Draft && PreviewSucceeded && SubmitAction is { } submit)
            {
                actions.Add(submit);
                if (SubmitCheckStatus is { } waiting)
                {
                    actions.Add(waiting);
                }
            }
            else if (page.IsMine && request.Status == ChangeRequestStatus.Draft && PreviewPending)
            {
                actions.Add(SubmitPending(request.VersionCount));
            }

            if (page.IsMine && open && page.Blueprint is not null && page.Target is not null && !editing)
            {
                actions.Add(Button("Edit parameters", FixInParameters ? ButtonAppearance.Primary : ButtonAppearance.Default, StartEditing, TestIds.RequestEditParameters));
            }

            if (MayCreateV2)
            {
                actions.Add(Button("Create v2 with the assistant", ButtonAppearance.Default, CreateV2Async, TestIds.RequestCreateV2));
            }

            if (page.IsMine && open && !PreviewPending && !PreviewSucceeded && unpreviewed is null && page.Deployment is { Values.Count: > 0, BlueprintKey.Length: > 0 })
            {
                actions.Add(Button("Preview again", ButtonAppearance.Default, PreviewAgainAsync, TestIds.RequestPreviewAgain));
            }

            if (open && page.IsMine)
            {
                actions.Add(Button("Cancel request", ButtonAppearance.Subtle, CancelAsync, TestIds.RequestCancel));
            }

            return actions;
        }
    }

    // Before the first load: a change committed while it reads is read again, and the load counter drops the older answer.
    protected override void OnInitialized() => eventSubscription = RequestEvents.Subscribe(OnRequestEvent);

    protected override async Task OnInitializedAsync()
    {
        try
        {
            canDecide = await Runner.RunAsync<ChangeRequestApprovals, bool>((s, ct) => s.GetDecisionAccessAsync(ct), CancellationToken.None);
        }
#pragma warning disable CA1031 // The page's own read reports a refusal; without this answer it only hides Approve and Reject.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
            canDecide = false;
        }

        try
        {
            chatOffered = await Runner.RunAsync<AgentChatOffers, ChatOffer>((s, ct) => Task.FromResult(s.Get()), CancellationToken.None) is ChatOffer.Available;
        }
#pragma warning disable CA1031 // Without this answer the page only hides Create v2 with the assistant.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (ChangeRequestId != shownRequestId)
        {
            shownRequestId = ChangeRequestId;
            page = null;
            notFound = false;
            loadError = null;
            commandError = StepUp.StartRequest(StepUpOutcome);
            notice = null;
            stale = false;
            editing = false;
            unpreviewed = null;
            check = null;
            checkReadFailed = false;
            approverCheck = null;
            approverCheckReadFailed = false;
            StopListeningToCheck();
            await LoadAsync();
            StepUp.Loaded();
        }
    }

    // Everything loaded so far was mapped in UTC.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && await TimeZone.ReadAfterFirstRenderAsync(errorType => RequestsLog.TimeZoneReadFailed(Logger, errorType)) && !disposed)
        {
            StateHasChanged();
        }

        // focus() also scrolls the editor into view, as it isn't told to prevent scrolling.
        if (focusEditor && editing && !disposed)
        {
            focusEditor = false;
            try
            {
                await editor.FocusAsync(preventScroll: false);
            }
            catch (JSDisconnectedException)
            {
                // The page closed before the editor could take focus.
            }
        }

        // Back from the verification Approve or Run asked for: the person confirms again what the page now shows. A request
        // offers one of the two at a time: Approve while submitted, Run once approved.
        if (StepUp.TakeResume() && !busy && !dialogShown && blocked is null && !disposed)
        {
            if (MayApprove)
            {
                await ApproveAsync(resumed: true);
            }
            else if (runAccess.MayRun && runPanel is not null)
            {
                await runPanel.OpenRunAsync(resumed: true);
            }
        }
    }

    public void Dispose()
    {
        disposed = true;
        eventSubscription?.Dispose();
        StopListeningToCheck();
        StopPreviewCheck();
        GC.SuppressFinalize(this);
    }

    // Called on the publisher's thread: it must neither wait for this circuit nor touch the page's state there.
    private void OnRequestEvent(RequestEvent requestEvent) => _ = InvokeAsync(() => HearAsync(requestEvent));

    private async Task HearAsync(RequestEvent requestEvent)
    {
        if (disposed || blocked is not null || requestEvent.ChangeRequestId != shownRequestId
            || (requestEvent is { Kind: RequestEventKind.RequestChanged, Version: { } version } && page is not null && version <= page.Request.Summary.Version))
        {
            return;
        }

        await ReadAgainAsync();
    }

    // Never under an open dialog, which confirms what it showed: the bar offers the reload instead.
    private async Task ReadAgainAsync()
    {
        if (busy)
        {
            heardWhileBusy = true;
            return;
        }

        if (dialogShown)
        {
            stale = true;
        }
        else
        {
            await LoadAsync();
        }

        if (!disposed)
        {
            StateHasChanged();
        }
    }

    // Without this answer the page only hides Run and the platform run's line; the command checks everything again.
    private async Task<PlatformRunAccess> ReadRunAccessAsync(int requestId)
    {
        try
        {
            return await Runner.RunAsync<ChangeRequestPlatformRuns, PlatformRunAccess>((s, ct) => s.GetAccessAsync(requestId, ct), CancellationToken.None);
        }
#pragma warning disable CA1031 // The page's own read reports a refusal; without this answer it only hides Run.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
            return NoRun;
        }
    }

    private async Task LoadAsync()
    {
        var requestId = ChangeRequestId;
        var load = ++loads;
        try
        {
            var read = await Runner.RunAsync<ChangeRequestViews, ChangeRequestPageDto>((s, ct) => s.GetPageAsync(requestId, ct), CancellationToken.None);
            var access = read.Request.Summary.Status is ChangeRequestStatus.Approved or ChangeRequestStatus.Run or ChangeRequestStatus.Failed
                ? await ReadRunAccessAsync(requestId) : NoRun;
            if (load != loads || disposed)
            {
                return;
            }

            page = read;
            runAccess = access;
            notFound = false;
            loadError = null;
            if (unpreviewed is { } waiting && read.Request.Summary.VersionCount != waiting.VersionNumber)
            {
                unpreviewed = null;
            }

            await LoadCheckAsync();
        }
        catch (DomainException exception) when (exception.Code == ChangeRequestErrorCodes.NotFound)
        {
            RequestsLog.Refused(Logger, exception.Code);
            page = null;
            notFound = true;
        }
        catch (DomainException exception) when (DomainErrorTranslator.Translate(exception) is { } message)
        {
            RequestsLog.Refused(Logger, exception.Code);
            Block(message);
        }
#pragma warning disable CA1031 // An exception escaping a lifecycle method or handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
            if (page is null)
            {
                loadError = "The request couldn't be loaded. Try again in a moment.";
            }
        }

        FollowPendingPreview();
    }

    // Only the requester's own preview: the page that queued it, or the one New request opened, waits for it.
    private void FollowPendingPreview()
    {
        if (disposed || blocked is not null || page is not { IsMine: true, LatestPreview: { Status: PreviewRunStatus.Queued or PreviewRunStatus.Running } pending }
            || Time.GetUtcNow() >= pending.ExpiresAtUtc)
        {
            StopPreviewCheck();
            return;
        }

        if (checkedPreviewRunId == pending.PreviewRunId && previewCheck is not null)
        {
            return;
        }

        StopPreviewCheck();
        checkedPreviewRunId = pending.PreviewRunId;
        previewCheck = Time.CreateTimer(_ => InvokeAsync(() => CheckPreviewAsync(pending)), null, PreviewCheckInterval, PreviewCheckInterval);
    }

    private void StopPreviewCheck()
    {
        previewCheck?.Dispose();
        previewCheck = null;
        checkedPreviewRunId = null;
    }

    private async Task CheckPreviewAsync(PreviewRunDto pending)
    {
        if (disposed || blocked is not null || previewCheckRunning || checkedPreviewRunId != pending.PreviewRunId)
        {
            return;
        }

        previewCheckRunning = true;
        try
        {
            // Past its expiry the run reads as not finished: one last read shows that, and the checks stop.
            var finished = Time.GetUtcNow() >= pending.ExpiresAtUtc;
            if (!finished)
            {
                var latest = await Runner.RunAsync<RequestPreviews, PreviewRunDto?>((s, ct) => s.GetLatestAsync(pending.ChangeRequestId, pending.VersionNumber, ct), CancellationToken.None);
                finished = latest is not { Status: PreviewRunStatus.Queued or PreviewRunStatus.Running } || latest.PreviewRunId != pending.PreviewRunId;
            }

            if (finished && !disposed && checkedPreviewRunId == pending.PreviewRunId)
            {
                StopPreviewCheck();
                await ReadAgainAsync();
            }
        }
#pragma warning disable CA1031 // Nobody awaits a timer's work: an exception escaping it would go unobserved, or end the circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
        }
        finally
        {
            previewCheckRunning = false;
        }
    }

    private async Task ReloadAsync()
    {
        stale = false;
        commandError = null;
        notice = null;
        editing = false;
        await LoadAsync();
    }

    private Task SubmitAsync()
    {
        var changeRequestId = ChangeRequestId;
        var expectedVersion = page!.Request.Summary.Version;
        return SendAsync(
            () => Runner.RunAsync<ChangeRequestDrafts>((s, ct) => s.SubmitAsync(new ChangeRequestStepCommand(Guid.NewGuid(), changeRequestId, expectedVersion), ct), CancellationToken.None),
            "Submitted for approval.");
    }

    private Task ApproveAsync() => ApproveAsync(resumed: false);

    /// <param name="resumed">The approver is back from Microsoft after this approval asked for a verification (DOP-43); the server checks it.</param>
    private Task ApproveAsync(bool resumed)
    {
        var changeRequestId = ChangeRequestId;
        var request = page!.Request.Summary;
        var version = request.VersionCount;
        var bundleHash = page.Request.Versions[^1].BundleHash;
        var expectedVersion = request.Version;
        var production = page.Target?.IsProduction == true;
        return OpenDialogAsync($"Approve {RequestText.Version(version)}", new RequestDialogForm
        {
            Title = $"Approve {RequestText.Code(changeRequestId)} {RequestText.Version(version)}",
            Message = $"{RequestDetailText.Approval(production, request.AwaitingSecondApproval, version)} {(resumed ? ApprovalStepUp.Back : ApprovalStepUp.FirstAsk)}",
            SaveAsync = _ =>
            {
                var command = new DecideRequestCommand(Guid.NewGuid(), changeRequestId, expectedVersion, bundleHash);
                StepUp.Begin(command);
                return DecideAsync(
                    () => Runner.RunAsync<ChangeRequestApprovals>((s, ct) => s.ApproveAsync(command, ct), CancellationToken.None),
                    production && !request.AwaitingSecondApproval ? "Approved. It waits for a second approver." : "Approved.");
            },
        });
    }

    private Task RejectAsync()
    {
        var changeRequestId = ChangeRequestId;
        var request = page!.Request.Summary;
        var bundleHash = page.Request.Versions[^1].BundleHash;
        var expectedVersion = request.Version;
        return OpenDialogAsync("Reject request", new RequestDialogForm
        {
            Title = $"Reject {RequestText.Code(changeRequestId)}",
            Message = "The request closes. The requester sees your reason and can start a new request.",
            ReasonLabel = "Reason",
            SaveAsync = reason => DecideAsync(() => Runner.RunAsync<ChangeRequestApprovals>(
                (s, ct) => s.RejectAsync(new DecideRequestCommand(Guid.NewGuid(), changeRequestId, expectedVersion, bundleHash, reason), ct), CancellationToken.None),
                "Rejected."),
        });
    }

    private Task CancelAsync()
    {
        var changeRequestId = ChangeRequestId;
        var expectedVersion = page!.Request.Summary.Version;
        return OpenDialogAsync("Cancel request", new RequestDialogForm
        {
            Title = $"Cancel {RequestText.Code(changeRequestId)}",
            Message = "The request closes and frees its instance for a new request. Its history stays.",
            SaveAsync = _ => DecideAsync(() => Runner.RunAsync<ChangeRequestDrafts>(
                (s, ct) => s.CancelAsync(new ChangeRequestStepCommand(Guid.NewGuid(), changeRequestId, expectedVersion), ct), CancellationToken.None),
                "Cancelled."),
        }, secondary: "Keep request");
    }

    private async Task DownloadAsync()
    {
        if (busy || Downloadable is not { } script)
        {
            return;
        }

        var changeRequestId = ChangeRequestId;
        var version = script.VersionNumber;
        var bundleHash = script.BundleHash;
        string? token = null;
        var prepared = await SendAsync(
            async () => token = await Runner.RunAsync<ChangeRequestDownloads, string>((s, ct) => s.PrepareDownloadAsync(changeRequestId, version, bundleHash, ct), CancellationToken.None),
            notice: null,
            reload: false,
            changesRequest: false);
        if (prepared && token is not null)
        {
            // A full navigation: the router would take the download's URL for a page.
            Navigation.NavigateTo(
                string.Create(CultureInfo.InvariantCulture, $"/requests/{changeRequestId}/download?token={Uri.EscapeDataString(token)}"), forceLoad: true);
        }
    }

    private ElementReference editor;
    private bool focusEditor;

    private bool KeepsValues => page?.Deployment is { Values.Count: > 0 };

    private Task StartEditing()
    {
        if (page?.Blueprint is { } blueprint)
        {
            editValues = new RequestFieldValues(blueprint, page.Deployment?.Values, page.InstanceName);
            editing = true;
            focusEditor = true;
            notice = null;
        }

        return Task.CompletedTask;
    }

    private void StopEditing()
    {
        editing = false;
        editValues = null;
    }

    private async Task SaveVersionAsync()
    {
        if (busy || page is not { Target: { } target, Blueprint: { } blueprint } || editValues is null || !editValues.Validate())
        {
            return;
        }

        var inputs = Inputs(target, blueprint.Key, blueprint.Version, editValues.Values);
        var command = new AddRequestVersionCommand(Guid.NewGuid(), ChangeRequestId, page.Request.Summary.Version);
        var settings = BlueprintRegistry.StackSettingsFor(blueprint.Key, blueprint.Version);
        var added = 0;
        var saved = await SendAsync(
            async () => added = await Runner.RunAsync<ChangeRequestDrafts, int>((s, ct) => s.AddVersionAsync(command, inputs, settings, ct), CancellationToken.None),
            notice: null,
            reload: false);
        if (!saved)
        {
            return;
        }

        editing = false;
        editValues = null;
        unpreviewed = new Unpreviewed(added, inputs);
        await QueuePreviewAsync($"Version {added} saved. Previewing it now.");
    }

    private Task RetryPreviewAsync() => QueuePreviewAsync("Previewing it now.");

    private Task PreviewAgainAsync()
    {
        if (page is not { Target: { } target, Deployment: { } deployment })
        {
            return Task.CompletedTask;
        }

        unpreviewed = new Unpreviewed(page.Request.Summary.VersionCount, Inputs(target, deployment.BlueprintKey, deployment.BlueprintVersion, deployment.Values));
        return QueuePreviewAsync("Previewing it again.");
    }

    private async Task QueuePreviewAsync(string done)
    {
        if (unpreviewed is not { } waiting)
        {
            return;
        }

        var command = new QueuePreviewCommand(ChangeRequestId, waiting.VersionNumber, Guid.NewGuid());
        var settings = BlueprintRegistry.StackSettingsFor(waiting.Inputs.BlueprintKey, waiting.Inputs.BlueprintVersion);
        if (await SendAsync(() => Runner.RunAsync<RequestPreviews, int>((s, ct) => s.QueueAsync(command, waiting.Inputs, settings, ct), CancellationToken.None), done))
        {
            unpreviewed = null;
        }
        else
        {
            await LoadAsync();
        }
    }

    private DeploymentInputs Inputs(RequestTargetDto target, string blueprintKey, int blueprintVersion, IReadOnlyDictionary<string, string?> values) =>
        new(
            blueprintKey,
            blueprintVersion,
            target.ProjectKey,
            target.EnvironmentId,
            target.EnvironmentName,
            ResourceGroupScope.Create(target.SubscriptionId, target.ResourceGroup),
            ChangeRequestId,
            new Dictionary<string, string?>(values, StringComparer.Ordinal));

    // A dialog's command: a refusal the dialog can explain stays in it; a stale page or a blocked user closes it for the page's bar.
    private async Task<string?> DecideAsync(Func<Task> command, string done)
    {
        var error = await CommandAsync(command, done, reload: true, changesRequest: true);
        return error is { InDialog: true } ? error.Text : null;
    }

    // As above, for a command whose answer says what happened.
    private async Task<string?> DecideAsync(Func<Task<string>> command)
    {
        string? answered = null;
        var error = await CommandAsync(async () => answered = await command(), null, reload: true, changesRequest: true, () => answered);
        return error is { InDialog: true } ? error.Text : null;
    }

    private async Task<bool> SendAsync(Func<Task> command, string? notice, bool reload = true, bool changesRequest = true)
    {
        var error = await CommandAsync(command, notice, reload, changesRequest);
        if (error is { InDialog: true })
        {
            commandError = error.Text;
        }

        return error is null;
    }

    private async Task<CommandError?> CommandAsync(Func<Task> command, string? done, bool reload, bool changesRequest, Func<string?>? answered = null)
    {
        busy = true;
        commandError = null;
        StepUp.ClearVerifyAgain();
        notice = null;
        CommandError? error = null;
        try
        {
            await command();
            notice = answered is null ? done : answered();
            if (reload)
            {
                heardWhileBusy = false;
                await LoadAsync();
            }

            if (changesRequest)
            {
                await Changed.InvokeAsync();
            }
        }
        catch (DomainException exception) when (exception.Code is AuthErrorCodes.SessionEnded or AuthErrorCodes.AccountRevoked)
        {
            RequestsLog.Refused(Logger, exception.Code);
            Block(DomainErrorTranslator.Translate(exception)!);
            error = new CommandError(string.Empty, InDialog: false);
        }
        catch (DomainException exception) when (DomainErrorTranslator.IsStale(exception.Code))
        {
            RequestsLog.Refused(Logger, exception.Code);
            stale = true;
            error = new CommandError(DomainErrorTranslator.ChangedElsewhere, InDialog: false);
        }
        catch (DomainException exception) when (StepUp.TryHandle(exception.Code))
        {
            RequestsLog.Refused(Logger, exception.Code);
            commandError = StepUp.VerifyAgainPath is null ? null : DomainErrorTranslator.Describe(exception.Code);
            error = new CommandError(string.Empty, InDialog: false);
        }
        catch (DomainException exception)
        {
            RequestsLog.Refused(Logger, exception.Code);
            error = new CommandError(
                DomainErrorTranslator.Describe(exception.Code) ?? DomainErrorTranslator.Translate(exception)?.Text ?? "The change couldn't be saved. Try again in a moment.",
                InDialog: true);
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.ChangeFailed(Logger, exception.GetType().Name);
            error = new CommandError("The change couldn't be saved. Try again in a moment.", InDialog: true);
        }
        finally
        {
            busy = false;
            StepUp.End();
        }

        // What this process said while the command ran: the command's own reload may have read before it committed.
        if (heardWhileBusy && blocked is null)
        {
            heardWhileBusy = false;
            await LoadAsync();
        }

        StateHasChanged();
        return error;
    }

    // As the Projects page: Fluent shows the dialog a render and a JS call later, so a second click must not open another.
    private async Task OpenDialogAsync(string primary, RequestDialogForm form, string secondary = "Cancel")
    {
        if (dialogShown || busy)
        {
            return;
        }

        dialogShown = true;
        try
        {
            await Dialogs.ShowDialogAsync<RequestDialog>(options =>
            {
                options.Modal = true;
                options.Parameters.Add(nameof(RequestDialog.Form), form);
                options.Footer.PrimaryAction.Label = primary;
                options.Footer.SecondaryAction.Label = secondary;
                // A confirmation starts with focus on the dialog: the Enter that opened it, pressed again, must not confirm it.
                if (form.ReasonLabel is null)
                {
                    options.Footer.PrimaryAction.ShortCut = null;
                }
            });
        }
        finally
        {
            dialogShown = false;
        }
    }

    // Nothing read before the refusal stays on screen.
    private void Block(UserMessage message)
    {
        blocked = message;
        page = null;
        commandError = null;
        notice = null;
        check = null;
        StopListeningToCheck();
        StopPreviewCheck();
    }

    private string Label(string name) =>
        page?.Blueprint?.Fields.FirstOrDefault(field => field.Name == name) is { } field ? RequestFieldValues.Label(field) : name;

    private sealed record DetailView(string Code, string Title, RequestBadge Status, string? ProductionLine, string? SupersededLine);

    private sealed record Unpreviewed(int VersionNumber, DeploymentInputs Inputs);

    private sealed record CommandError(string Text, bool InDialog);
}
