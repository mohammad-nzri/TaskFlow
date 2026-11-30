namespace TaskFlow.SharedKernel.Paging;

/// <summary>
/// A slice of a feed read with keyset pagination. <see cref="NextCursor"/> is null on the last page.
/// </summary>
/// <remarks>
/// Keyset pages stay stable while new rows are inserted at the top, which offset paging cannot
/// guarantee for activity feeds and notification lists.
/// </remarks>
public sealed class CursorPage<T>
{
    public CursorPage(IReadOnlyList<T> items, string? nextCursor)
    {
        Items = items;
        NextCursor = nextCursor;
    }

    public IReadOnlyList<T> Items { get; }

    public string? NextCursor { get; }

    public bool HasMore => NextCursor is not null;

    public CursorPage<TOut> Map<TOut>(Func<T, TOut> selector) => new(Items.Select(selector).ToList(), NextCursor);
}
