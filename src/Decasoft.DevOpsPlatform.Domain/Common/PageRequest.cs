namespace Decasoft.DevOpsPlatform.Domain.Common;

public sealed record PageRequest<TSort>(int StartIndex, int? Count, TSort Sort, bool Descending)
    where TSort : struct, Enum
{
    public const int DefaultCount = 50;

    public const int MaxCount = 200;

    public int EffectiveCount => Math.Clamp(Count ?? DefaultCount, 1, MaxCount);

    public int EffectiveStartIndex => Math.Max(StartIndex, 0);
}
