namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>
/// One page of a grid: where it starts, how many rows, and a sort from the grid's closed list of columns
/// (docs/17, "Grids and large reads"). Repositories cap <see cref="Count"/> whatever the caller asks.
/// </summary>
/// <typeparam name="TSort">The grid's sort enum, declared in Domain next to its filter type.</typeparam>
public sealed record PageRequest<TSort>(int StartIndex, int? Count, TSort Sort, bool Descending)
    where TSort : struct, Enum
{
    /// <summary>Rows returned when the caller does not say how many.</summary>
    public const int DefaultCount = 50;

    /// <summary>Hard limit per page, whatever the UI asks for.</summary>
    public const int MaxCount = 200;

    /// <summary>The row count the repository applies: the caller's value, defaulted and capped.</summary>
    public int EffectiveCount => Math.Clamp(Count ?? DefaultCount, 1, MaxCount);

    /// <summary>The start index the repository applies: never negative.</summary>
    public int EffectiveStartIndex => Math.Max(StartIndex, 0);
}
