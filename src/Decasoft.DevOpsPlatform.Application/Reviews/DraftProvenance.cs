using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

internal sealed record StoredRow(int Sequence, MessageOrigin Origin, string ContentJson, DateTimeOffset CreatedAtUtc);

/// <summary>
/// The provenance and <c>matches_azure_text</c> of a draft's fields as the submit check computes them, so <c>drafts_get_v1</c>
/// and the panel show the same values (docs/23 §4.4 "Provenance").
/// </summary>
public static class DraftProvenance
{
    /// <summary>Rows read per conversation: 40 typed messages with their model calls and tool results stay far below it.</summary>
    public const int MaxTranscriptRows = 2_000;

    /// <param name="savedAfterSequence">For a draft saved as it stands, <see cref="SequenceAt"/> its request version's creation; otherwise null.</param>
    /// <returns>The parameters' fields, in the draft's order.</returns>
    public static IReadOnlyList<CheckedField> Check(ConversationDraft draft, string projectName, IReadOnlyList<TranscriptRow> rows, int? savedAfterSequence)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var blueprint = BlueprintRegistry.Find(draft.BlueprintKey, draft.BlueprintVersion);
        var parameters = draft.Parameters.Select(p =>
        {
            var field = blueprint?.Fields.FirstOrDefault(f => string.Equals(f.Name, p.Name, StringComparison.Ordinal));
            return new CheckedParameter(p.Name, p.Value, Source(p.Source), savedAfterSequence, (field as ChoiceField)?.AllowedValues, field?.IsSecuritySensitive ?? false);
        }).ToList();
        var input = new StepZeroInput(
            SubmitCheckTranscript.Read(rows), draft.ProjectKey, projectName, draft.EnvironmentId, draft.EnvironmentName, draft.IsProduction, parameters, [], []);
        return [.. StepZero.Run(input).Fields.Skip(StepZero.PlatformFieldCount)];
    }

    /// <returns>The conversation's rows in sequence order, at most <see cref="MaxTranscriptRows"/>.</returns>
    internal static async Task<List<StoredRow>> ReadRowsAsync(IConversationRepository conversations, int conversationId, int ownerUserId, CancellationToken cancellationToken)
    {
        var rows = new List<StoredRow>();
        while (rows.Count < MaxTranscriptRows)
        {
            var after = rows.Count == 0 ? 0 : rows[^1].Sequence;
            var page = await conversations.ListOwnedMessagesAsync(
                conversationId, ownerUserId, after, int.MaxValue, ConversationMessage.ReadMaxCount, m => new StoredRow(m.Sequence, m.Origin, m.ContentJson, m.CreatedAtUtc), cancellationToken)
                .ConfigureAwait(false);
            rows.AddRange(page);
            if (page.Count < ConversationMessage.ReadMaxCount)
            {
                break;
            }
        }

        return rows;
    }

    /// <returns>The conversation's last sequence at <paramref name="savedAtUtc"/>: what the transcript held before the edit or the save.</returns>
    internal static int SequenceAt(List<StoredRow> rows, DateTimeOffset savedAtUtc) =>
        rows.Where(r => r.CreatedAtUtc <= savedAtUtc).Select(r => r.Sequence).DefaultIfEmpty(0).Max();

    private static CheckedValueSource Source(DraftValueSource source) => source switch
    {
        DraftValueSource.EditedByRequester => CheckedValueSource.EditedByRequester,
        DraftValueSource.BlueprintDefault => CheckedValueSource.BlueprintDefault,
        _ => CheckedValueSource.Assistant,
    };
}
