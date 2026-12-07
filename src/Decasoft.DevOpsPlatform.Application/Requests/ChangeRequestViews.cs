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

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Choices">The values a choice field takes; null for a text field.</param>
/// <param name="AllowedCharacters">The characters a text field takes; null for a choice field.</param>
public sealed record BlueprintFieldDto(string Name, bool IsInstance, IReadOnlyList<string>? Choices, int MinLength, int MaxLength, string? AllowedCharacters);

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
public sealed record RequestHistoryEntryDto(string Action, RequestActor Actor, DateTimeOffset OccurredAtUtc, int? VersionNumber, string? Reason);

/// <param name="Target">Null only when the environment went away while the page read.</param>
/// <param name="ShowsDeployment">
/// Whether the reader sees the preview, the values and the scripts: the requester and the roles that read any request's
/// previews. Resource IDs name what a project has.
/// </param>
/// <param name="Blueprint">The request's blueprint, which a new version keeps; null when the registry no longer has it.</param>
/// <param name="InstanceName">The stack's instance, which a new version keeps.</param>
/// <param name="ApprovedLatest">The reader already approved the latest version: a production change takes its second approval from someone else.</param>
/// <param name="LatestPreview">The latest version's latest preview.</param>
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
    bool MoreHistoryThanListed);

public sealed record RequestDownloadDto(int ChangeRequestId, int VersionNumber, string BundleHash, IReadOnlyList<DeploymentFile> Files);

/// <summary>
/// What the request pages read: the new request form's choices, a request with its target, preview, scripts and history, and
/// the scripts download. A request outside the reader's request scope reads as not found, as in the request services.
/// </summary>
public sealed class ChangeRequestViews(
    IChangeRequestRepository requests,
    IProjectRepository projects,
    IProjectEnvironmentRepository environments,
    IPreviewRunRepository previews,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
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
        var projectIds = shown.Select(p => p.ProjectId).ToHashSet();
        var allEnvironments = await environments.ListAsync(
            e => new FormEnvironmentDto(e.Id, e.ProjectId, e.Name, e.Kind, e.IsProduction, e.SubscriptionId, e.ResourceGroup), cancellationToken).ConfigureAwait(false);
        var byProject = allEnvironments.Take(ProjectEnvironment.ListMaxCount).Where(e => projectIds.Contains(e.ProjectId)).ToLookup(e => e.ProjectId);
        return new RequestFormDto(
            [.. shown.Select(p => new FormProjectDto(p.ProjectId, p.Key, p.Name, [.. byProject[p.ProjectId]]))],
            Blueprints(),
            MoreThanListed: listed.Count > Project.ListMaxCount || allEnvironments.Count > ProjectEnvironment.ListMaxCount);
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

        var (_, blueprintKey, instanceName) = RequestStacks.Parts(summary.StackName);
        var blueprint = deployment is { BlueprintKey.Length: > 0 }
            ? BlueprintRegistry.Find(deployment.BlueprintKey, deployment.BlueprintVersion)
            : BlueprintRegistry.All.Where(b => string.Equals(b.Key, blueprintKey, StringComparison.Ordinal)).MaxBy(b => b.Version);

        var history = await audit.ListForChangeRequestAsync(
            changeRequestId, a => new HistoryRow(a.Action, a.ActorUserId, a.OccurredAtUtc, a.ChangeRequestVersion, a.ChangeJson), cancellationToken).ConfigureAwait(false);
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
            [.. history.Take(AuditEntry.RequestHistoryMaxCount).Select(entry => ToDto(entry, summary.RequesterUserId))],
            MoreHistoryThanListed: history.Count > AuditEntry.RequestHistoryMaxCount);
    }

    /// <summary>
    /// The latest version's scripts, template and parameters, built from what its latest preview ran. The download is audited
    /// before anything is returned; a download repeated with its key is recorded once.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/> for a missing request and a hidden one alike; Forbidden unless the user
    /// requested the change or may read every request's previews; <see cref="ChangeRequestErrorCodes.ScriptUnavailable"/> before
    /// the latest version has a preview; <see cref="ChangeRequestErrorCodes.ScriptsChanged"/> when today's scripts no longer
    /// hash to the version's bundle.
    /// </exception>
    public async Task<RequestDownloadDto> DownloadAsync(int changeRequestId, Guid downloadKey, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var facts = await requests.GetVisibleAsync(
            changeRequestId, visibility.ResolveRequests(), r => new DownloadFacts(r.RequesterUserId, r.VersionCount, r.LatestBundleHash), cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.NotFoundError();
        if (facts.RequesterUserId != user.UserId && !authorizer.IsAllowed(AppAction.ReadAnyRequestPreview))
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers read a request's scripts.");
        }

        var stored = facts is { VersionCount: > 0, LatestBundleHash: not null }
            ? await previews.GetLatestForVersionAsync(changeRequestId, facts.VersionCount, RequestPreviewProjections.Deployment, cancellationToken).ConfigureAwait(false)
            : null;
        if (stored is null)
        {
            throw new DomainException(ChangeRequestErrorCodes.ScriptUnavailable, DomainErrorKind.Rule, "The latest version has no preview, so its scripts can't be built yet.");
        }

        var (inputs, settings) = PreviewDeployment.Read(stored.Deployment);
        var generated = generator.Generate(PreparedDeployment.Prepare(gate, inputs), settings);
        if (!string.Equals(generated.Bundle.Sha256, facts.LatestBundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ScriptsChanged, DomainErrorKind.Conflict, "The deployment scripts changed since this version was made; it needs a new version and preview.");
        }

        var actor = user.UserId;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    if (!await CommandKeys.RanBeforeAsync(audit, downloadKey, AuditEntry.ChangeRequestScriptDownloaded, changeRequestId, actor, ct).ConfigureAwait(false))
                    {
                        audit.Add(AuditEntry.ScriptDownloaded(downloadKey, actor, changeRequestId, facts.VersionCount, facts.LatestBundleHash!, time.GetUtcNow()));
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            if (!await CommandKeys.RanBeforeAsync(audit, downloadKey, AuditEntry.ChangeRequestScriptDownloaded, changeRequestId, actor, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }
        }

        return new RequestDownloadDto(changeRequestId, facts.VersionCount, facts.LatestBundleHash!, Files(generated));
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
            TextField text => new BlueprintFieldDto(text.Name, IsInstance(blueprint, text), null, text.MinLength, text.MaxLength, text.AllowedCharacters),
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

    private RequestHistoryEntryDto ToDto(HistoryRow entry, int requesterUserId) => new(
        entry.Action,
        entry.ActorUserId == user.UserId ? RequestActor.You : entry.ActorUserId == requesterUserId ? RequestActor.Requester : RequestActor.Other,
        entry.OccurredAtUtc,
        entry.VersionNumber,
        string.Equals(entry.Action, AuditEntry.ChangeRequestRejected, StringComparison.Ordinal) ? RejectionReason.FromJson(entry.ChangeJson) : null);

    private sealed record ProjectRow(int ProjectId, string Key, string Name);

    private sealed record HistoryRow(string Action, int? ActorUserId, DateTimeOffset OccurredAtUtc, int? VersionNumber, string? ChangeJson);

    private sealed record DownloadFacts(int RequesterUserId, int VersionCount, string? LatestBundleHash);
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
