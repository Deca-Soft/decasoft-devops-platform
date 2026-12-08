using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Settings;

internal sealed class PlatformSettingRepository(PlatformDbContext db) : IPlatformSettingRepository
{
    private const string Columns = "[Id], [Name], [ValueJson], [ChangedAtUtc], [ChangedByUserId], [Version], [PeriodEnd], [PeriodStart]";

    private const string RowAndHistory = $"SELECT {Columns} FROM [PlatformSettings] UNION ALL SELECT {Columns} FROM [PlatformSettingsHistory]";

    public Task<TResult?> GetAsync<TResult>(string name, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<PlatformSetting>()
            .Where(s => s.Name == name)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    // Not TemporalAll(): FOR SYSTEM_TIME leaves out history rows whose period has no length, as two changes in one clock tick
    // make (learn.microsoft.com/sql/relational-databases/tables/temporal/overview).
    public Task<TResult?> GetInForceAtAsync<TResult>(string name, DateTimeOffset atUtc, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<PlatformSetting>()
            .FromSqlRaw(RowAndHistory)
            .Where(s => s.Name == name && s.ChangedAtUtc <= atUtc)
            .OrderByDescending(s => s.Version)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<PlatformSetting?> GetForUpdateAsync(string name, CancellationToken cancellationToken) =>
        db.Set<PlatformSetting>().AsTracking().FirstOrDefaultAsync(s => s.Name == name, cancellationToken);

    public void Add(PlatformSetting setting) => db.Set<PlatformSetting>().Add(setting);
}
