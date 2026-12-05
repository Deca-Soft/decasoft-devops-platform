namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>What kind of failure a <see cref="DomainException"/> reports; each host translates it.</summary>
public enum DomainErrorKind
{
    Validation,
    NotFound,
    Forbidden,
    Conflict,
    Rule,
}

/// <summary>
/// A rule of the domain was not met. Carries a stable code so hosts can translate it
/// (UI message, ProblemDetails, agent tool error) without parsing text (docs/18).
/// </summary>
public sealed class DomainException : Exception
{
    public DomainException()
    {
        Code = "domain.error";
    }

    public DomainException(string message)
        : base(message)
    {
        Code = "domain.error";
    }

    public DomainException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = "domain.error";
    }

    public DomainException(string code, DomainErrorKind kind, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
        Kind = kind;
    }

    public string Code { get; }

    public DomainErrorKind Kind { get; } = DomainErrorKind.Rule;
}
