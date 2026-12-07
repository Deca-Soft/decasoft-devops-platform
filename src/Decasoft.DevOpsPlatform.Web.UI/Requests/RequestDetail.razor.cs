using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>
/// One request as its requester and its approvers see it: the docs/23 §13 proposal panel built from the database, with the
/// preview, the scripts, the history and the actions the reader may take. The server decides every action again.
/// </summary>
public partial class RequestDetail
{
    // While a preview of the shown version waits or runs: no push reaches the page when the preview job finishes.
    private static readonly TimeSpan PreviewCheckInterval = TimeSpan.FromSeconds(5);

    private ChangeRequestPageDto? page;
    private int shownRequestId;
    private int loads;
    private bool notFound;
    private bool stale;
    private bool busy;
    private bool editing;
    private bool disposed;
    private bool dialogShown;
    private bool canDecide;
    private string? loadError;
    private string? commandError;
    private string? notice;
    private UserMessage? blocked;
    private RequestFieldValues? editValues;
    private Unpreviewed? unpreviewed;
    private Guid downloadKey = Guid.NewGuid();
    private ITimer? previewCheck;

    [Parameter, EditorRequired]
    public int ChangeRequestId { get; set; }

    /// <summary>The page is this request's own: its title is the page's h1. False inside the approval inbox.</summary>
    [Parameter]
    public bool Standalone { get; set; } = true;

    /// <summary>A command changed the request: the inbox reads its list again.</summary>
    [Parameter]
    public EventCallback Changed { get; set; }

    private string DownloadHref => string.Create(CultureInfo.InvariantCulture, $"/requests/{ChangeRequestId}/download?key={downloadKey:D}");

    private bool PreviewPending => page?.LatestPreview is { Status: PreviewRunStatus.Queued or PreviewRunStatus.Running };

    private bool PreviewSucceeded =>
        page is { LatestPreview: { Status: PreviewRunStatus.Succeeded } preview } && preview.BundleHash == page.Request.Versions[^1].BundleHash;

    private DetailView View
    {
        get
        {
            var request = page!.Request.Summary;
            var title = RequestText.Title(page.Blueprint?.Title, page.InstanceName, request.StackName);
            return new DetailView(RequestText.Code(request.ChangeRequestId), title, RequestText.Status(request.Status, request.AwaitingSecondApproval), ProductionLine(), SupersededLine());
        }
    }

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
            if (canDecide && !page.IsMine && request.Status == ChangeRequestStatus.Submitted && !page.ApprovedLatest)
            {
                actions.Add(Button($"Approve {RequestText.Version(request.VersionCount)}", ButtonAppearance.Primary, ApproveAsync, TestIds.RequestApprove));
                actions.Add(Button("Reject", ButtonAppearance.Outline, RejectAsync, TestIds.RequestReject));
            }

            if (page.IsMine && request.Status == ChangeRequestStatus.Draft && PreviewSucceeded)
            {
                actions.Add(Button("Submit for approval", ButtonAppearance.Primary, SubmitAsync, TestIds.RequestSubmit));
            }

            if (page.IsMine && open && page.Blueprint is not null && page.Target is not null && !editing)
            {
                actions.Add(Button("Edit parameters", ButtonAppearance.Default, StartEditing, TestIds.RequestEditParameters));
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
    }

    protected override async Task OnParametersSetAsync()
    {
        if (ChangeRequestId != shownRequestId)
        {
            shownRequestId = ChangeRequestId;
            page = null;
            notFound = false;
            loadError = null;
            commandError = null;
            notice = null;
            stale = false;
            editing = false;
            unpreviewed = null;
            await LoadAsync();
        }
    }

    // Everything loaded so far was mapped in UTC.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        var read = await TimeZone.ReadAsync();
        if (read.FailedWith is { } errorType)
        {
            RequestsLog.TimeZoneReadFailed(Logger, errorType);
        }

        if (read.BecameKnown && !disposed)
        {
            StateHasChanged();
        }
    }

    public void Dispose()
    {
        disposed = true;
        previewCheck?.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task LoadAsync()
    {
        var requestId = ChangeRequestId;
        var load = ++loads;
        try
        {
            var read = await Runner.RunAsync<ChangeRequestViews, ChangeRequestPageDto>((s, ct) => s.GetPageAsync(requestId, ct), CancellationToken.None);
            if (load != loads || disposed)
            {
                return;
            }

            page = read;
            notFound = false;
            loadError = null;
            downloadKey = Guid.NewGuid();
            if (unpreviewed is { } waiting && read.Request.Summary.VersionCount != waiting.VersionNumber)
            {
                unpreviewed = null;
            }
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

        SchedulePreviewCheck();
    }

    private void SchedulePreviewCheck()
    {
        previewCheck?.Dispose();
        previewCheck = null;
        if (disposed || blocked is not null || page?.LatestPreview is not { Status: PreviewRunStatus.Queued or PreviewRunStatus.Running } pending
            || Time.GetUtcNow() >= pending.ExpiresAtUtc)
        {
            return;
        }

        var load = loads;
        previewCheck = Time.CreateTimer(_ => InvokeAsync(() => CheckPreviewAsync(load)), null, PreviewCheckInterval, Timeout.InfiniteTimeSpan);
    }

    private async Task CheckPreviewAsync(int load)
    {
        // A newer read (a command, Reload) took over, or the page closed.
        if (disposed || load != loads || busy)
        {
            if (!disposed && load == loads)
            {
                SchedulePreviewCheck();
            }

            return;
        }

        await LoadAsync();
        StateHasChanged();
    }

    private async Task ReloadAsync()
    {
        stale = false;
        commandError = null;
        notice = null;
        editing = false;
        await LoadAsync();
    }

    private Task SubmitAsync() => SendAsync(() => Runner.RunAsync<ChangeRequestDrafts>(
        (s, ct) => s.SubmitAsync(new ChangeRequestStepCommand(Guid.NewGuid(), ChangeRequestId, page!.Request.Summary.Version), ct), CancellationToken.None),
        "Submitted for approval.");

    private Task ApproveAsync()
    {
        var request = page!.Request.Summary;
        var version = request.VersionCount;
        var bundleHash = page.Request.Versions[^1].BundleHash;
        var expectedVersion = request.Version;
        var production = page.Target?.IsProduction == true;
        var message = production && request.AwaitingSecondApproval
            ? $"Your approval is the second this production change needs: version {version} becomes approved."
            : production
                ? "Your approval is the first of two this production change needs. Another approver, not you and not the requester, gives the second."
                : $"You approve version {version} exactly as previewed. A new version would need a new approval.";
        return OpenDialogAsync($"Approve {RequestText.Version(version)}", new RequestDialogForm
        {
            Title = $"Approve {RequestText.Code(ChangeRequestId)} {RequestText.Version(version)}",
            Message = message,
            SaveAsync = _ => DecideAsync(() => Runner.RunAsync<ChangeRequestApprovals>(
                (s, ct) => s.ApproveAsync(new DecideRequestCommand(Guid.NewGuid(), ChangeRequestId, expectedVersion, bundleHash), ct), CancellationToken.None),
                production && !request.AwaitingSecondApproval ? "Approved. It waits for a second approver." : "Approved."),
        });
    }

    private Task RejectAsync()
    {
        var request = page!.Request.Summary;
        var bundleHash = page.Request.Versions[^1].BundleHash;
        var expectedVersion = request.Version;
        return OpenDialogAsync("Reject request", new RequestDialogForm
        {
            Title = $"Reject {RequestText.Code(ChangeRequestId)}",
            Message = "The request closes. The requester sees your reason and can start a new request.",
            ReasonLabel = "Reason",
            SaveAsync = reason => DecideAsync(() => Runner.RunAsync<ChangeRequestApprovals>(
                (s, ct) => s.RejectAsync(new DecideRequestCommand(Guid.NewGuid(), ChangeRequestId, expectedVersion, bundleHash, reason), ct), CancellationToken.None),
                "Rejected."),
        });
    }

    private Task CancelAsync()
    {
        var expectedVersion = page!.Request.Summary.Version;
        return OpenDialogAsync("Cancel request", new RequestDialogForm
        {
            Title = $"Cancel {RequestText.Code(ChangeRequestId)}",
            Message = "The request closes and frees its instance for a new request. Its history stays.",
            SaveAsync = _ => DecideAsync(() => Runner.RunAsync<ChangeRequestDrafts>(
                (s, ct) => s.CancelAsync(new ChangeRequestStepCommand(Guid.NewGuid(), ChangeRequestId, expectedVersion), ct), CancellationToken.None),
                "Cancelled."),
        }, secondary: "Keep request");
    }

    private Task StartEditing()
    {
        if (page?.Blueprint is { } blueprint)
        {
            editValues = new RequestFieldValues(blueprint, page.Deployment?.Values, page.InstanceName);
            editing = true;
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
        var added = 0;
        var saved = await SendAsync(
            async () => added = await Runner.RunAsync<ChangeRequestDrafts, int>((s, ct) => s.AddVersionAsync(command, inputs, StackSettings.Default, ct), CancellationToken.None),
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
        if (await SendAsync(() => Runner.RunAsync<RequestPreviews, int>((s, ct) => s.QueueAsync(command, waiting.Inputs, StackSettings.Default, ct), CancellationToken.None), done))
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
        var error = await CommandAsync(command, done, reload: true);
        return error is { InDialog: true } ? error.Text : null;
    }

    private async Task<bool> SendAsync(Func<Task> command, string? notice, bool reload = true)
    {
        var error = await CommandAsync(command, notice, reload);
        if (error is { InDialog: true })
        {
            commandError = error.Text;
        }

        return error is null;
    }

    private async Task<CommandError?> CommandAsync(Func<Task> command, string? done, bool reload)
    {
        busy = true;
        commandError = null;
        notice = null;
        try
        {
            await command();
            notice = done;
            if (reload)
            {
                await LoadAsync();
            }

            await Changed.InvokeAsync();
            return null;
        }
        catch (DomainException exception) when (exception.Code is AuthErrorCodes.SessionEnded or AuthErrorCodes.AccountRevoked)
        {
            RequestsLog.Refused(Logger, exception.Code);
            Block(DomainErrorTranslator.Translate(exception)!);
            return new CommandError(string.Empty, InDialog: false);
        }
        catch (DomainException exception) when (DomainErrorTranslator.IsStale(exception.Code))
        {
            RequestsLog.Refused(Logger, exception.Code);
            stale = true;
            return new CommandError(DomainErrorTranslator.ChangedElsewhere, InDialog: false);
        }
        catch (DomainException exception)
        {
            RequestsLog.Refused(Logger, exception.Code);
            return new CommandError(
                DomainErrorTranslator.Describe(exception.Code) ?? DomainErrorTranslator.Translate(exception)?.Text ?? "The change couldn't be saved. Try again in a moment.",
                InDialog: true);
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.ChangeFailed(Logger, exception.GetType().Name);
            return new CommandError("The change couldn't be saved. Try again in a moment.", InDialog: true);
        }
        finally
        {
            busy = false;
            StateHasChanged();
        }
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
        previewCheck?.Dispose();
        previewCheck = null;
    }

    private string? ProductionLine()
    {
        if (page is not { Target.IsProduction: true })
        {
            return null;
        }

        var request = page.Request.Summary;
        return request.Status switch
        {
            ChangeRequestStatus.Submitted when request.AwaitingSecondApproval =>
                "Production change: 1 of 2 approvals. A second approver, not the first and not the requester, completes it.",
            ChangeRequestStatus.Submitted => "Production change: 0 of 2 approvals. It needs two approvers, neither of them the requester.",
            ChangeRequestStatus.Draft => "Production change: once submitted, it needs two approvals.",
            ChangeRequestStatus.Approved => "Production change: 2 of 2 approvals.",
            _ => null,
        };
    }

    private string? SupersededLine()
    {
        var versions = page!.Request.Versions;
        var superseded = versions.LastOrDefault(v => v.SupersededAtUtc is not null);
        return superseded is null
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Version {superseded.Number} was approved, then replaced by version {superseded.Number + 1}: that approval no longer applies.");
    }

    private static MessageBarIntent ProductionIntent(ChangeRequestStatus status) => status switch
    {
        ChangeRequestStatus.Submitted => MessageBarIntent.Warning,
        ChangeRequestStatus.Approved => MessageBarIntent.Success,
        _ => MessageBarIntent.Info,
    };

    private static string VersionLabel(ChangeRequestVersionDto version, bool current) =>
        RequestText.Version(version.Number) + (current ? " · current" : version.SupersededAtUtc is null ? string.Empty : " · superseded");

    private string Label(string name) =>
        page?.Blueprint?.Fields.FirstOrDefault(field => field.Name == name) is { } field ? RequestFieldValues.Label(field) : name;

    private sealed record DetailView(string Code, string Title, RequestBadge Status, string? ProductionLine, string? SupersededLine);

    private sealed record Unpreviewed(int VersionNumber, DeploymentInputs Inputs);

    private sealed record CommandError(string Text, bool InDialog);
}
