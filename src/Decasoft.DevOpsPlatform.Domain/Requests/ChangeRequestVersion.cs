using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>Who gave a parameter its value (docs/23 §4.4); the submit check derives the rest from the transcript.</summary>
public enum ParameterProvenance
{
    Person = 1,
    Assistant = 2,
    BlueprintDefault = 3,
}

/// <summary>A blueprint parameter of a new version and where its value came from; the value itself is in the bundle.</summary>
public sealed record ParameterSource(string Name, ParameterProvenance Provenance);

/// <summary>
/// One version of a change request: the approval bundle's hash and where each parameter came from. Inserted once; the only
/// later change is the superseded mark, set when a newer version replaces an approved one.
/// </summary>
public sealed partial class ChangeRequestVersion
{
    public const int BundleHashLength = 64;

    private readonly List<ChangeRequestParameter> _parameters = [];

    private ChangeRequestVersion()
    {
    }

    public int Id { get; private set; }

    public int ChangeRequestId { get; private set; }

    public Guid CreationKey { get; private set; }

    public int Number { get; private set; }

    /// <summary>Lower-case hex SHA-256 of the approval bundle (DOP-97).</summary>
    public string BundleHash { get; private set; } = string.Empty;

    public int AuthorUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>Set when a newer version replaced this one while it was approved: that approval no longer counts.</summary>
    public DateTimeOffset? SupersededAtUtc { get; private set; }

    public IReadOnlyCollection<ChangeRequestParameter> Parameters => _parameters;

    public static bool IsBundleHash(string? value) => value is not null && BundleHashPattern().IsMatch(value);

    internal static ChangeRequestVersion Create(int changeRequestId, Guid creationKey, int number, int authorUserId, string bundleHash, IReadOnlyList<ParameterSource> parameters, DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ChangeRequest.RequireKey(creationKey);
        if (authorUserId < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A version needs its author.");
        }

        if (!IsBundleHash(bundleHash))
        {
            throw new DomainException(ChangeRequestErrorCodes.BundleHashInvalid, DomainErrorKind.Validation, "A bundle hash is a SHA-256 in 64 lower-case hex digits.");
        }

        if (parameters.Count > ChangeRequestParameter.MaxCount
            || parameters.Select(p => p?.Name).Distinct(StringComparer.Ordinal).Count() != parameters.Count)
        {
            throw ChangeRequestParameter.Invalid();
        }

        var version = new ChangeRequestVersion
        {
            ChangeRequestId = changeRequestId,
            CreationKey = creationKey,
            Number = number,
            AuthorUserId = authorUserId,
            BundleHash = bundleHash,
            CreatedAtUtc = createdAtUtc.ToUniversalTime(),
        };
        version._parameters.AddRange(parameters.Select(ChangeRequestParameter.Create));
        return version;
    }

    internal void Supersede(DateTimeOffset supersededAtUtc) => SupersededAtUtc ??= supersededAtUtc.ToUniversalTime();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex BundleHashPattern();
}

public sealed partial class ChangeRequestParameter
{
    public const int NameMaxLength = 64;
    public const int MaxCount = 64;

    private ChangeRequestParameter()
    {
    }

    public int Id { get; private set; }

    public int ChangeRequestVersionId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public ParameterProvenance Provenance { get; private set; }

    internal static ChangeRequestParameter Create(ParameterSource source) =>
        source is not null && NamePattern().IsMatch(source.Name ?? string.Empty) && Enum.IsDefined(source.Provenance)
            ? new ChangeRequestParameter { Name = source.Name!, Provenance = source.Provenance }
            : throw Invalid();

    internal static DomainException Invalid() =>
        new(ChangeRequestErrorCodes.ParameterInvalid, DomainErrorKind.Validation, $"Parameters are up to {MaxCount} distinct names of letters, digits and underscores, each with a known provenance.");

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
