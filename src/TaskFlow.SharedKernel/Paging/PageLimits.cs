namespace TaskFlow.SharedKernel.Paging;

/// <summary>
/// Bounds for page-based listings. Deeper pages are refused rather than computed: the offset would
/// overflow or turn into a pointless full scan.
/// </summary>
public static class PageLimits
{
    public const int MaxPage = 10_000;
}
