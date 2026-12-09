using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Audit;

/// <summary>
/// What a keyed command's ledger entry records: its action, the person, and what it is about (a project, environment, member or
/// setting by <see cref="Subject"/> and <see cref="SubjectId"/>, or a change request). Fields a command doesn't use stay null.
/// </summary>
internal sealed record LedgerCommand(string Action, int ActorUserId, AuditSubject? Subject = null, int? SubjectId = null, int? ChangeRequestId = null);

/// <summary>A command key counts as done only for the same command: same action, person and subject (docs/17 "Idempotency everywhere").</summary>
internal static class LedgerCommandKeys
{
    // Property access and constructors only: the repository translates it to SQL.
    private static readonly Expression<Func<AuditEntry, LedgerKeyEntry>> Use =
        a => new LedgerKeyEntry(a.Id, a.Action, a.ActorUserId, a.Subject, a.SubjectId, a.ChangeRequestId);

    /// <returns>The id of the ledger entry this same command wrote with <paramref name="key"/>; null when the key is unused.</returns>
    /// <exception cref="DomainException">The one <paramref name="inUse"/> makes, when another command used the key.</exception>
    public static async Task<int?> EntryOfAsync(IAuditEntryRepository audit, Guid key, LedgerCommand command, Func<DomainException> inUse, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(inUse);
        var used = await audit.GetByCreationKeyAsync(key, Use, cancellationToken).ConfigureAwait(false);
        if (used is null)
        {
            return null;
        }

        return string.Equals(used.Action, command.Action, StringComparison.Ordinal)
            && used.ActorUserId == command.ActorUserId
            && used.Subject == command.Subject
            && used.SubjectId == command.SubjectId
            && used.ChangeRequestId == command.ChangeRequestId
            ? used.AuditEntryId
            : throw inUse();
    }

    private sealed record LedgerKeyEntry(int AuditEntryId, string Action, int? ActorUserId, AuditSubject? Subject, int? SubjectId, int? ChangeRequestId);
}
