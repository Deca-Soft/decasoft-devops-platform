using System.Linq.Expressions;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Application.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Choices">The values a choice field takes; null for a text field or an address list.</param>
/// <param name="AllowedCharacters">The characters a text field or an address list takes; null for a choice field.</param>
/// <param name="Pattern">A text field's rule beyond its characters and length, as a regular expression; <paramref name="PatternHint"/> says it in words.</param>
/// <param name="MaxAddresses">More than 0 only for an address list: public IPv4 addresses separated by commas, empty allowing none.</param>
/// <param name="IsKept">A new version keeps the value, as it keeps the instance: it names a resource the stack manages.</param>
public sealed record BlueprintFieldDto(
    string Name,
    bool IsInstance,
    IReadOnlyList<string>? Choices,
    int MinLength,
    int MaxLength,
    string? AllowedCharacters,
    string? Pattern = null,
    string? PatternHint = null,
    int MaxAddresses = 0,
    bool IsKept = false)
{
    public bool IsAddressList => MaxAddresses > 0;
}

public sealed record BlueprintDto(string Key, int Version, string Title, IReadOnlyList<EnvironmentKind> EnvironmentKinds, IReadOnlyList<BlueprintFieldDto> Fields);

public sealed record FormEnvironmentDto(int EnvironmentId, int ProjectId, string Name, EnvironmentKind Kind, bool IsProduction, Guid SubscriptionId, string ResourceGroup);

public sealed record FormProjectDto(int ProjectId, string Key, string Name, IReadOnlyList<FormEnvironmentDto> Environments);

/// <param name="Projects">The projects whose requests the user's request scope sees, with their environments.</param>
/// <param name="MoreThanListed">The projects or the environments reached their list's cap.</param>
public sealed record RequestFormDto(IReadOnlyList<FormProjectDto> Projects, IReadOnlyList<BlueprintDto> Blueprints, bool MoreThanListed);

public sealed record RequestTargetDto(
    int ProjectId, string ProjectKey, string ProjectName, int EnvironmentId, string EnvironmentName, EnvironmentKind Kind, bool IsProduction, Guid SubscriptionId, string ResourceGroup);

/// <param name="BundleHash">The hash the scripts were built to; the version's own, or the scripts are not given.</param>
/// <param name="Files">deploy.sh, deploy.ps1, template.json and params.json.</param>
public sealed record RequestScriptDto(int VersionNumber, string BundleHash, IReadOnlyList<DeploymentFile> Files);

/// <summary>What the latest version was made from, as its latest preview stored it.</summary>
/// <param name="Values">The requester's values; they passed the secret scanner before they were stored.</param>
/// <param name="Script">Null when the scripts can't be built today; <paramref name="ScriptRefusalCode"/> says why.</param>
public sealed record RequestDeploymentDto(
    string BlueprintKey, int BlueprintVersion, IReadOnlyDictionary<string, string?> Values, RequestScriptDto? Script, string? ScriptRefusalCode);

public enum RequestActor
{
    You = 1,
    Requester = 2,
    Other = 3,
}

/// <param name="Reason">A rejection's reason as the approver wrote it: user text.</param>
/// <param name="OutcomeCode">How a platform run ended, on its <c>run_finished</c> entry; null otherwise.</param>
public sealed record RequestHistoryEntryDto(string Action, RequestActor Actor, DateTimeOffset OccurredAtUtc, int? VersionNumber, string? Reason, string? OutcomeCode = null);

/// <param name="Target">Null only when the environment went away while the page read.</param>
/// <param name="ShowsDeployment">
/// Whether the reader sees the preview, the values and the scripts: the requester and the roles that read any request's
/// previews. Resource IDs name what a project has.
/// </param>
/// <param name="Blueprint">The request's blueprint, which a new version keeps; null when the registry no longer has it.</param>
/// <param name="InstanceName">The stack's instance, which a new version keeps.</param>
/// <param name="ApprovedLatest">The reader already approved the latest version: a production change takes its second approval from someone else.</param>
/// <param name="LatestPreview">The latest version's latest preview.</param>
/// <param name="PreviewRefusalCode">Why the reader can't queue a preview of the latest version; null when they can.</param>
/// <param name="MayMarkRun">Whether the reader may mark the request as run once it is approved, as <see cref="ChangeRequestRuns.MayMark"/> answers.</param>
/// <param name="LatestVerification">
/// The request's newest verification after a run, for a reader who sees its deployment; null before any run, and for any other reader.
/// </param>
/// <param name="RunHistory">Every attempt of every version and its check's result, for every reader; null when nothing was run.</param>
public sealed record ChangeRequestPageDto(
    ChangeRequestDetailDto Request,
    RequestTargetDto? Target,
    bool IsMine,
    bool ApprovedLatest,
    bool ShowsDeployment,
    BlueprintDto? Blueprint,
    string InstanceName,
    PreviewRunDto? LatestPreview,
    RequestDeploymentDto? Deployment,
    IReadOnlyList<RequestHistoryEntryDto> History,
    bool MoreHistoryThanListed,
    string? PreviewRefusalCode,
    bool MayMarkRun,
    RunVerificationDto? LatestVerification = null,
    RequestRunHistoryDto? RunHistory = null);

public sealed record NamedEnvironmentDto(int EnvironmentId, int ProjectId, string ProjectName, string Name, bool IsProduction);

/// <param name="Environments">Those of the requests' environments whose project the reader's request scope sees.</param>
public sealed record RequestListNamesDto(IReadOnlyList<NamedEnvironmentDto> Environments, IReadOnlyList<BlueprintDto> Blueprints);

/// <summary>
/// What the request pages read: the new request form's choices, the names a list of requests shows, and a request with its
/// target, preview, scripts and history. A request outside the reader's request scope reads as not found, as in the request
/// services.
/// </summary>
public sealed class ChangeRequestViews(
    IChangeRequestRepository requests,
    IProjectRepository projects,
    IProjectEnvironmentRepository environments,
    IPreviewRunRepository previews,
    IRunVerificationRepository verifications,
    IAuditEntryRepository audit,
    TemplateGate gate,
    DeploymentScriptGenerator generator,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility,
    ICurrentUser user,
    TimeProvider time)
{
    // Property access and constructors only: the repository translates it to SQL.
    private static readonly Expression<Func<Project, ProjectRow>> ProjectRows = p => new ProjectRow(p.Id, p.Key, p.Name);

    public async Task<RequestFormDto> GetFormAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var scope = visibility.ResolveRequests();
        IReadOnlyList<ProjectRow> listed = scope.Kind switch
        {
            RequestScopeKind.All => await projects.ListAsync(ProjectRows, cancellationToken).ConfigureAwait(false),
            RequestScopeKind.Member => await projects.ListForMemberAsync(user.ObjectId, ProjectRows, cancellationToken).ConfigureAwait(false),
            _ => [],
        };
        if (listed.Count == 0)
        {
            return new RequestFormDto([], Blueprints(), MoreThanListed: false);
        }

        var shown = listed.Take(Project.ListMaxCount).ToList();
        var shownEnvironments = await environments.ListInProjectsAsync(
            [.. shown.Select(p => p.ProjectId)],
            e => new FormEnvironmentDto(e.Id, e.ProjectId, e.Name, e.Kind, e.IsProduction, e.SubscriptionId, e.ResourceGroup),
            cancellationToken).ConfigureAwait(false);
        var byProject = shownEnvironments.Take(ProjectEnvironment.ListMaxCount).ToLookup(e => e.ProjectId);
        return new RequestFormDto(
            [.. shown.Select(p => new FormProjectDto(p.ProjectId, p.Key, p.Name, [.. byProject[p.ProjectId]]))],
            Blueprints(),
            MoreThanListed: listed.Count > Project.ListMaxCount || shownEnvironments.Count > ProjectEnvironment.ListMaxCount);
    }

    /// <param name="environmentIds">The environments of a list's requests: at most <see cref="ChangeRequest.ListMaxCount"/>.</param>
    public async Task<RequestListNamesDto> GetListNamesAsync(IReadOnlyCollection<int> environmentIds, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        ArgumentNullException.ThrowIfNull(environmentIds);
        var found = await environments.ListAmongAsync(
            environmentIds, visibility.ResolveRequests(), e => new EnvironmentRow(e.Id, e.ProjectId, e.Name, e.IsProduction), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ProjectRow> named = found.Count == 0
            ? []
            : await projects.ListAmongAsync([.. found.Select(e => e.ProjectId).Distinct()], ProjectRows, cancellationToken).ConfigureAwait(false);
        var projectNames = named.ToDictionary(p => p.ProjectId, p => p.Name);
        return new RequestListNamesDto(
            [.. found.Select(e => new NamedEnvironmentDto(e.EnvironmentId, e.ProjectId, projectNames.GetValueOrDefault(e.ProjectId, string.Empty), e.Name, e.IsProduction))],
            Blueprints());
    }

    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.NotFound"/> for a missing request and a hidden one alike.</exception>
    public async Task<ChangeRequestPageDto> GetPageAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var detail = await requests.GetVisibleAsync(changeRequestId, visibility.ResolveRequests(), ChangeRequestProjections.Detail, cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.NotFoundError();
        var summary = detail.Summary;
        var target = await TargetAsync(summary, cancellationToken).ConfigureAwait(false);
        var isMine = summary.RequesterUserId == user.UserId;
        var showsDeployment = isMine || authorizer.IsAllowed(AppAction.ReadAnyRequestPreview);

        PreviewRunDto? latestPreview = null;
        RequestDeploymentDto? deployment = null;
        if (showsDeployment && summary.VersionCount > 0)
        {
            var row = await previews.GetLatestForVersionAsync(changeRequestId, summary.VersionCount, PreviewRunProjections.Row, cancellationToken).ConfigureAwait(false);
            latestPreview = row?.ToDto(time.GetUtcNow());
            var stored = await previews.GetLatestForVersionAsync(changeRequestId, summary.VersionCount, RequestPreviewProjections.Deployment, cancellationToken).ConfigureAwait(false);
            deployment = stored is null ? null : DeploymentOf(stored.Deployment, summary.VersionCount, detail.Versions[^1].BundleHash);
        }

        RunVerificationDto? latestVerification = null;
        if (showsDeployment && summary.Status is ChangeRequestStatus.Run or ChangeRequestStatus.Verified or ChangeRequestStatus.Failed)
        {
            var verification = await verifications.GetLatestForRequestAsync(changeRequestId, RunVerificationProjections.Row, cancellationToken).ConfigureAwait(false);
            latestVerification = verification?.ToDto(time.GetUtcNow());
        }

        var (_, blueprintKey, instanceName) = RequestStacks.Parts(summary.StackName);
        var blueprint = deployment is { BlueprintKey.Length: > 0 }
            ? BlueprintRegistry.Find(deployment.BlueprintKey, deployment.BlueprintVersion)
            : BlueprintRegistry.All.Where(b => string.Equals(b.Key, blueprintKey, StringComparison.Ordinal)).MaxBy(b => b.Version);

        var history = await audit.ListLatestForChangeRequestAsync(
            changeRequestId, a => new HistoryRow(a.Action, a.ActorUserId, a.OccurredAtUtc, a.ChangeRequestVersion, a.ChangeJson, a.OutcomeCode), cancellationToken).ConfigureAwait(false);
        var approvedLatest = detail.Decisions.Any(d => d.VersionNumber == summary.VersionCount && d.Outcome == ChangeRequestOutcome.Approved && d.ApproverUserId == user.UserId);
        return new ChangeRequestPageDto(
            detail,
            target,
            isMine,
            approvedLatest,
            showsDeployment,
            blueprint is null ? null : ToDto(blueprint),
            instanceName,
            latestPreview,
            deployment,
            [.. history.Take(AuditEntry.RequestHistoryMaxCount).Reverse().Select(entry => ToDto(entry, summary.RequesterUserId))],
            MoreHistoryThanListed: history.Count > AuditEntry.RequestHistoryMaxCount,
            RequestPreviews.QueueRefusal(authorizer, isMine, summary.Status),
            ChangeRequestRuns.MayMark(authorizer, isMine),
            latestVerification,
            await RunHistoryAsync(changeRequestId, summary, cancellationToken).ConfigureAwait(false));
    }

    private async Task<RequestRunHistoryDto?> RunHistoryAsync(int changeRequestId, ChangeRequestSummaryDto summary, CancellationToken cancellationToken)
    {
        var runs = (await requests.GetAsync(changeRequestId, ChangeRequestProjections.Runs, cancellationToken).ConfigureAwait(false))?.Runs ?? [];
        if (runs.Count == 0)
        {
            return null;
        }

        var checks = await verifications.ListLatestPerRunAsync(changeRequestId, ChangeRequestProjections.RunCheck, cancellationToken).ConfigureAwait(false);
        var checkOf = checks.ToDictionary(c => (c.VersionNumber, c.Attempt));
        var now = time.GetUtcNow();
        return new RequestRunHistoryDto(
            [.. runs.Take(ChangeRequest.ListMaxCount).Select(run => new RunHistoryEntryDto(
                run.VersionNumber,
                run.Attempt,
                run.MarkedAtUtc,
                run.MarkedByUserId is { } markedBy ? ActorOf(markedBy, summary.RequesterUserId) : null,
                checkOf.TryGetValue((run.VersionNumber, run.Attempt), out var check) ? RunVerification.Expiry.StatusAt(check.Status, check.ExpiresAtUtc, now) : null,
                run.MarkedByUserId is null && summary.Status == ChangeRequestStatus.Approved && run.VersionNumber == summary.VersionCount,
                run.Kind))],
            runs.Count > ChangeRequest.ListMaxCount);
    }

    private static IReadOnlyList<BlueprintDto> Blueprints() => [.. BlueprintRegistry.All.Select(ToDto)];

    private static BlueprintDto ToDto(Blueprint blueprint) => new(
        blueprint.Key,
        blueprint.Version,
        blueprint.Title,
        blueprint.EnvironmentKinds,
        [.. blueprint.Fields.Select(field => field switch
        {
            ChoiceField choice => new BlueprintFieldDto(choice.Name, IsInstance(blueprint, choice), choice.AllowedValues, 0, 0, null),
            TextField text => new BlueprintFieldDto(
                text.Name, IsInstance(blueprint, text), null, text.MinLength, text.MaxLength, text.AllowedCharacters, text.Pattern, text.PatternHint, IsKept: blueprint.KeptFields.Contains(text.Name)),
            AddressListField addresses => new BlueprintFieldDto(
                addresses.Name, IsInstance(blueprint, addresses), null, 0, addresses.MaxLength, AddressListField.AllowedCharacters, MaxAddresses: addresses.MaxAddresses),
            _ => throw new InvalidOperationException($"The form can't show a {field.GetType().Name}."),
        })]);

    private static bool IsInstance(Blueprint blueprint, BlueprintField field) => string.Equals(blueprint.InstanceField, field.Name, StringComparison.Ordinal);

    private async Task<RequestTargetDto?> TargetAsync(ChangeRequestSummaryDto summary, CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(
            summary.EnvironmentId, e => new FormEnvironmentDto(e.Id, e.ProjectId, e.Name, e.Kind, e.IsProduction, e.SubscriptionId, e.ResourceGroup), cancellationToken).ConfigureAwait(false);
        var project = await projects.GetAsync(summary.ProjectId, ProjectRows, cancellationToken).ConfigureAwait(false);
        return environment is null || project is null
            ? null
            : new RequestTargetDto(
                project.ProjectId, project.Key, project.Name, environment.EnvironmentId, environment.Name, environment.Kind, environment.IsProduction, environment.SubscriptionId, environment.ResourceGroup);
    }

    // A stored deployment the platform can no longer read or build still shows why, never as an error of the page.
    private RequestDeploymentDto DeploymentOf(string stored, int versionNumber, string versionBundleHash)
    {
        DeploymentInputs inputs;
        Domain.Deployments.StackSettings settings;
        try
        {
            (inputs, settings) = PreviewDeployment.Read(stored);
        }
        catch (DomainException error)
        {
            return new RequestDeploymentDto(string.Empty, 0, new Dictionary<string, string?>(), Script: null, error.Code);
        }

        try
        {
            var generated = generator.Generate(PreparedDeployment.Prepare(gate, inputs), settings);
            return string.Equals(generated.Bundle.Sha256, versionBundleHash, StringComparison.Ordinal)
                ? new RequestDeploymentDto(inputs.BlueprintKey, inputs.BlueprintVersion, inputs.Values, new RequestScriptDto(versionNumber, versionBundleHash, Files(generated)), null)
                : new RequestDeploymentDto(inputs.BlueprintKey, inputs.BlueprintVersion, inputs.Values, Script: null, ChangeRequestErrorCodes.ScriptsChanged);
        }
        catch (DomainException error)
        {
            return new RequestDeploymentDto(inputs.BlueprintKey, inputs.BlueprintVersion, inputs.Values, Script: null, error.Code);
        }
    }

    private static IReadOnlyList<DeploymentFile> Files(GeneratedDeployment generated) => [generated.Bash, generated.PowerShell, generated.Template, generated.Parameters];

    private RequestActor ActorOf(int? actorUserId, int requesterUserId) =>
        actorUserId == user.UserId ? RequestActor.You : actorUserId == requesterUserId ? RequestActor.Requester : RequestActor.Other;

    private RequestHistoryEntryDto ToDto(HistoryRow entry, int requesterUserId) => new(
        entry.Action,
        ActorOf(entry.ActorUserId, requesterUserId),
        entry.OccurredAtUtc,
        entry.VersionNumber,
        string.Equals(entry.Action, AuditEntry.ChangeRequestRejected, StringComparison.Ordinal) ? RejectionReason.FromJson(entry.ChangeJson) : null,
        entry.OutcomeCode);

    private sealed record ProjectRow(int ProjectId, string Key, string Name);

    private sealed record HistoryRow(string Action, int? ActorUserId, DateTimeOffset OccurredAtUtc, int? VersionNumber, string? ChangeJson, string? OutcomeCode);

    private sealed record EnvironmentRow(int EnvironmentId, int ProjectId, string Name, bool IsProduction);
}

public static class RequestStacks
{
    private const string Prefix = "stack-";

    /// <returns>Empty strings for a name not made by <see cref="Domain.Deployments.StackName.For"/>.</returns>
    public static (string ProjectKey, string BlueprintKey, string InstanceName) Parts(string stackName)
    {
        ArgumentNullException.ThrowIfNull(stackName);

        // No segment holds a dot (StackName), so the four segments split apart exactly.
        var parts = stackName.StartsWith(Prefix, StringComparison.Ordinal) ? stackName[Prefix.Length..].Split('.') : [];
        return parts.Length == 4 ? (parts[0], parts[2], parts[3]) : (string.Empty, string.Empty, string.Empty);
    }
}

/// <summary>A rejection's reason as its audit entry keeps it.</summary>
internal static class RejectionReason
{
    private const string Property = "reason";

    public static string ToJson(string reason) =>
        JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { [Property] = reason });

    public static string? FromJson(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(Property, out var reason)
                && reason.ValueKind == JsonValueKind.String
                    ? reason.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
