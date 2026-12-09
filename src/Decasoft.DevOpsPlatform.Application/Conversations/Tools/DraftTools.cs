using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <summary>The fields every <c>drafts_propose_*</c> tool takes around its blueprint's typed parameters (docs/23 §4.2).</summary>
/// <param name="BasedOnDraftVersion">The draft version the proposal builds on: 0 for the first.</param>
/// <param name="TargetResourceRefs">Inventory resources the change modifies or deletes; each waits for the person's confirmation.</param>
public sealed record DraftProposeInput<TParameters>(
    int BasedOnDraftVersion,
    string ProjectKey,
    string Environment,
    TParameters Parameters,
    IReadOnlyList<int> TargetResourceRefs,
    string Summary,
    IReadOnlyList<string> OpenQuestions)
    where TParameters : class;

public sealed record StoragePrivateParameters(string AccountName, string Sku);

public sealed record AppServicePrivateParameters(
    string AppName,
    string PlanName,
    string Sku,
    string AllowedAddresses,
    string WebIdentityResourceId,
    string WebIdentityClientId,
    string PreviewIdentityResourceId,
    string PreviewIdentityClientId,
    string SignInClientId,
    string EntraServicePrincipalId,
    string SqlServerName,
    string SqlDatabaseName);

public sealed record SqlDatabasePrivateParameters(string ServerName, string DatabaseName, string AdminGroupObjectId, string AdminGroupName, string AllowedAddresses);

public sealed record KeyVaultPrivateParameters(string VaultName, string AllowedAddresses);

/// <param name="Field">A blueprint parameter, or <c>environment</c>, <c>targetResourceRefs</c> or <c>request</c>.</param>
public sealed record DraftFinding(string Field, string Code)
{
    public string Explanation => DraftFindings.Explain(Code);
}

/// <param name="Accepted">False when a finding refused the proposal: the draft stayed at <paramref name="DraftVersion"/>.</param>
public sealed record ProposeResult(bool Accepted, int DraftVersion, IReadOnlyList<DraftFinding> ValidationFindings, IReadOnlyList<int> TargetsAwaitingConfirmation, string PreviewStatus);

/// <summary>A proposal checked outside the transaction, written inside it.</summary>
internal sealed record PreparedProposal(int BasedOnDraftVersion, DraftProposal Proposal, string StackName, IReadOnlyList<DraftFinding> Findings);

internal sealed record BoundRequest(int EnvironmentId, string StackName);

public static class DraftProposals
{
    public static string Describe(Blueprint blueprint)
    {
        ArgumentNullException.ThrowIfNull(blueprint);
        return $"Proposes a new version of the conversation's draft for the blueprint {blueprint.Title}. Pass basedOnDraftVersion from drafts_get_v1 (0 for the first). "
            + "Targets wait for the person to confirm them; nothing here confirms a target, saves a request or submits it.";
    }

    /// <summary>The blueprint's values by field name, as its parameters record carries them.</summary>
    public static IReadOnlyDictionary<string, string> Values(object parameters)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in JsonSerializer.SerializeToElement(parameters, parameters.GetType(), ToolJson.Options).EnumerateObject())
        {
            values[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return values;
    }
}

/// <summary>
/// One <c>drafts_propose_&lt;blueprint&gt;_v1</c> per blueprint (docs/23 §4.2): writes a new version of the conversation's draft,
/// never a request. The person makes the request from it, through the same path as the form (docs/23 §6.1).
/// </summary>
public abstract class DraftProposeTool<TParameters>(
    IActionGuard guard, IInventoryToolReads reads, IVisibleScopeResolver scopes, IConversationRepository conversations, IChangeRequestRepository requests, TimeProvider time)
    : ConversationTool<DraftProposeInput<TParameters>>, IAgentDraftTool
    where TParameters : class
{
    public const string PreviewNotSaved = "not_saved";

    private ScopedEnvironment? _environment;

    public override AppAction Action => AppAction.ProposeDraft;

    protected abstract Blueprint Blueprint { get; }


    async Task<object> IAgentDraftTool.WriteAsync(object prepared, ToolScope scope, CancellationToken cancellationToken)
    {
        var proposal = (PreparedProposal)prepared;
        var conversation = await conversations.GetForUpdateAsync(scope.ConversationId, cancellationToken).ConfigureAwait(false);
        if (conversation is null || conversation.OwnerUserId != scope.UserId)
        {
            throw Conversation.NotFoundError();
        }

        var findings = proposal.Findings.ToList();
        if (findings.Count == 0 && conversation.DraftChangeRequestId is { } requestId)
        {
            var bound = await requests.GetAsync(requestId, r => new BoundRequest(r.EnvironmentId, r.StackName), cancellationToken).ConfigureAwait(false);
            if (bound is null || bound.EnvironmentId != proposal.Proposal.EnvironmentId || !string.Equals(bound.StackName, proposal.StackName, StringComparison.Ordinal))
            {
                findings.Add(new DraftFinding("request", DraftErrorCodes.RequestMismatch));
            }
        }

        if (findings.Count > 0)
        {
            return new ProposeResult(false, conversation.DraftVersion, findings, Awaiting(conversation.Draft), PreviewNotSaved);
        }

        var version = conversation.ProposeDraft(proposal.BasedOnDraftVersion, proposal.Proposal, time.GetUtcNow());
        return new ProposeResult(true, version, [], Awaiting(conversation.Draft), PreviewNotSaved);
    }

    protected override async Task<ToolDenial?> CheckAsync(DraftProposeInput<TParameters> input, ToolScope scope, CancellationToken cancellationToken)
    {
        if (input.Summary.Length > ConversationDraft.SummaryMaxLength
            || input.OpenQuestions.Count > ConversationDraft.MaxOpenQuestions
            || input.OpenQuestions.Any(q => q.Length is 0 or > ConversationDraft.OpenQuestionMaxLength)
            || input.TargetResourceRefs.Count > ConversationDraft.MaxTargets
            || input.BasedOnDraftVersion < 0
            || DraftProposals.Values(input.Parameters).Values.Any(v => v.Length > ConversationDraft.ValueMaxLength))
        {
            return InventoryToolRows.InputInvalid();
        }

        var visible = scopes.Resolve();
        _environment = await reads.FindEnvironmentAsync(input.ProjectKey, input.Environment, visible, cancellationToken).ConfigureAwait(false);
        if (_environment is not { Visible: true })
        {
            return InventoryToolRows.NotFound(_environment is not null);
        }

        foreach (var target in input.TargetResourceRefs.Distinct())
        {
            var (exists, row) = await reads.GetAsync(target, visible, i => i.Id, cancellationToken).ConfigureAwait(false);
            if (row == 0)
            {
                return InventoryToolRows.NotFound(exists);
            }
        }

        return null;
    }

    // Outside any transaction: the Entra re-read of DOP-42 before a draft write (docs/23 §3), then every check that needs no lock.
    protected override async Task<object> RunAsync(DraftProposeInput<TParameters> input, ToolScope scope, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ProposeDraft, cancellationToken).ConfigureAwait(false);
        var environment = _environment ?? throw new InvalidOperationException("The call was not checked first.");
        var blueprint = Blueprint;
        var values = DraftProposals.Values(input.Parameters);
        var findings = BlueprintParameterValidator.Validate(blueprint, values.ToDictionary(v => v.Key, v => (string?)v.Value, StringComparer.Ordinal))
            .Select(e => new DraftFinding(e.Field, e.Code)).ToList();
        if (!blueprint.AllowsEnvironment(environment.Kind))
        {
            findings.Add(new DraftFinding("environment", DraftErrorCodes.EnvironmentNotAllowed));
        }

        var instance = values[blueprint.InstanceField];
        var stackName = string.Empty;
        if (findings.All(f => f.Field != blueprint.InstanceField))
        {
            if (instance.Length > StackName.MaxInstanceLength(environment.ProjectKey, environment.EnvironmentId, blueprint.Key))
            {
                findings.Add(new DraftFinding(blueprint.InstanceField, BlueprintErrorCodes.ParameterLength));
            }
            else
            {
                stackName = StackName.For(environment.ProjectKey, environment.EnvironmentId, blueprint.Key, instance).Value;
            }
        }

        foreach (var target in input.TargetResourceRefs.Distinct())
        {
            var (_, group) = await reads.GetAsync(target, scopes.Resolve(), i => new InventoryGroupKey(i.SubscriptionId, i.ResourceGroup), cancellationToken).ConfigureAwait(false);
            if (group is null || group.SubscriptionId != environment.SubscriptionId || ResourceGroupNames.KeyOf(group.ResourceGroup) != environment.ResourceGroupKey)
            {
                findings.Add(new DraftFinding("targetResourceRefs", DraftErrorCodes.TargetOutsideEnvironment));
            }
        }

        var proposal = new DraftProposal(
            blueprint.Key,
            blueprint.Version,
            environment.ProjectId,
            environment.EnvironmentId,
            environment.ProjectKey,
            environment.Name,
            environment.IsProduction,
            [.. blueprint.Fields.Select(f => new DraftParameter(f.Name, values.GetValueOrDefault(f.Name) ?? string.Empty, DraftValueSource.Assistant))],
            [.. input.TargetResourceRefs.Distinct()],
            input.Summary,
            input.OpenQuestions);
        return new PreparedProposal(input.BasedOnDraftVersion, proposal, stackName, findings);
    }

    private static IReadOnlyList<int> Awaiting(ConversationDraft? draft) => draft is null ? [] : [.. draft.Targets.Where(t => !t.IsConfirmed).Select(t => t.ResourceRef)];
}

public sealed class StoragePrivateDraftTool(
    IActionGuard guard, IInventoryToolReads reads, IVisibleScopeResolver scopes, IConversationRepository conversations, IChangeRequestRepository requests, TimeProvider time)
    : DraftProposeTool<StoragePrivateParameters>(guard, reads, scopes, conversations, requests, time), IAgentToolDescription
{
    public static string ToolName => "drafts_propose_storage_private_v1";

    public static AppAction ToolAction => AppAction.ProposeDraft;

    public static string ToolDescription => DraftProposals.Describe(BlueprintRegistry.StoragePrivate);

    public override string Name => ToolName;

    protected override Blueprint Blueprint => BlueprintRegistry.StoragePrivate;
}

public sealed class AppServicePrivateDraftTool(
    IActionGuard guard, IInventoryToolReads reads, IVisibleScopeResolver scopes, IConversationRepository conversations, IChangeRequestRepository requests, TimeProvider time)
    : DraftProposeTool<AppServicePrivateParameters>(guard, reads, scopes, conversations, requests, time), IAgentToolDescription
{
    public static string ToolName => "drafts_propose_appservice_private_v1";

    public static AppAction ToolAction => AppAction.ProposeDraft;

    public static string ToolDescription => DraftProposals.Describe(BlueprintRegistry.AppServicePrivate);

    public override string Name => ToolName;

    protected override Blueprint Blueprint => BlueprintRegistry.AppServicePrivate;
}

public sealed class SqlDatabasePrivateDraftTool(
    IActionGuard guard, IInventoryToolReads reads, IVisibleScopeResolver scopes, IConversationRepository conversations, IChangeRequestRepository requests, TimeProvider time)
    : DraftProposeTool<SqlDatabasePrivateParameters>(guard, reads, scopes, conversations, requests, time), IAgentToolDescription
{
    public static string ToolName => "drafts_propose_sql_database_private_v1";

    public static AppAction ToolAction => AppAction.ProposeDraft;

    public static string ToolDescription => DraftProposals.Describe(BlueprintRegistry.SqlDatabasePrivate);

    public override string Name => ToolName;

    protected override Blueprint Blueprint => BlueprintRegistry.SqlDatabasePrivate;
}

public sealed class KeyVaultPrivateDraftTool(
    IActionGuard guard, IInventoryToolReads reads, IVisibleScopeResolver scopes, IConversationRepository conversations, IChangeRequestRepository requests, TimeProvider time)
    : DraftProposeTool<KeyVaultPrivateParameters>(guard, reads, scopes, conversations, requests, time), IAgentToolDescription
{
    public static string ToolName => "drafts_propose_keyvault_private_v1";

    public static AppAction ToolAction => AppAction.ProposeDraft;

    public static string ToolDescription => DraftProposals.Describe(BlueprintRegistry.KeyVaultPrivate);

    public override string Name => ToolName;

    protected override Blueprint Blueprint => BlueprintRegistry.KeyVaultPrivate;
}
