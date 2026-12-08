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

    // Not TemporalAll(): FOR SYSTEM_TIME leaves out a history row whose period has no length, which two changes within one tick
    // of the server's clock make (learn.microsoft.com/sql/relational-databases/tables/temporal/overview). Each change raises
    // Version, so the row and its history hold one version each and the highest number is the latest.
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
