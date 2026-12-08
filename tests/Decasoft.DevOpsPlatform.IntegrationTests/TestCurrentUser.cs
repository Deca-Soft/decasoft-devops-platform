using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>The person of the next scope: set before an operation runs, like the circuit runner copies the circuit's user.</summary>
internal sealed class TestCurrentUser : ICurrentUser
{
    public int UserId { get; set; }

    public Guid ObjectId { get; set; } = Guid.NewGuid();

    public IReadOnlyList<string> Roles { get; set; } = [];

    public DateTimeOffset? SessionIssuedAtUtc { get; set; }
}
