using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="LogicalNameTag">The resource's <c>logicalName</c> tag, when it has one.</param>
public sealed record ComparedResource(int Ref, string Name, string Type, string Location, string? LogicalNameTag);

/// <param name="Name">The environment's name; its kind is also removed from resource names.</param>
public sealed record ComparedEnvironment(string Name, string Kind, IReadOnlyList<ComparedResource> Resources);

/// <param name="Rule"><see cref="EnvironmentComparison.NameRule"/> or <see cref="EnvironmentComparison.TagRule"/>.</param>
/// <param name="Differences">Empty when type and location match; otherwise <c>type</c>, <c>location</c> or both.</param>
public sealed record ResourcePair(ComparedResource Source, ComparedResource Target, string LogicalName, string Rule, IReadOnlyList<string> Differences);

/// <param name="Side"><c>source</c> or <c>target</c>.</param>
/// <param name="Reason"><see cref="EnvironmentComparison.NoPair"/> or <see cref="EnvironmentComparison.Ambiguous"/>.</param>
public sealed record NotCompared(ComparedResource Resource, string Side, string Reason);

public sealed record ComparisonResult(IReadOnlyList<ResourcePair> Pairs, IReadOnlyList<NotCompared> NotCompared);

/// <summary>
/// Pairs two environments' resources by the automatic rule Sebs decided (DOP-202, option A): the same type and the same name
/// once the environment's own name or kind is removed as a whole token, or a <c>logicalName</c> tag both carry, which wins. A
/// resource left without a partner, or with two, is not compared: never "only in" an environment (CLAUDE.md invariant 16).
/// DOP-175's confirmed pairs come first once they exist.
/// </summary>
public static class EnvironmentComparison
{
    public const string NameRule = "name";
    public const string TagRule = "tag";
    public const string NoPair = "no_pair";
    public const string Ambiguous = "ambiguous";
    public const string LogicalNameTag = "logicalName";

    /// <summary>The fields a pair's differences look at, and the only ones.</summary>
    public static readonly IReadOnlyList<string> ComparedFields = ["type", "location"];

    private static readonly char[] Separators = ['-', '_'];

    public static ComparisonResult Compare(ComparedEnvironment source, ComparedEnvironment target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var pairs = new List<ResourcePair>();
        var notCompared = new List<NotCompared>();
        var pairedSource = new HashSet<int>();
        var pairedTarget = new HashSet<int>();
        var ambiguousSource = new HashSet<int>();
        var ambiguousTarget = new HashSet<int>();

        // The tag first: it wins over the name for every resource that carries it on both sides.
        Match(
            source.Resources.Where(r => r.LogicalNameTag is not null), target.Resources.Where(r => r.LogicalNameTag is not null),
            r => r.LogicalNameTag!.ToUpperInvariant(), r => r.LogicalNameTag!, TagRule);
        Match(
            source.Resources.Where(r => !pairedSource.Contains(r.Ref) && !ambiguousSource.Contains(r.Ref)),
            target.Resources.Where(r => !pairedTarget.Contains(r.Ref) && !ambiguousTarget.Contains(r.Ref)),
            null, null, NameRule);

        notCompared.AddRange(source.Resources.Where(r => !pairedSource.Contains(r.Ref)).Select(r => new NotCompared(r, "source", ambiguousSource.Contains(r.Ref) ? Ambiguous : NoPair)));
        notCompared.AddRange(target.Resources.Where(r => !pairedTarget.Contains(r.Ref)).Select(r => new NotCompared(r, "target", ambiguousTarget.Contains(r.Ref) ? Ambiguous : NoPair)));
        return new ComparisonResult(pairs, notCompared);

        void Match(IEnumerable<ComparedResource> from, IEnumerable<ComparedResource> to, Func<ComparedResource, string>? tagKey, Func<ComparedResource, string>? tagName, string rule)
        {
            string KeyIn(ComparedResource r, ComparedEnvironment environment) =>
                tagKey?.Invoke(r) ?? $"{r.Type.ToUpperInvariant()}|{LogicalName(r.Name, environment)}";

            var sourceByKey = from.GroupBy(r => KeyIn(r, source)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var targetByKey = to.GroupBy(r => KeyIn(r, target)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            foreach (var (key, fromSide) in sourceByKey)
            {
                if (!targetByKey.TryGetValue(key, out var toSide))
                {
                    continue;
                }

                if (fromSide.Count > 1 || toSide.Count > 1)
                {
                    ambiguousSource.UnionWith(fromSide.Select(r => r.Ref));
                    ambiguousTarget.UnionWith(toSide.Select(r => r.Ref));
                    continue;
                }

                var (s, t) = (fromSide[0], toSide[0]);
                if (rule == NameRule && s.LogicalNameTag is not null && t.LogicalNameTag is not null)
                {
                    // Both tagged, with different values: the tags say they are not the same resource.
                    continue;
                }

                pairedSource.Add(s.Ref);
                pairedTarget.Add(t.Ref);
                pairs.Add(new ResourcePair(s, t, tagName?.Invoke(s) ?? LogicalName(s.Name, source), rule, Differences(s, t)));
            }
        }
    }

    /// <summary>
    /// The name without every whole token equal to the environment's name or kind, tokens split at <c>-</c> and <c>_</c>. Each
    /// token removed takes one separator with it; the separators left keep their characters, so <c>a_b-dev</c> is <c>A_B</c>.
    /// </summary>
    public static string LogicalName(string name, ComparedEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(environment);
        var kept = new StringBuilder(name.Length);
        var keptAny = false;
        var removed = false;
        var start = 0;
        for (var end = 0; end <= name.Length; end++)
        {
            if (end < name.Length && Array.IndexOf(Separators, name[end]) < 0)
            {
                continue;
            }

            var token = name[start..end];
            if (string.Equals(token, environment.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(token, environment.Kind, StringComparison.OrdinalIgnoreCase))
            {
                removed = true;
            }
            else
            {
                if (keptAny)
                {
                    kept.Append(name[start - 1]);
                }

                kept.Append(token);
                keptAny = true;
            }

            start = end + 1;
        }

        return removed && keptAny ? kept.ToString().ToUpperInvariant() : name.ToUpperInvariant();
    }

    /// <returns>The <c>logicalName</c> tag's value in the stored tags, matched by key ignoring case; null without one.</returns>
    public static string? LogicalNameOf(string tagsJson)
    {
        using var document = JsonDocument.Parse(string.IsNullOrEmpty(tagsJson) ? "{}" : tagsJson);
        return document.RootElement.ValueKind != JsonValueKind.Object ? null : document.RootElement.EnumerateObject()
            .Where(t => string.Equals(t.Name, LogicalNameTag, StringComparison.OrdinalIgnoreCase) && t.Value.ValueKind == JsonValueKind.String && t.Value.GetString()!.Length > 0)
            .Select(t => t.Value.GetString())
            .FirstOrDefault();
    }

    private static List<string> Differences(ComparedResource source, ComparedResource target)
    {
        var differences = new List<string>();
        if (!string.Equals(source.Type, target.Type, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add("type");
        }

        if (!string.Equals(source.Location, target.Location, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add("location");
        }

        return differences;
    }
}
