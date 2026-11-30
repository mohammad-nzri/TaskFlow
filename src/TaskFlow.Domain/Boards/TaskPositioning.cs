namespace TaskFlow.Domain.Boards;

/// <summary>
/// Fractional ordering for cards inside a column. Moving a card only rewrites that card: its new
/// position is the midpoint between its new neighbours. When the gap gets too small to split, the
/// column is renumbered.
/// </summary>
public static class TaskPositioning
{
    public const double Step = 1024d;

    /// <summary>
    /// Smallest gap we are willing to split. Far above double precision limits, so midpoints stay exact
    /// enough to sort reliably.
    /// </summary>
    public const double MinimumGap = 1e-6;

    public static double Between(double? before, double? after) => (before, after) switch
    {
        (null, null) => Step,
        (null, { } next) => next - Step,
        ({ } previous, null) => previous + Step,
        ({ } previous, { } next) => previous + ((next - previous) / 2d)
    };

    public static bool NeedsRebalance(double? before, double? after) =>
        before is { } previous && after is { } next && next - previous < MinimumGap;

    /// <summary>
    /// Evenly spaced positions for <paramref name="count"/> cards.
    /// </summary>
    public static IEnumerable<double> Sequence(int count) => Enumerable.Range(1, count).Select(i => i * Step);
}
