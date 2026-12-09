using System.Linq.Expressions;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Settings;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Settings;

/// <summary>
/// The settings table, its temporal history and the audit ledger in memory. Like EF, a load for update hands out a copy, and a
/// save refuses a row another writer changed since it was loaded; a failed transaction leaves nothing behind.
/// </summary>
internal sealed class FakeSettingStore : IPlatformSettingRepository, IAuditEntryRepository, IUnitOfWork
{
    private readonly Dictionary<string, StoredRow> _rows = new(StringComparer.Ordinal);
    private readonly List<(PlatformSetting Entity, int LoadedVersion)> _tracked = [];
    private readonly List<PlatformSetting> _added = [];
    private readonly List<AuditEntry> _pendingAudit = [];
    private int _nextId = 1;
    private int _nextAuditId = 1;

    public List<AuditEntry> Audit { get; } = [];

    /// <summary>Every value saved, the table's row and its history table together.</summary>
    public List<StoredRow> Versions { get; } = [];

    /// <summary>At each save: the ledger's actions so far, then each setting's value.</summary>
    public List<string> Saves { get; } = [];

    /// <summary>Every call that reads or writes the store.</summary>
    public int Touches { get; private set; }

    /// <summary>The next commit goes through and its answer is lost: the operation runs again, as the execution strategy does.</summary>
    public bool LoseNextCommitAnswer { get; set; }

    public static PlatformSettings Settings(FakeSettingStore store, TimeProvider time, int userId, params string[] roles)
    {
        var user = new RequestUser(userId, roles);
        return Settings(store, time, user, new TokenRoleGuard(user));
    }

    public static PlatformSettings Settings(FakeSettingStore store, TimeProvider time, ICurrentUser user, IActionGuard guard) =>
        new(Store(store, time), new RoleAuthorizer(user), guard, user, new SecretScanner(CanarySet.None, new FakeTimeProvider()));

    public static SettingStore Store(FakeSettingStore store, TimeProvider time) => new(store, store, store, time);

    public static JsonElement ChangeOf(AuditEntry entry) => JsonDocument.Parse(entry.ChangeJson!).RootElement;

    /// <summary>A value another process committed, with no ledger row of this test's own.</summary>
    public void Seed(string name, string valueJson, DateTimeOffset changedAtUtc)
    {
        var id = _rows.TryGetValue(name, out var existing) ? existing.Id : _nextId++;
        var row = new StoredRow(id, name, valueJson, changedAtUtc, ChangedByUserId: 1, Version: (existing?.Version ?? 0) + 1);
        _rows[name] = row;
        Versions.Add(row);
    }

    public Task<TResult?> GetAsync<TResult>(string name, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        Touches++;
        return Task.FromResult(_rows.TryGetValue(name, out var row) ? selector.Compile()(Materialize(row)) : default);
    }

    public Task<TResult?> GetInForceAtAsync<TResult>(string name, DateTimeOffset atUtc, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        Touches++;
        return Task.FromResult(Versions.Where(v => v.Name == name && v.ChangedAtUtc <= atUtc).MaxBy(v => v.Version) is { } row ? selector.Compile()(Materialize(row)) : default);
    }

    public Task<PlatformSetting?> GetForUpdateAsync(string name, CancellationToken cancellationToken)
    {
        Touches++;
        if (!_rows.TryGetValue(name, out var row))
        {
            return Task.FromResult<PlatformSetting?>(null);
        }

        var entity = Materialize(row);
        _tracked.Add((entity, row.Version));
        return Task.FromResult<PlatformSetting?>(entity);
    }

    public void Add(PlatformSetting setting)
    {
        Touches++;
        _added.Add(setting);
    }

    public void Add(AuditEntry entry)
    {
        Touches++;
        _pendingAudit.Add(entry);
    }

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken)
    {
        Touches++;
        return Task.FromResult(Audit.Any(a => a.CreationKey == creationKey));
    }

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken)
    {
        Touches++;
        return Task.FromResult(Audit.Where(a => a.CreationKey == creationKey).AsQueryable().Select(selector).FirstOrDefault());
    }

    public Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SaveAsync(CancellationToken cancellationToken)
    {
        Touches++;
        foreach (var entity in _added)
        {
            if (_rows.ContainsKey(entity.Name))
            {
                throw Refused(PersistenceErrorCodes.DuplicateKey);
            }

            typeof(PlatformSetting).GetProperty(nameof(PlatformSetting.Id))!.SetValue(entity, _nextId++);
            Store(entity);
            _tracked.Add((entity, entity.Version));
        }

        _added.Clear();
        for (var index = 0; index < _tracked.Count; index++)
        {
            var (entity, loaded) = _tracked[index];
            if (entity.Version == loaded)
            {
                continue;
            }

            if (_rows[entity.Name].Version != loaded)
            {
                throw Refused(PersistenceErrorCodes.ConcurrencyConflict);
            }

            Store(entity);
            _tracked[index] = (entity, entity.Version);
        }

        foreach (var entry in _pendingAudit)
        {
            if (Audit.Any(a => a.CreationKey == entry.CreationKey))
            {
                throw Refused(PersistenceErrorCodes.DuplicateKey);
            }

            typeof(AuditEntry).GetProperty(nameof(AuditEntry.Id))!.SetValue(entry, _nextAuditId++);
            Audit.Add(entry);
        }

        _pendingAudit.Clear();
        Saves.Add(string.Join('|', [string.Join(',', Audit.Select(a => a.Action)), .. _rows.Values.OrderBy(r => r.Name, StringComparer.Ordinal).Select(r => $"{r.Name}={r.ValueJson}")]));
        return Task.CompletedTask;
    }

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        Touches++;
        var rows = new Dictionary<string, StoredRow>(_rows, StringComparer.Ordinal);
        List<AuditEntry> audit = [.. Audit];
        List<StoredRow> versions = [.. Versions];
        try
        {
            Forget();
            await operation(cancellationToken);
            await SaveAsync(cancellationToken);
        }
        catch
        {
            _rows.Clear();
            foreach (var (name, row) in rows)
            {
                _rows[name] = row;
            }

            Audit.Clear();
            Audit.AddRange(audit);
            Versions.Clear();
            Versions.AddRange(versions);
            Forget();
            throw;
        }

        if (LoseNextCommitAnswer)
        {
            LoseNextCommitAnswer = false;
            await ExecuteInTransactionAsync(operation, cancellationToken);
        }
    }

    private void Store(PlatformSetting entity)
    {
        var row = new StoredRow(entity.Id, entity.Name, entity.ValueJson, entity.ChangedAtUtc, entity.ChangedByUserId, entity.Version);
        _rows[entity.Name] = row;
        Versions.Add(row);
    }

    private DomainException Refused(string code)
    {
        Forget();
        return new DomainException(code, DomainErrorKind.Conflict, "Refused by the store.");
    }

    private void Forget()
    {
        _tracked.Clear();
        _added.Clear();
        _pendingAudit.Clear();
    }

    private static PlatformSetting Materialize(StoredRow row)
    {
        var entity = (PlatformSetting)Activator.CreateInstance(typeof(PlatformSetting), nonPublic: true)!;
        Set(entity, nameof(PlatformSetting.Id), row.Id);
        Set(entity, nameof(PlatformSetting.Name), row.Name);
        Set(entity, nameof(PlatformSetting.ValueJson), row.ValueJson);
        Set(entity, nameof(PlatformSetting.ChangedAtUtc), row.ChangedAtUtc);
        Set(entity, nameof(PlatformSetting.ChangedByUserId), row.ChangedByUserId);
        Set(entity, nameof(PlatformSetting.Version), row.Version);
        return entity;
    }

    private static void Set(PlatformSetting entity, string property, object? value) =>
        typeof(PlatformSetting).GetProperty(property)!.SetValue(entity, value);

    internal sealed record StoredRow(int Id, string Name, string ValueJson, DateTimeOffset ChangedAtUtc, int ChangedByUserId, int Version);
}
