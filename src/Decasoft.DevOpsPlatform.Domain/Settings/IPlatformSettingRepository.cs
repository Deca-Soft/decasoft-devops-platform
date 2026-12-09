using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Settings;

public interface IPlatformSettingRepository
{
    Task<TResult?> GetAsync<TResult>(string name, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The value in force at <paramref name="atUtc"/>: of the row and its temporal history, the highest version changed at or
    /// before it. Null when the setting had no value yet, so its default applied.
    /// </summary>
    Task<TResult?> GetInForceAtAsync<TResult>(string name, DateTimeOffset atUtc, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken);

    Task<PlatformSetting?> GetForUpdateAsync(string name, CancellationToken cancellationToken);

    void Add(PlatformSetting setting);
}
