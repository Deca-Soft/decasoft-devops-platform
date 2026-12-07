using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Web.UI.Requests;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Web.UI.Pages;

/// <summary>
/// The new request form (docs/23 §13): the form column now, where the agent's chat goes later, and the proposal panel it fills.
/// Creating runs three commands: create the request, save version 1, queue its preview. A retry continues from the step that
/// didn't finish, with the key and the values that step was first sent with; a step the server refused gets a new key, and
/// only a refused create or version frees the values for correction.
/// </summary>
public partial class NewRequest
{
    private RequestFormDto? form;
    private FormProjectDto? project;
    private FormEnvironmentDto? environment;
    private BlueprintDto? blueprint;
    private RequestFieldValues? values;
    private int? projectId;
    private int? environmentId;
    private int? blueprintIndex;
    private int? created;
    private int? addedVersion;
    private Guid createKey = Guid.NewGuid();
    private Guid versionKey = Guid.NewGuid();
    private Guid previewKey = Guid.NewGuid();
    private CreateChangeRequestCommand? sentCreate;
    private DeploymentInputs? sentInputs;
    private bool busy;
    private string? loadError;
    private string? error;
    private UserMessage? blocked;

    [Inject]
    private IOperationRunner Runner { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private ILogger<NewRequest> Logger { get; set; } = default!;

    private IEnumerable<FormEnvironmentDto> Environments => project?.Environments ?? [];

    private IReadOnlyList<BlueprintDto> Blueprints =>
        environment is null || form is null ? [] : [.. form.Blueprints.Where(b => b.EnvironmentKinds.Contains(environment.Kind))];

    private string CreateLabel => created is null ? "Create and preview" : addedVersion is null ? "Save version 1 and preview" : "Preview version 1";

    private bool TargetLocked => created is not null || sentCreate is not null;

    private bool ValuesLocked => sentInputs is not null;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            form = await Runner.RunAsync<ChangeRequestViews, RequestFormDto>((s, ct) => s.GetFormAsync(ct), CancellationToken.None);
        }
        catch (DomainException exception) when (DomainErrorTranslator.Translate(exception) is { } message)
        {
            RequestsLog.Refused(Logger, exception.Code);
            blocked = message;
        }
#pragma warning disable CA1031 // An exception escaping a lifecycle method would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            RequestsLog.LoadFailed(Logger, exception.GetType().Name);
            loadError = "The form couldn't be loaded. Try again in a moment.";
        }
    }

    private Task SetProjectAsync(int? chosen)
    {
        projectId = chosen;
        project = form?.Projects.FirstOrDefault(p => p.ProjectId == chosen);
        return SetEnvironmentAsync(null);
    }

    private Task SetEnvironmentAsync(int? chosen)
    {
        environmentId = chosen;
        environment = Environments.FirstOrDefault(e => e.EnvironmentId == chosen);
        return SetBlueprintAsync(Blueprints.Count == 1 ? 0 : null);
    }

    private Task SetBlueprintAsync(int? chosen)
    {
        blueprintIndex = chosen;
        var next = chosen is { } index && index < Blueprints.Count ? Blueprints[index] : null;
        if (next != blueprint)
        {
            blueprint = next;
            values = next is null ? null : new RequestFieldValues(next);
        }

        createKey = Guid.NewGuid();
        error = null;
        return Task.CompletedTask;
    }

    private async Task CreateAsync()
    {
        if (busy || project is null || environment is null || blueprint is null || values is null || (!ValuesLocked && !values.Validate()))
        {
            return;
        }

        busy = true;
        error = null;
        try
        {
            if (created is null)
            {
                sentCreate ??= new CreateChangeRequestCommand(createKey, environment.EnvironmentId, blueprint.Key, values.InstanceName ?? string.Empty);
                var command = sentCreate;
                created = await Runner.RunAsync<ChangeRequestDrafts, int>((s, ct) => s.CreateAsync(command, ct), CancellationToken.None);
            }

            var requestId = created.Value;
            sentInputs ??= new DeploymentInputs(
                blueprint.Key,
                blueprint.Version,
                project.Key,
                environment.EnvironmentId,
                environment.Name,
                ResourceGroupScope.Create(environment.SubscriptionId, environment.ResourceGroup),
                requestId,
                new Dictionary<string, string?>(values.Values, StringComparer.Ordinal));
            var inputs = sentInputs;
            if (addedVersion is null)
            {
                var detail = await Runner.RunAsync<ChangeRequestDrafts, ChangeRequestDetailDto>((s, ct) => s.GetAsync(requestId, ct), CancellationToken.None);
                var command = new AddRequestVersionCommand(versionKey, requestId, detail.Summary.Version);
                addedVersion = await Runner.RunAsync<ChangeRequestDrafts, int>((s, ct) => s.AddVersionAsync(command, inputs, StackSettings.Default, ct), CancellationToken.None);
            }

            var queue = new QueuePreviewCommand(requestId, addedVersion.Value, previewKey);
            await Runner.RunAsync<RequestPreviews, int>((s, ct) => s.QueueAsync(queue, inputs, StackSettings.Default, ct), CancellationToken.None);
            Navigation.NavigateTo(RequestText.Href(requestId));
        }
        catch (DomainException exception) when (exception.Code is AuthErrorCodes.SessionEnded or AuthErrorCodes.AccountRevoked)
        {
            RequestsLog.Refused(Logger, exception.Code);
            blocked = DomainErrorTranslator.Translate(exception);
        }
        catch (DomainException exception)
        {
            RequestsLog.Refused(Logger, exception.Code);
            NewKeysAfterRefusal();
            error = DomainErrorTranslator.Describe(exception.Code) ?? DomainErrorTranslator.Translate(exception)?.Text ?? "The request couldn't be saved. Try again in a moment.";
        }
#pragma warning disable CA1031 // An exception escaping an event handler would end the user's circuit.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            // The step may have committed: the retry sends the same key and values, which the server answers as done.
            RequestsLog.ChangeFailed(Logger, exception.GetType().Name);
            error = created is null
                ? "The request couldn't be saved. Try again in a moment."
                : string.Create(CultureInfo.InvariantCulture, $"{RequestText.Code(created.Value)} is saved, but the next step failed. Try again in a moment.");
        }
        finally
        {
            busy = false;
        }
    }

    // Refused: nothing was stored under the refused step's key. Before version 1 is saved its values may be corrected; after
    // that they are the version's, and only its preview is asked for again.
    private void NewKeysAfterRefusal()
    {
        if (created is null)
        {
            createKey = Guid.NewGuid();
            sentCreate = null;
        }
        else if (addedVersion is null)
        {
            versionKey = Guid.NewGuid();
            sentInputs = null;
        }
        else
        {
            previewKey = Guid.NewGuid();
        }
    }
}
