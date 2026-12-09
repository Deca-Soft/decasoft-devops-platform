using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>What the requester's view shows beside a finding (docs/23 §13): the field's value and the message it refers to.</summary>
internal static class FindingSources
{
    public static string? ValueOf(ChainFinding finding, ReviewedVersion version, StepZeroResult zero)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(zero);
        if (zero.Findings.FirstOrDefault(z => z.SubjectSha256.AsSpan().SequenceEqual(finding.Subject)) is { } same)
        {
            return same.Value;
        }

        if (zero.Fields.FirstOrDefault(f => string.Equals(f.Field, finding.Field, StringComparison.Ordinal)) is { } field)
        {
            return field.Value;
        }

        return version.Draft.Targets.FirstOrDefault(t => string.Equals(ReviewFields.Target(t.ResourceRef), finding.Field, StringComparison.Ordinal))?.Name;
    }

    /// <summary>The sequence of the chat line to link: a reviewer's first message ref, else the value's first appearance.</summary>
    public static int? SequenceOf(ChainFinding finding, string? evidenceRefsJson, string? value, SubmitCheckTranscript transcript)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(transcript);
        var entries = transcript.Entries;
        foreach (var reference in Refs(evidenceRefsJson))
        {
            if (reference.Kind == "user_message" && reference.Sequence is { } sequence && entries.Any(e => e.Sequence == sequence && e.Source == TranscriptSource.Requester))
            {
                return sequence;
            }

            if (reference.Kind == "tool_result" && entries.FirstOrDefault(e => e.Source == TranscriptSource.ToolResult && e.ToolUseId == reference.ToolUseId) is { } result)
            {
                return ToolUseLine(result);
            }
        }

        if (value is null || !SubmitCheckText.IsMatchable(value))
        {
            return null;
        }

        var azure = finding.Code == ReviewFindingCodes.ValueFromAzureText;
        var first = entries.FirstOrDefault(e => (azure ? e.AzureTexts : e.Texts).Any(t => SubmitCheckText.AppearsIn(value, t)));
        return first is null ? null : first.Source == TranscriptSource.ToolResult ? ToolUseLine(first) : first.Sequence;
    }

    // A tool result is never a chat line: it follows, in the next row, the assistant's tool_use, which the chat shows as a status line.
    private static int ToolUseLine(TranscriptEntry result) => result.Sequence - 1;

    private static List<EvidenceRef> Refs(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<EvidenceRef>>(json, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record EvidenceRef(string? Kind, int? Sequence, string? ToolUseId, string? Path);
}
