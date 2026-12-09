using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>The settings table in memory, without its history: the browser tests read and change the current value only.</summary>
internal sealed class InMemorySettings : IPlatformSettingRepository
{
    private readonly Lock _lock = new();
    private readonly List<PlatformSetting> _settings = [];
    private int _nextId = 1;

    public void ReplaceRepository(IServiceCollection services)
    {
        services.RemoveAll<IPlatformSettingRepository>();
        services.AddSingleton<IPlatformSettingRepository>(this);
    }

    public Task<TResult?> GetAsync<TResult>(string name, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_settings.Where(s => s.Name == name).AsQueryable().Select(selector).FirstOrDefault());
        }
    }

    public Task<TResult?> GetInForceAtAsync<TResult>(string name, DateTimeOffset atUtc, Expression<Func<PlatformSetting, TResult>> selector, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_settings.Where(s => s.Name == name && s.ChangedAtUtc <= atUtc).AsQueryable().Select(selector).FirstOrDefault());
        }
    }

    public Task<PlatformSetting?> GetForUpdateAsync(string name, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_settings.SingleOrDefault(s => s.Name == name));
        }
    }

    public void Add(PlatformSetting setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        lock (_lock)
        {
            typeof(PlatformSetting).GetProperty(nameof(PlatformSetting.Id))!.SetValue(setting, _nextId++);
            _settings.Add(setting);
        }
    }
}
