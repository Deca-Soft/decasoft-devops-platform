using System.Reflection;

namespace Decasoft.DevOpsPlatform.WebTests;

internal static class CountingPort
{
    public static (T Port, CountingPort<T> Counter) Create<T>()
        where T : class
    {
        var port = DispatchProxy.Create<T, CountingPort<T>>();
        return (port, (CountingPort<T>)(object)port);
    }
}

// DispatchProxy builds a type that derives from this one at run time, so it can't be sealed.
public class CountingPort<T> : DispatchProxy
    where T : class
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Interlocked.Increment(ref _calls);
        throw new InvalidOperationException($"{typeof(T).Name}.{targetMethod?.Name} was called before the role check.");
    }
}
