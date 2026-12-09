using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>What a reviewer's refs may point at: the fields of the version, the requester's messages and, for reviewer 1, the tool results it read.</summary>
public sealed record ReviewOutputContext(IReadOnlySet<string> Fields, IReadOnlySet<int> RequesterSequences, IReadOnlySet<string> ToolUseIds, IReadOnlySet<int> Reviewer2FindingIds);

public sealed record ValidatedFinding(string Code, string Field, string EvidenceRefsJson);

public sealed record ValidatedDispute(int FindingId, string EvidenceRefsJson);

/// <param name="Failed">The whole output failed the schema: the step is <see cref="ReviewStepOutcome.Failed"/>.</param>
public sealed record ReviewOutputCheck(bool Failed, IReadOnlyList<ValidatedFinding> Findings, IReadOnlyList<ValidatedDispute> Disputes, int RefusedCount);

/// <summary>The Web host's check of a reviewer's answer (docs/23 §4.4 "Validation"); a refused finding is counted, never stored.</summary>
public static class ReviewOutputValidator
{
    private static readonly string[] FindingProperties = ["code", "field", "evidenceRefs"];
    private static readonly string[] DisputeProperties = ["findingId", "evidenceRefs"];
    private static readonly string[] RefProperties = ["kind", "sequence", "toolUseId", "path"];
    private static readonly string[] RootProperties = ["findings", "disputes"];

    public static ReviewOutputCheck Validate(string outputJson, ReviewerRole role, ReviewOutputContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(outputJson);
        }
        catch (JsonException)
        {
            return FailedCheck;
        }

        using (document)
        {
            var root = document.RootElement;
            if (!HasExactly(root, RootProperties) || !Shaped(root.GetProperty("findings"), FindingProperties, "code", "field")
                || !Shaped(root.GetProperty("disputes"), DisputeProperties, null, null))
            {
                return FailedCheck;
            }

            var refused = 0;
            var findings = new List<ValidatedFinding>();
            foreach (var finding in root.GetProperty("findings").EnumerateArray())
            {
                var code = finding.GetProperty("code").GetString()!;
                var field = finding.GetProperty("field").GetString()!;
                var refs = finding.GetProperty("evidenceRefs");
                if (ReviewFindingCodes.ReviewerCodes.Contains(code, StringComparer.Ordinal) && context.Fields.Contains(field) && RefsValid(refs, role, context)
                    && (refs.GetArrayLength() > 0 || ReviewFindingCodes.IsAbsence(code))
                    && (!ReviewFindingCodes.NeedsRequesterMessage(code) || refs.EnumerateArray().Any(r => r.GetProperty("kind").GetString() == "user_message")))
                {
                    findings.Add(new ValidatedFinding(code, field, refs.GetRawText()));
                }
                else
                {
                    refused++;
                }
            }

            var disputes = new List<ValidatedDispute>();
            foreach (var dispute in root.GetProperty("disputes").EnumerateArray())
            {
                var refs = dispute.GetProperty("evidenceRefs");
                if (role.Step() == ReviewChainRules.LastStep && dispute.GetProperty("findingId").TryGetInt32(out var id)
                    && context.Reviewer2FindingIds.Contains(id) && refs.GetArrayLength() > 0 && RefsValid(refs, role, context))
                {
                    disputes.Add(new ValidatedDispute(id, refs.GetRawText()));
                }
                else
                {
                    refused++;
                }
            }

            return new ReviewOutputCheck(false, findings, disputes, refused);
        }
    }

    private static ReviewOutputCheck FailedCheck { get; } = new(true, [], [], 0);

    private static bool RefsValid(JsonElement refs, ReviewerRole role, ReviewOutputContext context) =>
        refs.GetRawText().Length <= ReviewFinding.EvidenceRefsMaxLength && refs.EnumerateArray().All(r =>
        {
            var sequence = r.GetProperty("sequence");
            var toolUseId = r.GetProperty("toolUseId");
            var path = r.GetProperty("path");
            return r.GetProperty("kind").GetString() switch
            {
                "user_message" => role.Side() == ReviewSide.Requester && sequence.TryGetInt32(out var s) && context.RequesterSequences.Contains(s)
                    && toolUseId.ValueKind == JsonValueKind.Null && path.ValueKind == JsonValueKind.Null,
                "tool_result" => role == ReviewerRole.Requester1 && sequence.ValueKind == JsonValueKind.Null
                    && toolUseId.GetString() is { } id && context.ToolUseIds.Contains(id) && path.GetString() is { Length: > 0 },
                "draft_field" => sequence.ValueKind == JsonValueKind.Null && toolUseId.ValueKind == JsonValueKind.Null
                    && path.GetString() is { } field && context.Fields.Contains(field),
                _ => false,
            };
        });

    private static bool Shaped(JsonElement array, string[] properties, string? stringProperty, string? otherStringProperty) =>
        array.ValueKind == JsonValueKind.Array
        && array.EnumerateArray().All(item =>
            HasExactly(item, properties)
            && (stringProperty is null || item.GetProperty(stringProperty).ValueKind == JsonValueKind.String)
            && (otherStringProperty is null || item.GetProperty(otherStringProperty).ValueKind == JsonValueKind.String)
            && (!item.TryGetProperty("findingId", out var id) || id.ValueKind == JsonValueKind.Number)
            && item.GetProperty("evidenceRefs") is { ValueKind: JsonValueKind.Array } refs
            && refs.EnumerateArray().All(r => HasExactly(r, RefProperties)
                && r.GetProperty("kind").ValueKind == JsonValueKind.String
                && r.GetProperty("sequence").ValueKind is JsonValueKind.Number or JsonValueKind.Null
                && r.GetProperty("toolUseId").ValueKind is JsonValueKind.String or JsonValueKind.Null
                && r.GetProperty("path").ValueKind is JsonValueKind.String or JsonValueKind.Null));

    private static bool HasExactly(JsonElement element, string[] properties) =>
        element.ValueKind == JsonValueKind.Object
        && element.EnumerateObject().Count() == properties.Length
        && properties.All(p => element.TryGetProperty(p, out _));
}
