using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;

namespace Decasoft.DevOpsPlatform.Application.Settings;

/// <param name="Version">0 while the setting has no row and reads as its default.</param>
public sealed record SettingState<T>(T Value, int Version, DateTimeOffset? ChangedAtUtc);

/// <param name="CommandKey">The command's own key: a retry of the same command finds the ledger row its first attempt wrote.</param>
/// <param name="Reason">Already checked by the caller: required, trimmed, and scanned for secrets.</param>
public sealed record SettingWrite<T>(SettingDefinition<T> Setting, Guid CommandKey, int ActorUserId, int ExpectedVersion, T Value, string Reason)
    where T : notnull;

public enum SettingWriteOutcome
{
    Written = 1,

    /// <summary>The same command had written it before: a retry, or a commit whose answer was lost.</summary>
    AlreadyWritten = 2,

    /// <summary>The setting already held the value: nothing was written or audited.</summary>
    AlreadyInPlace = 3,
}

/// <summary>
/// Reads and writes platform settings for services that authorize the caller first. Every write is audited with the value
/// before and after and its reason, in the same transaction; once the setting has a row, the ledger row is saved before the value changes.
/// </summary>
public sealed class SettingStore(IPlatformSettingRepository settings, IAuditEntryRepository audit, IUnitOfWork unitOfWork, TimeProvider time)
{
    public async Task<SettingState<T>> ReadAsync<T>(SettingDefinition<T> setting, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(setting);
        var stored = await settings.GetAsync(setting.Name, SettingProjections.Stored, cancellationToken).ConfigureAwait(false);
        return stored is null
            ? new SettingState<T>(setting.Default, 0, null)
            : new SettingState<T>(SettingDefinition<T>.FromJson(stored.ValueJson), stored.Version, stored.ChangedAtUtc);
    }

    /// <summary>The value in force at <paramref name="atUtc"/>, such as an operation's creation time: a change applies to what is created after it.</summary>
    public async Task<T> ReadInForceAtAsync<T>(SettingDefinition<T> setting, DateTimeOffset atUtc, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(setting);
        var stored = await settings.GetInForceAtAsync(setting.Name, atUtc, SettingProjections.Stored, cancellationToken).ConfigureAwait(false);
        return stored is null ? setting.Default : SettingDefinition<T>.FromJson(stored.ValueJson);
    }

    /// <exception cref="DomainException">
    /// The code of the first save-time rule the value breaks; <see cref="SettingErrorCodes.VersionConflict"/> when the setting is
    /// not at <see cref="SettingWrite{T}.ExpectedVersion"/> or another write got in first; <see cref="SettingErrorCodes.CreationKeyInUse"/>
    /// when another command used the key.
    /// </exception>
    public async Task<SettingWriteOutcome> WriteAsync<T>(SettingWrite<T> write, CancellationToken cancellationToken)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentException.ThrowIfNullOrWhiteSpace(write.Reason);
        if (write.CommandKey == Guid.Empty)
        {
            throw new DomainException(SettingErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A setting change needs a command key.");
        }

        var errors = write.Setting.Validate(write.Value);
        if (errors.Count > 0)
        {
            throw new DomainException(
                errors[0].Code,
                DomainErrorKind.Validation,
                $"The value of {write.Setting.Name} is not valid: {string.Join(", ", errors.Select(error => $"{error.Field} {error.Code}"))}.");
        }

        var valueJson = SettingDefinition<T>.ToJson(write.Value);
        var outcome = SettingWriteOutcome.Written;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    var row = await settings.GetForUpdateAsync(write.Setting.Name, ct).ConfigureAwait(false);
                    if (await audit.GetByCreationKeyAsync(write.CommandKey, SettingProjections.KeyUse, ct).ConfigureAwait(false) is { } used)
                    {
                        outcome = row is not null && IsThisCommand(used, write, row.Id) ? SettingWriteOutcome.AlreadyWritten : throw KeyInUse();
                        return;
                    }

                    if (write.ExpectedVersion != (row?.Version ?? 0))
                    {
                        throw SettingErrorCodes.Conflict();
                    }

                    var before = Before(write.Setting, row);
                    if (string.Equals(before.ValueJson, valueJson, StringComparison.Ordinal))
                    {
                        outcome = SettingWriteOutcome.AlreadyInPlace;
                        return;
                    }

                    var now = time.GetUtcNow();
                    if (row is null)
                    {
                        var created = PlatformSetting.Create(write.ExpectedVersion, write.Setting.Name, valueJson, write.ActorUserId, now);
                        settings.Add(created);
                        // The ledger names the setting by its id, which only the insert gives.
                        await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        audit.Add(Entry(write, created.Id, before.Ledger, valueJson, now));
                    }
                    else
                    {
                        audit.Add(Entry(write, row.Id, before.Ledger, valueJson, now));
                        await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        row.Change(write.ExpectedVersion, valueJson, write.ActorUserId, now);
                    }

                    outcome = SettingWriteOutcome.Written;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException exception) when (exception.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            // Another first write inserted the row, or another change saved since this one loaded it: the Admin reads again.
            throw SettingErrorCodes.Conflict();
        }

        return outcome;
    }

    private static bool IsThisCommand<T>(SettingKeyUse used, SettingWrite<T> write, int settingId)
        where T : notnull =>
        string.Equals(used.Action, AuditEntry.SettingChanged, StringComparison.Ordinal)
        && used.Subject == AuditSubject.Setting
        && used.SubjectId == settingId
        && used.ActorUserId == write.ActorUserId;

    // A stored value that can't be read still gets replaced, and the ledger keeps its text as it was.
    private static (string? ValueJson, JsonNode? Ledger) Before<T>(SettingDefinition<T> setting, PlatformSetting? row)
        where T : notnull
    {
        if (row is null)
        {
            var json = SettingDefinition<T>.ToJson(setting.Default);
            return (json, JsonNode.Parse(json));
        }

        try
        {
            var json = SettingDefinition<T>.ToJson(SettingDefinition<T>.FromJson(row.ValueJson));
            return (json, JsonNode.Parse(json));
        }
        catch (DomainException exception) when (exception.Code == SettingErrorCodes.ValueUnreadable)
        {
            return (null, JsonValue.Create(row.ValueJson));
        }
    }

    private static AuditEntry Entry<T>(SettingWrite<T> write, int settingId, JsonNode? before, string afterJson, DateTimeOffset now)
        where T : notnull
    {
        var change = new JsonObject
        {
            ["setting"] = write.Setting.Name,
            ["before"] = before,
            ["after"] = JsonNode.Parse(afterJson),
            ["reason"] = write.Reason,
        };
        return AuditEntry.SettingChange(write.CommandKey, write.ActorUserId, settingId, change.ToJsonString(), now);
    }

    private static DomainException KeyInUse() =>
        new(SettingErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "That command key was used for another change.");
}

internal sealed record StoredSetting(string ValueJson, int Version, DateTimeOffset ChangedAtUtc);

internal sealed record SettingKeyUse(string Action, AuditSubject? Subject, int? SubjectId, int? ActorUserId);

// Property access and constructors only: the repositories translate these to SQL.
internal static class SettingProjections
{
    public static readonly Expression<Func<PlatformSetting, StoredSetting>> Stored = s => new StoredSetting(s.ValueJson, s.Version, s.ChangedAtUtc);

    public static readonly Expression<Func<AuditEntry, SettingKeyUse>> KeyUse = a => new SettingKeyUse(a.Action, a.Subject, a.SubjectId, a.ActorUserId);
}
