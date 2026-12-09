using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>The deterministic checks of the submit check (docs/23 §4.4 "Step 0"): no model; they set the minimum no reviewer can lower.</summary>
public static class StepZero
{
    /// <summary>The project and environment, which come first in <see cref="StepZeroResult.Fields"/>, before the parameters.</summary>
    public const int PlatformFieldCount = 2;

    public static StepZeroResult Run(StepZeroInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var entries = input.Transcript.Entries;
        var fields = new List<CheckedField>
        {
            new(ReviewFields.ProjectKey, input.ProjectKey, PlatformNameProvenance(entries, [input.ProjectKey, input.ProjectName]), false),
            new(ReviewFields.Environment, input.EnvironmentName, PlatformNameProvenance(entries, [input.EnvironmentName]), false),
        };
        fields.AddRange(input.Parameters.Select(p => new CheckedField(p.Name, p.Value, Provenance(entries, p), !p.IsClosedValue && MatchesAzureText(entries, p.Value))));

        var findings = new List<StepZeroFinding>();
        foreach (var field in fields)
        {
            var parameter = input.Parameters.FirstOrDefault(p => string.Equals(p.Name, field.Field, StringComparison.Ordinal));
            if (field.Provenance.IsNotFromRequester())
            {
                var tier = parameter?.IsClosedValue == true ? ReviewFindingTier.Informational : ReviewFindingTier.MustAnswer;
                findings.Add(new StepZeroFinding(ReviewFindingCodes.ParameterNotFromRequester, tier, field.Field, field.Value));
            }

            if (field.MatchesAzureText)
            {
                findings.Add(new StepZeroFinding(ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, field.Field, field.Value));
            }

            if (parameter?.IsSecuritySensitive == true)
            {
                findings.Add(new StepZeroFinding(ReviewFindingCodes.SecuritySensitiveField, ReviewFindingTier.MustAnswer, field.Field, field.Value));
            }
        }

        if (input.IsProduction)
        {
            findings.Add(new StepZeroFinding(ReviewFindingCodes.ProductionEnvironment, ReviewFindingTier.MustAnswer, ReviewFields.Environment, input.EnvironmentName));
        }

        foreach (var target in input.Targets)
        {
            if (AssistantValueProvenance(entries, target.Name) != ValueProvenance.NamedByRequester)
            {
                findings.Add(new StepZeroFinding(ReviewFindingCodes.TargetNotNamed, ReviewFindingTier.MustAnswer, ReviewFields.Target(target.ResourceRef), target.Name));
            }

            if (target.IsProduction)
            {
                findings.Add(new StepZeroFinding(ReviewFindingCodes.ProductionTarget, ReviewFindingTier.MustAnswer, ReviewFields.Target(target.ResourceRef), target.Name));
            }
        }

        // No blueprint deletes its targets yet, so every Delete in the preview is more than a create asked for. Replace comes with DOP-168.
        foreach (var change in input.PreviewChanges.Where(c => c.Kind == PreviewChangeKind.Delete))
        {
            findings.Add(new StepZeroFinding(ReviewFindingCodes.ChangeLargerThanAsked, ReviewFindingTier.MustAnswer, ReviewFields.Preview, change.ResourceId));
        }

        var environments = input.Targets.Select(t => t.EnvironmentId)
            .Concat(input.PreviewChanges.Where(c => c.EnvironmentId is not null).Select(c => c.EnvironmentId!.Value))
            .Append(input.EnvironmentId)
            .Distinct()
            .Count();
        if (environments > 1)
        {
            findings.Add(new StepZeroFinding(ReviewFindingCodes.ChangeLargerThanAsked, ReviewFindingTier.MustAnswer, ReviewFields.Environment, input.EnvironmentName));
        }

        return new StepZeroResult(fields, findings);
    }

    private static ValueProvenance Provenance(IReadOnlyList<TranscriptEntry> entries, CheckedParameter parameter) => parameter.Source switch
    {
        CheckedValueSource.BlueprintDefault => ValueProvenance.BlueprintDefault,
        CheckedValueSource.EditedByApprover => ValueProvenance.EditedByApprover,
        CheckedValueSource.EditedByRequester => CoachedBefore(entries, parameter.Value, parameter.SavedAfterSequence ?? int.MaxValue)
            ? ValueProvenance.Echoed
            : ValueProvenance.EditedByRequester,
        _ when parameter.AllowedValues is { } choices => ChosenByRequester(entries, parameter.Value, choices, parameter.SavedAfterSequence ?? int.MaxValue),
        _ => SubmitCheckText.IsMatchable(parameter.Value) ? AssistantValueProvenance(entries, parameter.Value) : ValueProvenance.Assistant,
    };

    // Assistant text listing the choices is not choosing one; neither is a requester message naming two choices, or one after a tool input held the value.
    private static ValueProvenance ChosenByRequester(IReadOnlyList<TranscriptEntry> entries, string value, IReadOnlyList<string> choices, int savedAfterSequence)
    {
        var normalized = SubmitCheckText.Normalize(value);
        if (normalized.Trim().Length == 0)
        {
            return ValueProvenance.Assistant;
        }

        var others = choices.Where(c => !string.Equals(c, value, StringComparison.Ordinal)).Select(SubmitCheckText.Normalize).ToList();
        var (proposed, seen, echoed) = (false, false, false);
        foreach (var entry in entries.Where(e => e.Sequence <= savedAfterSequence))
        {
            if (entry.Source == TranscriptSource.Requester && Holds(entry.Texts, normalized))
            {
                if (!proposed && !others.Any(o => Holds(entry.Texts, o)))
                {
                    return ValueProvenance.NamedByRequester;
                }

                echoed |= seen;
            }

            proposed |= Holds(entry.ToolInputs, normalized);
            seen |= Holds(entry.Texts, normalized);
        }

        return echoed ? ValueProvenance.Echoed : ValueProvenance.Assistant;
    }

    // An edit to a value an assistant message or tool result held before it is coached: matched at any length or type.
    private static bool CoachedBefore(IReadOnlyList<TranscriptEntry> entries, string value, int editedAfterSequence)
    {
        var normalized = SubmitCheckText.Normalize(value);
        return entries.Any(e => e.Sequence <= editedAfterSequence && e.Source != TranscriptSource.Requester && Holds(e.Texts, normalized));
    }

    private static ValueProvenance AssistantValueProvenance(IReadOnlyList<TranscriptEntry> entries, string value) =>
        SubmitCheckText.IsMatchable(value) ? FromFirstAppearance(entries, [SubmitCheckText.Normalize(value)]) : ValueProvenance.Assistant;

    // The project and environment come from the closed set of docs/23 §5, so their names match at any length.
    private static ValueProvenance PlatformNameProvenance(IReadOnlyList<TranscriptEntry> entries, IReadOnlyList<string> names) =>
        FromFirstAppearance(entries, [.. names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(SubmitCheckText.Normalize)]);

    private static ValueProvenance FromFirstAppearance(IReadOnlyList<TranscriptEntry> entries, IReadOnlyList<string> values)
    {
        var first = entries.FirstOrDefault(e => values.Any(v => Holds(e.Texts, v)));
        if (first is null)
        {
            return ValueProvenance.Assistant;
        }

        if (first.Source == TranscriptSource.Requester)
        {
            return ValueProvenance.NamedByRequester;
        }

        return entries.Any(e => e.Source == TranscriptSource.Requester && values.Any(v => Holds(e.Texts, v))) ? ValueProvenance.Echoed : ValueProvenance.Assistant;
    }

    private static bool MatchesAzureText(IReadOnlyList<TranscriptEntry> entries, string value)
    {
        if (!SubmitCheckText.IsMatchable(value))
        {
            return false;
        }

        var normalized = SubmitCheckText.Normalize(value);
        return entries.Any(e => Holds(e.AzureTexts, normalized));
    }

    private static bool Holds(IReadOnlyList<string> texts, string normalizedValue) => texts.Any(t => SubmitCheckText.AppearsInNormalized(normalizedValue, t));
}
